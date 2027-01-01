// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FluentFlyout.Classes.Settings;
using FluentFlyoutWPF.Classes;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

[CollectionDefinition(nameof(VisualizerLifecycleTests), DisableParallelization = true)]
public sealed class VisualizerSettingsCollection { }

[Collection(nameof(VisualizerLifecycleTests))]
public sealed class VisualizerLifecycleTests
{
    [Theory]
    [InlineData(16, 1)]
    [InlineData(32, 20)]
    public void SynchronousFirstFrameRendersWithoutThemeResources(int bits, int count)
    {
        OnDispatcher(() =>
        {
            var input = new TestInput(bits);
            using var visualizer = new Visualizer(() => input);
            Visualizer.ResizeBarList(count);
            visualizer.Start();
            visualizer.Start();

            Assert.Equal(1, input.Starts);
            Assert.Equal(count, Visualizer.BarCount);
            Assert.True(SettingsManager.Current.TaskbarVisualizerHasContent);
            Assert.True(HasPixels(visualizer));
        });
    }

    [Fact]
    public async Task RemovalAndReplacementRestartOnceAndIgnoreTheOldCapture()
    {
        var first = new TestInput();
        var next = new TestInput { SendOnStart = false };
        var client = new AudioDeviceNotificationClient();
        var sources = new Queue<TestInput>([first, next]);
        var previous = SettingsManager.Current;
        var previousCount = Visualizer.BarCount;
        var (devices, visualizer) = WpfStaHost.Invoke(() =>
        {
            SettingsManager.Current = new() { TaskbarVisualizerEnabled = true };
            var devices = new AudioDeviceMonitor(Dispatcher.CurrentDispatcher, client);
            var visualizer = new Visualizer(sources.Dequeue, devices);
            visualizer.Start();
            client.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, null);
            client.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, "headset");
            return (devices, visualizer);
        });

        try
        {
            await next.Started.Task.WaitAsync(TimeSpan.FromSeconds(8));
            WpfStaHost.Invoke(() =>
            {
                Assert.Equal(1, first.Disposals);
                Assert.False(first.HasHandlers);
                Assert.Equal(1, next.Starts);
                first.SendQueuedFrame();
                Assert.False(HasPixels(visualizer));
                next.SendQueuedFrame();
                Assert.True(HasPixels(visualizer));
                return true;
            });
        }
        finally
        {
            WpfStaHost.Invoke(() =>
            {
                visualizer.Dispose();
                devices.Dispose();
                SettingsManager.Current = previous;
                Visualizer.ResizeBarList(previousCount);
                return true;
            });
        }
        Assert.Equal(1, next.Disposals);
        Assert.False(next.HasHandlers);
    }

    [Fact]
    public void RestartWithoutAudioDoesNotShowTheLastRenderedFrame()
    {
        OnDispatcher(() =>
        {
            var silent = new TestInput { SendOnStart = false };
            var sources = new Queue<TestInput>([new TestInput(), silent]);
            using var visualizer = new Visualizer(sources.Dequeue);
            visualizer.Start();
            Assert.True(HasPixels(visualizer));

            visualizer.Stop();
            visualizer.Start();
            Assert.False(HasPixels(visualizer));
            Assert.False(SettingsManager.Current.TaskbarVisualizerHasContent);

            silent.SendQueuedFrame();
            Assert.True(HasPixels(visualizer));
            Assert.True(SettingsManager.Current.TaskbarVisualizerHasContent);
        });
    }

    [Fact]
    public void StoppedStreamCannotDrawOrFeedItsReplacement()
    {
        OnDispatcher(() =>
        {
            var first = new TestInput();
            var second = new TestInput { SendOnStart = false };
            var sources = new Queue<TestInput>([first, second]);
            using var visualizer = new Visualizer(sources.Dequeue);
            visualizer.Start();
            visualizer.Stop();
            visualizer.Stop();
            Assert.Equal(1, first.Disposals);
            Assert.False(first.HasHandlers);

            visualizer.Start();
            first.SendQueuedFrame();
            Assert.False(HasPixels(visualizer));
            second.SendQueuedFrame();
            Assert.True(HasPixels(visualizer));

            visualizer.Dispose();
            second.SendQueuedFrame();
            Assert.Equal(1, second.Disposals);
            Assert.False(second.HasHandlers);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingDeviceAndFailedStartAllowRetryButDisposalIsFinal(bool failOnStop)
    {
        OnDispatcher(() =>
        {
            var failed = new TestInput { FailOnStart = true, FailOnStop = failOnStop };
            var ready = new TestInput();
            int opens = 0;
            using var visualizer = new Visualizer(() => ++opens switch
            {
                1 => null,
                2 => failed,
                _ => ready
            });
            visualizer.Start();
            visualizer.Start();
            Assert.Equal(1, failed.Disposals);
            Assert.False(failed.HasHandlers);
            visualizer.Start();
            Assert.True(HasPixels(visualizer));
            visualizer.Dispose();
            visualizer.Start();
            Assert.Equal(3, opens);
            Assert.Equal(1, ready.Disposals);
        });
    }

    [Theory]
    [InlineData(int.MinValue, 1)]
    [InlineData(0, 1)]
    [InlineData(12, 12)]
    [InlineData(int.MaxValue, 20)]
    public void ImportedCountsStayWithinTheSliderRange(int requested, int expected)
    {
        OnDispatcher(() =>
        {
            var input = new TestInput();
            using var visualizer = new Visualizer(() => input);
            Visualizer.ResizeBarList(requested);
            Assert.Equal(expected, Visualizer.BarCount);
            visualizer.Start();
            Assert.True(HasPixels(visualizer));
        });
    }

    private static bool HasPixels(Visualizer visualizer)
    {
        var bitmap = Assert.IsType<WriteableBitmap>(visualizer.Bitmap);
        // Flush the render work posted by the audio callback.
        return bitmap.Dispatcher.Invoke(() =>
        {
            var pixels = new int[bitmap.PixelWidth * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            return pixels.Any(pixel => pixel != 0);
        }, DispatcherPriority.Background);
    }

    private static void OnDispatcher(Action test)
    {
        WpfStaHost.Invoke(() =>
        {
            int previousCount = Visualizer.BarCount;
            bool hadContent = SettingsManager.Current.TaskbarVisualizerHasContent;
            try
            {
                SettingsManager.Current.TaskbarVisualizerHasContent = false;
                test();
                return true;
            }
            finally
            {
                Visualizer.ResizeBarList(previousCount);
                SettingsManager.Current.TaskbarVisualizerHasContent = hadContent;
            }
        });
    }

    // Preserve one event delegate to simulate a callback queued before unsubscription.
    private sealed class TestInput(int bits = 16) : IWaveIn
    {
        private EventHandler<WaveInEventArgs>? _queued;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Starts { get; private set; }
        public int Disposals { get; private set; }
        public bool FailOnStart { get; init; }
        public bool FailOnStop { get; init; }
        public bool SendOnStart { get; init; } = true;
        public WaveFormat WaveFormat { get; set; } = new(48000, bits, 1);
        public event EventHandler<WaveInEventArgs>? DataAvailable;
        public event EventHandler<StoppedEventArgs>? RecordingStopped;
        public bool HasHandlers => DataAvailable is not null || RecordingStopped is not null;

        public void StartRecording()
        {
            Starts++;
            _queued = DataAvailable;
            if (FailOnStart) throw new InvalidOperationException("Device disconnected");
            if (SendOnStart) SendQueuedFrame();
            Started.TrySetResult();
        }

        public void SendQueuedFrame()
        {
            var bytes = new byte[4096 * (bits / 8)];
            for (int i = 0; i < 4096; i++)
            {
                float tone = (float)Math.Sin(2 * Math.PI * 440 * i / 48000);
                if (bits == 16) BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), (short)(tone * 30000));
                else BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), tone);
            }
            _queued?.Invoke(this, new WaveInEventArgs(bytes, bytes.Length));
        }

        public void StopRecording()
        {
            if (FailOnStop) throw new InvalidOperationException("Device already disconnected");
            RecordingStopped?.Invoke(this, new StoppedEventArgs());
        }

        public void Dispose() => Disposals++;
    }
}
