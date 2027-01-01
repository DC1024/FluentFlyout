// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Classes.Settings;
using FluentFlyout.Classes.Utils;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FluentFlyoutWPF.Classes
{
    public class Visualizer : IDisposable
    {
        private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

        public static int BarCount = 10;
        private float[] _barValues = [];

        // Keep at 2: only an exact 2:1 minification turns WPF's default Linear
        // filter into a true box average. Other factors discard the supersampling.
        private const int Supersample = 2;
        private readonly int ImageWidth = 76 * Supersample;
        private readonly int ImageHeight = 32 * Supersample;
        private readonly int BarSpacing = 2 * Supersample;

        private readonly Func<IWaveIn?> _openCapture;
        private readonly AudioDeviceMonitor? _monitor;
        private IWaveIn? _capture;
        private MMDevice? _renderDevice;
        private bool _disposed;
        // NAudio can wait for its recording thread during disposal. Callbacks
        // only take the frame lock, which is released before stopping NAudio.
        private readonly object _lifecycle = new();
        private readonly object _frameLock = new();

        private readonly int _fftLength = 4096;
        private int _fftPos = 0;
        private readonly Complex[] _fftBuffer;

        private readonly int _targetFps = 30;
        private DateTime _lastUpdateTime = DateTime.MinValue;

        private System.Timers.Timer? _captureWatchdog;
        private DateTime _lastDataAvailableUtc = DateTime.MinValue;
        private CancellationTokenSource? _restart;
        private const int MaxRestartAttempts = 5;
        private volatile int _attemptsSinceAudio;

        private readonly struct BarGeometry
        {
            public readonly float Left, Right, Top, Bottom;
            public readonly float InnerLeft, InnerRight, InnerTop, InnerBottom;

            public BarGeometry(int x, int width, int y, int endY, float radius)
            {
                Left = x;
                Right = x + width;
                Top = y;
                Bottom = endY;

                InnerLeft = Left + radius;
                InnerRight = Right - radius;
                InnerTop = Top + radius;
                InnerBottom = Bottom - radius;
            }
        }

        public WriteableBitmap Bitmap { get; }

        public Visualizer() : this(null, AudioDeviceMonitor.Instance)
        {
            TryRegisterSystemEvents();
        }

        internal Visualizer(Func<IWaveIn?>? openCapture, AudioDeviceMonitor? monitor = null)
        {
            _openCapture = openCapture ?? OpenLoopbackCapture;
            Bitmap = Application.Current.Dispatcher.Invoke(() =>
                new WriteableBitmap(ImageWidth, ImageHeight, 96, 96, PixelFormats.Bgra32, null));
            _fftBuffer = new Complex[_fftLength];
            ResizeBarList(SettingsManager.Current.TaskbarVisualizerBarCount);
            _monitor = monitor;
            if (_monitor != null) _monitor.DefaultDeviceChanged += OnDefaultDeviceChanged;
        }

        private void TryRegisterSystemEvents()
        {
            try
            {
                SystemEvents.SessionSwitch += OnSessionSwitch;
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
            }
            catch (Exception ex)
            {
                // On some environments (e.g. non-interactive sessions), SystemEvents may not be available.
                Logger.Warn(ex, "Failed to register SystemEvents handlers for visualizer auto-restart");
            }
        }

        private void TryUnregisterSystemEvents()
        {
            try
            {
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Failed to unregister SystemEvents handlers for visualizer auto-restart");
            }
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (!SettingsManager.Current.TaskbarVisualizerEnabled)
                return;

            // When unlocking after device disconnect (e.g. Bluetooth earbuds), WASAPI loopback can get stuck.
            // Restart capture on unlock / logon to recover without user action.
            if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.SessionLogon)
            {
                RequestRestart($"session switch: {e.Reason}");
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (!SettingsManager.Current.TaskbarVisualizerEnabled)
                return;

            if (e.Mode == PowerModes.Resume)
            {
                RequestRestart("power resume");
            }
        }

        private void OnDefaultDeviceChanged(object? sender, DefaultDeviceChangedEventArgs e)
        {
            // Even if capture isn't currently running (e.g. restart attempt failed while the device was reconfiguring),
            // we still want to try restarting as soon as Windows reports a usable default endpoint again.
            if (!SettingsManager.Current.TaskbarVisualizerEnabled)
                return;
            RequestRestart("default audio output device changed");
        }

        private void RequestRestart(string reason, object? watchdog = null, IWaveIn? stopped = null)
        {
            lock (_lifecycle)
            {
                if (watchdog is not null && watchdog != _captureWatchdog) return;
                if (stopped is not null && stopped != _capture) return;
                if (_disposed || !SettingsManager.Current.TaskbarVisualizerEnabled) return;

                // A new default, resume or explicit start gets a fresh budget. A
                // driver that opens and immediately stops must not retry forever.
                if (stopped is null) _attemptsSinceAudio = 0;
                if (_restart is not null) return;

                Logger.Info($"Restarting visualizer ({reason})");
                var request = new CancellationTokenSource();
                _restart = request;
                _ = Task.Run(() => RestartAsync(request));
            }
        }

        private async Task RestartAsync(CancellationTokenSource request)
        {
            try
            {
                lock (_lifecycle)
                {
                    if (request.IsCancellationRequested) return;
                    StopCapture();
                }

                while (_attemptsSinceAudio < MaxRestartAttempts)
                {
                    await Task.Delay(500, request.Token);
                    lock (_lifecycle)
                    {
                        if (request.IsCancellationRequested || !SettingsManager.Current.TaskbarVisualizerEnabled)
                            return;
                        _attemptsSinceAudio++;
                        StartCapture();
                        if (_capture is not null || _attemptsSinceAudio >= MaxRestartAttempts)
                        {
                            // Allow a new device event as soon as the capture is live.
                            if (_restart == request) _restart = null;
                            return;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Logger.Error(ex, "Visualizer restart failed");
            }
            finally
            {
                lock (_lifecycle)
                {
                    if (_restart == request) _restart = null;
                    request.Dispose();
                }
            }
        }

        // Imported settings can bypass the slider's 1–20 range.
        public static void ResizeBarList(int newBarCount) =>
            Volatile.Write(ref BarCount, Math.Clamp(newBarCount, 1, 20));

        // The settings thread only publishes a count. Each instance resizes
        // under the frame lock, then uses that same array for the whole pass.
        private float[] GetBars()
        {
            int count = Math.Clamp(Volatile.Read(ref BarCount), 1, 20);
            if (_barValues.Length != count) _barValues = new float[count];
            return _barValues;
        }

        private IWaveIn? OpenLoopbackCapture()
        {
            // A queued ID can refer to an endpoint that is still active but no longer default.
            _renderDevice = AudioDeviceMonitor.Instance.GetDefaultRenderDevice();
            return _renderDevice is null ? null : new WasapiLoopbackCapture(_renderDevice);
        }

        public void Start()
        {
            lock (_lifecycle)
            {
                if (_disposed || _capture is not null || _restart is not null) return;
                _attemptsSinceAudio = 0;
                StartCapture();
                if (_capture is null) RequestRestart("output not ready at startup");
            }
        }

        private void StartCapture()
        {
            if (_disposed || _capture is not null) return;

            try
            {
                var capture = _openCapture();
                if (capture is null) return;

                // A capture can deliver its first buffer before StartRecording returns.
                lock (_frameLock)
                {
                    _capture = capture;
                    _fftPos = 0;
                    _lastUpdateTime = DateTime.MinValue;
                    _lastDataAvailableUtc = DateTime.UtcNow;
                    _captureWatchdog = new System.Timers.Timer(500) { AutoReset = false };
                    _captureWatchdog.Elapsed += OnCaptureTimeout;
                    capture.DataAvailable += OnDataAvailable;
                    capture.RecordingStopped += OnRecordingStopped;
                    // A silent device may never deliver a first buffer to replace the previous image.
                    ShowIdleFrame();
                }
                capture.StartRecording();
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to start visualizer");
                StopCapture();
            }
        }

        private void ShowIdleFrame()
        {
            Array.Clear(_barValues);
            var settings = SettingsManager.Current;
            settings.TaskbarVisualizerHasContent = settings.TaskbarVisualizerBaseline && !settings.TaskbarVisualizerBaselineAutoHide;
            UpdateBitmap();
        }

        private void OnCaptureTimeout(object? sender, System.Timers.ElapsedEventArgs e)
        {
            TimeSpan silenceFor;
            lock (_frameLock)
            {
                if (_capture is null || sender != _captureWatchdog) return;
                ShowIdleFrame();
                silenceFor = DateTime.UtcNow - _lastDataAvailableUtc;
            }

            if (silenceFor > TimeSpan.FromSeconds(2))
                RequestRestart($"no audio callbacks for {silenceFor.TotalSeconds:0.0}s", sender);
        }

        public void Stop()
        {
            lock (_lifecycle)
            {
                _restart?.Cancel();
                _restart = null;
                StopCapture();
            }
        }

        private void StopCapture()
        {
            IWaveIn? capture;
            lock (_frameLock)
            {
                capture = _capture;
                _capture = null;
                if (_captureWatchdog is { } watchdog)
                {
                    _captureWatchdog = null;
                    watchdog.Elapsed -= OnCaptureTimeout;
                    watchdog.Dispose();
                }
            }

            try
            {
                if (capture is not null)
                {
                    capture.DataAvailable -= OnDataAvailable;
                    capture.RecordingStopped -= OnRecordingStopped;
                    capture.StopRecording();
                }
            }
            catch (Exception ex)
            {
                // A disconnected device can fail both startup and shutdown.
                Logger.Warn(ex, "Failed to stop visualizer capture");
            }

            DisposeAudioResource(capture);
            DisposeAudioResource(_renderDevice);
            _renderDevice = null;
            if (capture is not null) SettingsManager.Current.TaskbarVisualizerHasContent = false;
        }

        private static void DisposeAudioResource(IDisposable? resource)
        {
            try
            {
                resource?.Dispose();
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Failed to release visualizer audio resource");
            }
        }

        private void OnDataAvailable(object? sender, WaveInEventArgs e)
        {
            lock (_frameLock)
            {
                if (e.BytesRecorded == 0 || _capture is not { } capture || sender != capture ||
                    _captureWatchdog is not { } watchdog)
                    return;

                _attemptsSinceAudio = 0;
                _lastDataAvailableUtc = DateTime.UtcNow;
                watchdog.Stop();
                watchdog.Start();
                ProcessSamples(e, capture.WaveFormat, GetBars());
            }
        }

        private void ProcessSamples(WaveInEventArgs e, WaveFormat format, float[] bars)
        {
            int bytesPerSample = format.BitsPerSample / 8;
            if (bytesPerSample is not (2 or 4) || format.SampleRate <= 0) return;
            int samplesRecorded = e.BytesRecorded / bytesPerSample;

            for (int i = 0; i < samplesRecorded; i++)
            {
                float sampleValue = bytesPerSample == 4
                    ? BitConverter.ToSingle(e.Buffer, i * 4)
                    : BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;

                _fftBuffer[_fftPos].X = (float)(sampleValue * FastFourierTransform.HammingWindow(_fftPos, _fftLength));
                _fftBuffer[_fftPos].Y = 0;
                _fftPos++;

                // When buffer isn't full, skip processing and continue filling
                if (_fftPos < _fftLength)
                    continue;

                // perform FFT
                _fftPos = 0;
                ProcessFftData(format.SampleRate, bars);

                // Update UI with frame rate limiting
                DateTime now = DateTime.UtcNow;
                double minFrameTime = 1000.0 / _targetFps;
                double timeSinceLastUpdate = (now - _lastUpdateTime).TotalMilliseconds;

                if (timeSinceLastUpdate < minFrameTime)
                    continue;

                _lastUpdateTime = now;
                SettingsManager.Current.TaskbarVisualizerHasContent = true;

                if (SettingsManager.Current.TaskbarVisualizerBaseline && !SettingsManager.Current.TaskbarVisualizerBaselineAutoHide)
                {
                    // if baseline is enabled and autohide is off, we want to keep showing the bars even when they are all zero
                    UpdateBitmap();
                    break;
                }

                // check if bars are all zero, if so set has content to false to disable hover effect
                bool allZero = true;
                for (int j = 0; j < bars.Length; j++)
                {
                    if (bars[j] > 0.01f)
                    {
                        allZero = false;
                        break;
                    }
                }

                // update bars if they have content
                if (!allZero)
                    UpdateBitmap();
                else
                    SettingsManager.Current.TaskbarVisualizerHasContent = false;
            }
        }

        private void ProcessFftData(int sampleRate, float[] bars)
        {
            FastFourierTransform.FFT(true, (int)Math.Log(_fftLength, 2.0), _fftBuffer);

            double frequencyPerBin = (double)sampleRate / _fftLength;

            double minFreq = 40;   // Hz
            double maxFreq = 8000; // Hz
            //double minFreq = 40;  // Hz // could be a setting to be bass only
            //double maxFreq = 120; // Hz
            float minDb = (SettingsManager.Current.TaskbarVisualizerAudioSensitivity * -10f) - 30f;
            float maxDb = (SettingsManager.Current.TaskbarVisualizerAudioPeakLevel * 10f) - 30f;

            float[] currentBars = new float[bars.Length];

            for (int i = 0; i < bars.Length; i++)
            {
                double startFreq = minFreq * Math.Pow(maxFreq / minFreq, (double)i / bars.Length);
                double endFreq = minFreq * Math.Pow(maxFreq / minFreq, (double)(i + 1) / bars.Length);

                int startBin = (int)(startFreq / frequencyPerBin);
                int endBin = (int)(endFreq / frequencyPerBin);

                if (endBin <= startBin) endBin = startBin + 1;
                if (endBin >= _fftBuffer.Length / 2) endBin = _fftBuffer.Length / 2 - 1;

                float maxAmplitude = 0;

                // Find max amplitude
                for (int j = startBin; j < endBin; j++)
                {
                    float amplitude = (float)Math.Sqrt(_fftBuffer[j].X * _fftBuffer[j].X + _fftBuffer[j].Y * _fftBuffer[j].Y);
                    if (amplitude > maxAmplitude)
                        maxAmplitude = amplitude;
                }

                float progress = (float)i / bars.Length;
                float linearBoost = 1.0f + (progress * 75.0f);
                maxAmplitude *= linearBoost;

                if (maxAmplitude < 0.001f) maxAmplitude = 0.001f;

                float db = 20f * (float)Math.Log10(maxAmplitude);

                float intensity = (db - minDb) / (maxDb - minDb);
                intensity = Math.Clamp(intensity, 0f, 1f);

                currentBars[i] = intensity;
            }

            for (int i = 0; i < bars.Length; i++)
            {
                if (currentBars[i] > bars[i])
                {
                    // Jump up quickly
                    bars[i] = currentBars[i];
                }
                else
                {
                    // Fall down slowly
                    //bars[i] = (bars[i] * 0.9f) + (currentBars[i] * 0.1f);
                    bars[i] = (bars[i] * 0.8f) + (currentBars[i] * 0.2f);
                    //bars[i] = (bars[i] * 0.7f) + (currentBars[i] * 0.3f); // could be options for smoothening
                    //bars[i] = (bars[i] * 0.6f) + (currentBars[i] * 0.4f);
                }
            }
        }

        private void UpdateBitmap()
        {
            if (_capture is not { } capture || Bitmap.Dispatcher.HasShutdownStarted)
                return;

            Bitmap.Dispatcher.InvokeAsync(() =>
            {
                lock (_frameLock)
                {
                    if (_capture != capture) return;

                    Bitmap.Lock();

                    try
                    {
                        unsafe
                        {
                            IntPtr pBackBuffer = Bitmap.BackBuffer;
                            int stride = Bitmap.BackBufferStride;
                            int bufferSize = stride * ImageHeight;

                            Span<byte> buffer = new Span<byte>(pBackBuffer.ToPointer(), bufferSize);

                            buffer.Clear();

                            DrawBars(stride, buffer, GetBars());
                        }

                        Bitmap.AddDirtyRect(new Int32Rect(0, 0, ImageWidth, ImageHeight));
                    }
                    finally
                    {
                        Bitmap.Unlock();
                    }
                }
            }, System.Windows.Threading.DispatcherPriority.Render);
        }

        private unsafe void DrawBars(int stride, Span<byte> buffer, float[] bars)
        {
            var brush = BitmapHelper.SavedDominantColors.LastOrDefault()
                ?? Application.Current?.TryFindResource("MicaWPF.Brushes.SystemAccentColorTertiary") as SolidColorBrush
                ?? SystemColors.HighlightBrush;

            byte b = brush.Color.B;
            byte g = brush.Color.G;
            byte r = brush.Color.R;

            bool centeredBars = SettingsManager.Current.TaskbarVisualizerCenteredBars;
            int barBaseline = SettingsManager.Current.TaskbarVisualizerBaseline ? Supersample * 2 : 0;

            int centerY = ImageHeight / 2;

            // Horizontal layout 
            ComputeLayout(ImageWidth, bars.Length, BarSpacing,
                out int barWidth,
                out int offsetX);

            // Radius 
            float baseRadius = GetCornerRadius(bars.Length);

            // AA constants 
            const float aa = 1.25f;
            float invAA = 1f / aa;

            for (int i = 0; i < bars.Length; i++)
            {
                int barX = offsetX + i * (barWidth + BarSpacing);

                int barHeight = GetBarHeight(bars[i], barBaseline);

                if (barHeight <= 0)
                    continue;

                ComputeVertical(centeredBars, centerY, barHeight, out int barY, out int barEndY);

                // Clamp radius per bar
                float radius = ClampRadius(baseRadius, barWidth, barHeight);
                float radiusSq = radius * radius;

                RasterizeBar(
                    buffer, stride,
                    barX, barWidth,
                    barY, barEndY,
                    centeredBars,
                    radius, radiusSq, invAA,
                    b, g, r);
            }
        }

        private static void ComputeLayout(
            int imageWidth,
            int barCount,
            int spacing,
            out int barWidth,
            out int offsetX)
        {
            int totalSpacing = (barCount - 1) * spacing;

            int availableWidth = imageWidth - totalSpacing - 1;

            barWidth = availableWidth / barCount;

            int usedWidth = barWidth * barCount + totalSpacing;

            // Center safely
            offsetX = (imageWidth - usedWidth) >> 1;
        }

        private void ComputeVertical(bool centered, int centerY, int height, out int y, out int endY)
        {
            if (centered)
            {
                int half = height >> 1; // faster than /2
                y = centerY - half;
                endY = centerY + half;
            }
            else
            {
                y = ImageHeight - height;
                endY = ImageHeight;
            }
        }

        private int GetBarHeight(float value, int baseline)
        {
            return Math.Max((int)(Math.Clamp(value, 0f, 1f) * ImageHeight), baseline);
        }
        private static float GetCornerRadius(int barCount)
        {
            return (2f * Supersample) / MathF.Max(1f, barCount / 10f);
        }

        private static float ClampRadius(float r, int width, int height)
        {
            float max = MathF.Min(width, height) * 0.5f;
            return r > max ? max : r;
        }

        private unsafe void RasterizeBar(
            Span<byte> buffer,
            int stride,
            int barX,
            int barWidth,
            int barY,
            int barEndY,
            bool centeredBars,
            float radius,
            float radiusSq,
            float invAA,
            byte b, byte g, byte r)
        {
            float left = barX;
            float right = barX + barWidth;
            float top = barY;
            float bottom = barEndY;

            float innerLeft = left + radius;
            float innerRight = right - radius;
            float innerTop = top + radius;
            float innerBottom = bottom - radius;

            for (int y = barY; y < barEndY && y < ImageHeight && y >= 0; y++)
            {
                int row = y * stride;
                float py = y + 0.5f;

                for (int x = barX; x < barX + barWidth && x < ImageWidth; x++)
                {
                    int index = row + (x << 2); // x * 4 (bitshift faster)
                    if (index + 3 >= buffer.Length)
                        continue;

                    float px = x + 0.5f;

                    // CENTER
                    if (px >= innerLeft && px <= innerRight)
                    {
                        WritePixel(buffer, index, b, g, r, 255);
                        continue;
                    }

                    // SIDES
                    if (py >= innerTop && py <= innerBottom)
                    {
                        WritePixel(buffer, index, b, g, r, 255);
                        continue;
                    }

                    // FLAT BOTTOM
                    if (!centeredBars && py >= innerBottom)
                    {
                        WritePixel(buffer, index, b, g, r, 255);
                        continue;
                    }

                    // CORNERS
                    float cx = px < innerLeft ? innerLeft : (px > innerRight ? innerRight : px);
                    float cy = py < innerTop ? innerTop : (py > innerBottom ? innerBottom : py);

                    float dx = px - cx;
                    float dy = py - cy;

                    float distSq = dx * dx + dy * dy;
                    float sdf = (distSq - radiusSq) / (2f * radius);

                    float alpha = 0.5f - sdf * invAA;

                    if (alpha <= 0f)
                        continue;

                    if (alpha > 1f) alpha = 1f;

                    WritePixel(buffer, index, b, g, r, (byte)(255 * alpha));
                }
            }
        }

        private static void WritePixel(Span<byte> buffer, int index, byte b, byte g, byte r, byte a)
        {
            buffer[index] = b;
            buffer[index + 1] = g;
            buffer[index + 2] = r;
            buffer[index + 3] = a;
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs e)
        {
            if (sender is not IWaveIn stopped || Bitmap.Dispatcher.HasShutdownStarted) return;
            if (e.Exception != null)
            {
                Logger.Error(e.Exception, "Visualizer recording stopped due to an error");
            }
            // StopRecording may wait for this callback. Defer the lifecycle lock,
            // and check the capture identity again after any intervening switch.
            Bitmap.Dispatcher.BeginInvoke(() => RequestRestart("recording stopped", stopped: stopped));
        }

        public void Dispose()
        {
            lock (_lifecycle)
            {
                if (_disposed) return;
                _disposed = true;
                if (_monitor is not null)
                {
                    _monitor.DefaultDeviceChanged -= OnDefaultDeviceChanged;
                    TryUnregisterSystemEvents();
                }
                Stop();
            }

            GC.SuppressFinalize(this);
        }
    }
}