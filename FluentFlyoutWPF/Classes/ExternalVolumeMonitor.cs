// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using NAudio.CoreAudioApi;
using System.Windows.Threading;

namespace FluentFlyoutWPF.Classes;

public class ExternalVolumeMonitor : IDisposable
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    private readonly int _localInputGracePeriodMs;
    private readonly AudioDeviceMonitor _monitor;
    private readonly Func<int, bool> _hadLocalInput;
    private readonly DispatcherTimer _retry;
    private int _retries;
    private bool _disposed;
    private IAudioOutput? _device;
    private AudioEndpointVolumeNotificationDelegate? _handler;
    private float _lastVolume;
    private bool _lastMuted;

    public event EventHandler? ExternalVolumeChanged;

    public ExternalVolumeMonitor(int localInputGracePeriodMs)
        : this(localInputGracePeriodMs, AudioDeviceMonitor.Instance, LocalInputDetector.HadInputWithin) { }

    internal ExternalVolumeMonitor(int localInputGracePeriodMs, AudioDeviceMonitor monitor, Func<int, bool> hadLocalInput)
    {
        _localInputGracePeriodMs = localInputGracePeriodMs;
        _monitor = monitor;
        _hadLocalInput = hadLocalInput;
        _retry = new DispatcherTimer(DispatcherPriority.Background, monitor.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _retry.Tick += AttachDevice;
        _monitor.DefaultDeviceChanged += OnDefaultDeviceChanged;
        AttachDevice(null, EventArgs.Empty);
    }

    private void AttachDevice(object? sender, EventArgs e)
    {
        _retry.Stop();
        if (_disposed) return;

        DetachDevice();
        try
        {
            var device = _monitor.OpenOutput();
            if (device != null)
            {
                _device = device;
                _lastVolume = device.Volume;
                _lastMuted = device.Mute;
                _handler = data => OnVolumeNotification(device, data);
                device.VolumeNotification += _handler;
                return;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to watch the default audio output");
            DetachDevice();
        }

        // A Bluetooth endpoint may be announced before it can be opened.
        if (++_retries <= 4) _retry.Start();
    }

    private void DetachDevice()
    {
        if (_device is not { } device) return;
        _device = null;
        try
        {
            if (_handler != null) device.VolumeNotification -= _handler;
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to stop watching device volume");
        }
        _handler = null;
        try { device.Dispose(); }
        catch (Exception ex) { Logger.Warn(ex, "Failed to release audio output"); }
    }

    private void OnDefaultDeviceChanged(object? sender, DefaultDeviceChangedEventArgs e)
    {
        _retries = 0;
        AttachDevice(sender, e);
    }

    private void OnVolumeNotification(IAudioOutput source, AudioVolumeNotificationData data)
    {
        // Check input at notification time, not after a busy dispatcher catches up.
        var local = _hadLocalInput(_localInputGracePeriodMs);
        if (_monitor.Dispatcher.HasShutdownStarted) return;
        _monitor.Dispatcher.BeginInvoke(() => ApplyNotification(source, data, local));
    }

    private void ApplyNotification(IAudioOutput source, AudioVolumeNotificationData data, bool local)
    {
        if (_disposed || source != _device) return;
        bool changed = MathF.Abs(data.MasterVolume - _lastVolume) > 0.001f || data.Muted != _lastMuted;
        _lastVolume = data.MasterVolume;
        _lastMuted = data.Muted;

        if (!changed || local) return;

#if DEBUG
        Logger.Debug("External volume change detected: {0:P0}, muted: {1}", data.MasterVolume, data.Muted);
#endif
        ExternalVolumeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _retry.Stop();
        _retry.Tick -= AttachDevice;
        _monitor.DefaultDeviceChanged -= OnDefaultDeviceChanged;
        DetachDevice();

        GC.SuppressFinalize(this);
    }
}