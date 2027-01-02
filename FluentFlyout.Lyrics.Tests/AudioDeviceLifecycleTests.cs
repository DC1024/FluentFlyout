// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Windows.Threading;
using FluentFlyout.Classes.Utils;
using FluentFlyoutWPF.Classes;
using FluentFlyoutWPF.Models;
using FluentFlyoutWPF.ViewModels;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class AudioDeviceLifecycleTests
{
    [Fact]
    public void TransientSessionEnumerationFailureRecoversWithoutAnotherDeviceChange()
    {
        WpfStaHost.Invoke(() =>
        {
            var output = new Output(0.45f, true) { FailedEnumerations = 2 };
            using var devices = new AudioDeviceMonitor(Dispatcher.CurrentDispatcher, new(), () => output);
            using var mixer = new VolumeMixerViewModel(devices);
            Assert.Equal(1, output.Enumerations);
            for (int tick = 0; tick < 6; tick++)
                mixer.OnPollTick(null, EventArgs.Empty);
            Assert.Equal(3, output.Enumerations);
            Assert.Equal(0.45f, mixer.MasterVolume);
            Assert.True(mixer.IsMasterMuted);
            Assert.Empty(output.Writes);
            Assert.Equal(0, output.Disposals);
            return true;
        });
    }

    [Fact]
    public void SessionRetryDoesNotCarryOverToAReplacementOrDisposedDevice()
    {
        WpfStaHost.Invoke(() =>
        {
            var client = new AudioDeviceNotificationClient();
            var old = new Output(0.6f, false) { FailedEnumerations = int.MaxValue };
            var replacement = new Output(0.4f, true);
            var outputs = new Queue<Output>([old, replacement]);
            using var devices = new AudioDeviceMonitor(Dispatcher.CurrentDispatcher, client, outputs.Dequeue);
            using var mixer = new VolumeMixerViewModel(devices);
            client.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, "replacement");
            Drain();
            mixer.OnPollTick(null, EventArgs.Empty);
            Assert.Equal(1, old.Disposals);
            Assert.Equal(1, replacement.Enumerations);
            Assert.Equal(0.4f, mixer.MasterVolume);
            mixer.Dispose();
            mixer.OnPollTick(null, EventArgs.Empty);
            Assert.Equal(1, replacement.Disposals);
            Assert.Equal(1, replacement.Enumerations);
            return true;
        });
    }

    [Fact]
    public void DisconnectDuringSessionCleanupStillReleasesRemainingHandlesAndRecovers()
    {
        WpfStaHost.Invoke(() =>
        {
            var old = new Output(0.7f, false);
            var next = new Output(0.2f, true);
            var outputs = new Queue<Output>([old, next]);
            using var devices = new AudioDeviceMonitor(Dispatcher.CurrentDispatcher, new(), outputs.Dequeue);
            using var mixer = new VolumeMixerViewModel(devices);
            var player = new Output(0.5f, false) { FailOnRelease = true };
            var other = new Output(0.3f, true);
            mixer.Sessions.Add(new(player, "A", 11, AudioSessionState.AudioSessionStateActive, null));
            mixer.Sessions.Add(new(other, "B", 12, AudioSessionState.AudioSessionStateActive, null));
            old.Disconnected = true;
            mixer.OnPollTick(null, EventArgs.Empty);
            Assert.Empty(mixer.Sessions);
            Assert.Equal(1, player.Disposals);
            Assert.Equal(1, other.Disposals);
            Assert.Equal(1, old.Disposals);
            Assert.Empty(mixer.DeviceName);
            mixer.OnPollTick(null, EventArgs.Empty);
            Assert.Equal(0.2f, mixer.MasterVolume);
            Assert.True(mixer.IsMasterMuted);
            Assert.Empty(next.Writes);
            return true;
        });
    }

    [Fact]
    public void LateSliderCallbacksCannotWriteToAnExpiredPlayer()
    {
        var output = new Output(0.3f, false);
        using var session = new AudioSessionModel(output, "A", 11, AudioSessionState.AudioSessionStateActive, null);
        output.Disconnected = true;
        session.AdjustVolume(0.05f);
        Assert.Equal(AudioSessionState.AudioSessionStateExpired, session.State);
        output.Disconnected = false;
        session.Volume = 0.8f;
        session.IsMuted = true;
        session.SyncFromDevice();
        Assert.Empty(output.Writes);
        Assert.Equal(0.3f, output.Volume);
        Assert.False(output.Mute);
    }

    [Fact]
    public async Task ExternalMonitorRetriesAThrowingOpenAndAnInvalidEndpointWithoutAnotherNotification()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var broken = new Output(0.1f, false) { Disconnected = true };
        var replacement = new Output(0.5f, true);
        int attempts = 0, notifications = 0;
        IAudioOutput Open()
        {
            switch (++attempts)
            {
                case 1: throw new COMException();
                case 2: return broken;
                default:
                    ready.TrySetResult();
                    return replacement;
            }
        }
        await WpfStaHost.Invoke(async () =>
        {
            using var devices = new AudioDeviceMonitor(Dispatcher.CurrentDispatcher, new(), Open);
            using var observer = new ExternalVolumeMonitor(500, devices, _ => false);
            observer.ExternalVolumeChanged += (_, _) => notifications++;
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(3, attempts);
            Assert.Equal(1, broken.Disposals);
            Assert.False(broken.Subscribed);
            Assert.True(replacement.Subscribed);
            replacement.Notify(0.5f, true);
            replacement.Notify(0.5f, false);
            Drain();
            Assert.Equal(1, notifications);
            Assert.Empty(replacement.Writes);
        });
        Assert.False(replacement.Subscribed);
        Assert.Equal(1, replacement.Disposals);
    }

    [Fact]
    public void WheelAdjustmentsUseTheActualEndpointAndSessionVolumeBetweenPolls()
    {
        WpfStaHost.Invoke(() =>
        {
            var output = new Output(0.9f, false);
            using var devices = new AudioDeviceMonitor(Dispatcher.CurrentDispatcher, new(), () => output);
            using var mixer = new VolumeMixerViewModel(devices);
            output.SetSystemState(0.25f, true);
            Assert.True(mixer.TryAdjustMasterVolume(0.05f));
            Assert.Equal(0.30f, output.Volume, 4);
            Assert.False(output.Mute);
            Assert.Equal(["volume", "mute"], output.Writes);

            var player = new Output(0.8f, false);
            using var session = new AudioSessionModel(player, "Player", 10, AudioSessionState.AudioSessionStateActive, null);
            player.SetSystemState(0.2f, false);
            session.AdjustVolume(-0.05f);
            Assert.Equal(0.15f, player.Volume, 4);
            Assert.Equal(["volume"], player.Writes);
            return true;
        });
    }

    [Fact]
    public void ExpiredPlayerAndInvalidDeltasNeverWriteAnAudioLevel()
    {
        var player = new Output(0.4f, false);
        using var session = new AudioSessionModel(player, "Player", 10, AudioSessionState.AudioSessionStateActive, null);
        session.AdjustVolume(float.NaN);
        session.AdjustVolume(float.PositiveInfinity);
        session.AdjustVolume(0f);
        Assert.Empty(player.Writes);
        player.Disconnected = true;
        session.AdjustVolume(0.05f);
        Assert.Equal(AudioSessionState.AudioSessionStateExpired, session.State);
        Assert.Equal(0.4f, session.Volume);
        Assert.Empty(player.Writes);
    }

    [Fact]
    public void PlayerWheelAndTooltipFollowRestartWithoutUsingTheRecycledPidOrMaster()
    {
        WpfStaHost.Invoke(() =>
        {
            var output = new Output(0.75f, false);
            var previous = new Output(0.2f, false);
            var replacement = new Output(0.5f, false);
            var running = new List<PlayerProcess> { new(11, 100, @"C:\Player\Music.exe") };
            var resolver = new PlayerProcessResolver(_ => default, () => running, id => running.Find(p => p.Id == id));
            using var devices = new AudioDeviceMonitor(Dispatcher.CurrentDispatcher, new(), () => output);
            using var mixer = new VolumeMixerViewModel(devices, resolver);
            mixer.Sessions.Add(new(previous, "Music", 11, AudioSessionState.AudioSessionStateActive, null));
            mixer.Sessions.Add(new(replacement, "Music", 12, AudioSessionState.AudioSessionStateActive, null));
            Assert.Equal(0.2f, mixer.GetPlayerVolume("Music.exe"));

            running[0] = new(11, 200, @"C:\Music\Other.exe");
            Assert.Null(mixer.GetPlayerVolume("Music.exe"));
            Assert.False(mixer.TryAdjustPlayerVolume("Music.exe", 0.05f));
            running.Add(new(12, 300, @"C:\Player\Music.exe"));
            Assert.True(mixer.TryAdjustPlayerVolume("Music.exe", 0.05f));
            Assert.Equal(0.55f, mixer.GetPlayerVolume("Music.exe"));
            running.Add(new(13, 400, @"D:\Other\Music.exe"));
            Assert.False(mixer.TryAdjustPlayerVolume("Music.exe", 0.05f));
            Assert.Null(mixer.GetPlayerVolume("Music.exe"));
            Assert.Equal(["volume"], replacement.Writes);
            Assert.Empty(previous.Writes);
            Assert.Empty(output.Writes);
            return true;
        });
    }

    [Fact]
    public void PlayerIsCheckedAgainBetweenResolutionAndTheAudioWrite()
    {
        WpfStaHost.Invoke(() =>
        {
            var output = new Output(0.75f, false);
            var other = new Output(0.2f, false);
            var player = new PlayerProcess(11, 100, @"C:\Player\Music.exe");
            int reads = 0;
            var resolver = new PlayerProcessResolver(_ => default, () => [player],
                _ => ++reads == 1 ? player : new(11, 200, @"C:\Other.exe"));
            using var devices = new AudioDeviceMonitor(Dispatcher.CurrentDispatcher, new(), () => output);
            using var mixer = new VolumeMixerViewModel(devices, resolver);
            mixer.Sessions.Add(new(other, "Other", 11, AudioSessionState.AudioSessionStateActive, null));
            Assert.False(mixer.TryAdjustPlayerVolume("Music.exe", 0.05f));
            Assert.Empty(other.Writes);
            Assert.Empty(output.Writes);
            return true;
        });
    }

    [Fact]
    public void MissingPlayerOrDisconnectedDeviceCannotRedirectAWheelStep()
    {
        WpfStaHost.Invoke(() =>
        {
            var output = new Output(0.4f, false);
            var next = new Output(0.8f, false);
            var outputs = new Queue<Output>([output, next]);
            using var devices = new AudioDeviceMonitor(Dispatcher.CurrentDispatcher, new(), outputs.Dequeue);
            using var mixer = new VolumeMixerViewModel(devices);
            Assert.False(mixer.TryAdjustSessionVolume(999, 0.05f));
            output.Disconnected = true;
            Assert.False(mixer.TryAdjustMasterVolume(0.05f));
            mixer.OnPollTick(null, EventArgs.Empty);
            Assert.Empty(output.Writes);
            Assert.Empty(next.Writes);
            Assert.Equal(0.8f, mixer.MasterVolume);
            return true;
        });
    }

    [Fact]
    public void InitialAndSubsequentSessionReadsNeverUnmuteTheDevice()
    {
        var volume = new Output(0.65f, true);
        using var session = new AudioSessionModel(volume, "Player", 10, AudioSessionState.AudioSessionStateActive, null);
        Assert.True(session.IsMuted);
        Assert.Equal(0.65f, session.Volume);
        int changes = 0;
        session.VolumeChanged += (_, _) => changes++;
        volume.SetSystemState(0.5f, true);
        session.SyncFromDevice();
        session.SyncFromDevice();
        Assert.True(session.IsMuted);
        Assert.Equal(1, changes);
        Assert.Empty(volume.Writes);

        session.AdjustVolume(0.25f);
        Assert.False(session.IsMuted);
        Assert.Equal(0.75f, volume.Volume);
        Assert.Equal(["volume", "mute"], volume.Writes);
        session.Volume = 0;
        Assert.True(volume.Mute);
        session.Dispose();
        session.SyncFromDevice();
        session.IsMuted = false;
        Assert.True(volume.Mute);
        Assert.Equal(1, volume.Disposals);
    }

    [Fact]
    public void ExpiredApplicationCannotCrashASliderWrite()
    {
        var volume = new Output(0.5f, false);
        using var session = new AudioSessionModel(volume, "Player", 10, AudioSessionState.AudioSessionStateActive, null);
        int events = 0;
        session.VolumeChanged += (_, _) => events++;
        volume.Disconnected = true;
        session.Volume = 0.3f;
        Assert.Equal(AudioSessionState.AudioSessionStateExpired, session.State);
        Assert.Empty(volume.Writes);
        Assert.Equal(0, events);
    }

    [Fact]
    public void MixerUsesTheLatestDefaultAndRecoversFromRemovalWithoutWritingBack()
    {
        WpfStaHost.Invoke(() =>
        {
            var client = new AudioDeviceNotificationClient();
            var first = new Output(0.5f, true);
            var headset = new Output(0.25f, true, "Bluetooth");
            var speakers = new Output(0.8f, false);
            var outputs = new Queue<Output?>([first, headset, null, speakers]);
            using var devices = new AudioDeviceMonitor(Dispatcher.CurrentDispatcher, client, outputs.Dequeue);
            using var mixer = new VolumeMixerViewModel(devices);
            Assert.True(mixer.IsMasterMuted);
            first.SetSystemState(0.8f, true);
            mixer.SyncMasterFromDevice();
            Assert.Equal(0.8f, mixer.MasterVolume);
            Assert.True(mixer.IsMasterMuted);
            Assert.Empty(first.Writes);

            client.OnDefaultDeviceChanged(DataFlow.Capture, Role.Multimedia, "mic");
            client.OnDefaultDeviceChanged(DataFlow.Render, Role.Communications, "call");
            Drain();
            Assert.Equal(0, first.Disposals);
            client.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, null);
            client.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, "obsolete");
            Drain();
            Assert.Equal(1, first.Disposals);
            Assert.Equal("Bluetooth", mixer.DeviceName);
            Assert.True(mixer.IsMasterMuted);
            Assert.Empty(headset.Writes);
            Assert.True(mixer.TryAdjustMasterVolume(0.25f));
            Assert.Equal(["volume", "mute"], headset.Writes);
            Assert.False(headset.Mute);

            headset.Disconnected = true;
            mixer.SyncMasterFromDevice();
            Assert.Equal(1, headset.Disposals);
            Assert.False(mixer.TryAdjustMasterVolume(0.05f));
            mixer.OnPollTick(null, EventArgs.Empty);
            Assert.Empty(mixer.DeviceName);
            mixer.OnPollTick(null, EventArgs.Empty);
            Assert.Equal("Speakers", mixer.DeviceName);
            Assert.Equal(0.8f, mixer.MasterVolume);
            Assert.Empty(speakers.Writes);
            client.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, "late");
            mixer.Dispose();
            Drain();
            mixer.OnPollTick(null, EventArgs.Empty);
            Assert.Equal(1, speakers.Disposals);
            Assert.Empty(outputs);
            return true;
        });
    }

    [Fact]
    public void NotificationsIgnoreRepeatsLocalInputOldDevicesAndCallbacksQueuedBeforeDisposal()
    {
        WpfStaHost.Invoke(() =>
        {
            var client = new AudioDeviceNotificationClient();
            var first = new Output(0.3f, false);
            var second = new Output(0.7f, true);
            var outputs = new Queue<Output>([first, second]);
            using var devices = new AudioDeviceMonitor(Dispatcher.CurrentDispatcher, client, outputs.Dequeue);
            bool local = false;
            using var observer = new ExternalVolumeMonitor(500, devices, _ => local);
            int events = 0;
            observer.ExternalVolumeChanged += (_, _) => events++;

            first.Notify(0.3f, false);
            first.Notify(0.3f, true);
            first.Notify(0.3f, true);
            first.Notify(0.3f, false);
            local = true;
            first.Notify(0.6f, false);
            local = false;
            first.Notify(0.6f, false);
            Drain();
            Assert.Equal(2, events);

            client.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, "missing");
            first.Notify(0.1f, false);
            Drain();
            Assert.Equal(2, events);
            Assert.Equal(1, first.Disposals);
            Assert.False(first.Subscribed);
            Assert.True(second.Subscribed);
            second.Notify(0.7f, false);
            Drain();
            Assert.Equal(3, events);

            second.Notify(0.2f, false);
            client.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, null);
            observer.Dispose();
            Drain();
            Assert.Equal(3, events);
            Assert.False(second.Subscribed);
            Assert.Equal(1, second.Disposals);
            return true;
        });
    }

    private static void Drain() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private sealed class Output(float volume, bool mute, string name = "Speakers") : IAudioOutput
    {
        public string Name => name;
        public AudioEndpointType EndpointType => AudioEndpointType.Speakers;
        public int Disposals { get; private set; }
        public List<string> Writes { get; } = [];
        public bool Disconnected { get; set; }
        public bool Subscribed => VolumeNotification != null;
        public event AudioEndpointVolumeNotificationDelegate? VolumeNotification;
        public bool FailOnRelease { get; init; }
        public int FailedEnumerations { get; init; }
        public int Enumerations { get; private set; }
        public SessionCollection? RefreshSessions()
        {
            if (++Enumerations <= FailedEnumerations) throw new COMException();
            return null;
        }

        public void Dispose()
        {
            Disposals++;
            if (FailOnRelease) throw new COMException();
        }

        public void Notify(float value, bool muted) =>
            VolumeNotification?.Invoke(new AudioVolumeNotificationData(Guid.Empty, muted, value, [value], Guid.Empty));

        public void SetSystemState(float value, bool muted) => (volume, mute) = (value, muted);

        public float Volume
        {
            get => Disconnected ? throw new COMException() : volume;
            set
            {
                if (Disconnected) throw new COMException();
                volume = value;
                Writes.Add("volume");
            }
        }

        public bool Mute
        {
            get => mute;
            set
            {
                mute = value;
                Writes.Add("mute");
            }
        }
    }
}