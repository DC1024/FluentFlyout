// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using NAudio.CoreAudioApi;

namespace FluentFlyoutWPF.Classes;

internal interface IAudioVolume : IDisposable
{
    float Volume { get; set; }
    bool Mute { get; set; }
}

internal interface IAudioOutput : IAudioVolume
{
    string Name { get; }
    AudioEndpointType EndpointType { get; }
    event AudioEndpointVolumeNotificationDelegate VolumeNotification;
    SessionCollection? RefreshSessions();
}

internal sealed class AudioOutput(MMDevice device) : IAudioOutput
{
    public string Name => device.FriendlyName;
    public AudioEndpointType EndpointType => AudioDeviceMonitor.GetEndpointType(device);

    public float Volume
    {
        get => device.AudioEndpointVolume.MasterVolumeLevelScalar;
        set => device.AudioEndpointVolume.MasterVolumeLevelScalar = value;
    }

    public bool Mute
    {
        get => device.AudioEndpointVolume.Mute;
        set => device.AudioEndpointVolume.Mute = value;
    }

    public event AudioEndpointVolumeNotificationDelegate VolumeNotification
    {
        add => device.AudioEndpointVolume.OnVolumeNotification += value;
        remove => device.AudioEndpointVolume.OnVolumeNotification -= value;
    }

    public SessionCollection RefreshSessions()
    {
        var manager = device.AudioSessionManager;
        manager.RefreshSessions();
        return manager.Sessions;
    }

    public void Dispose() => device.Dispose();
}

internal sealed class SessionVolume(AudioSessionControl session) : IAudioVolume
{
    public float Volume
    {
        get => session.SimpleAudioVolume.Volume;
        set => session.SimpleAudioVolume.Volume = value;
    }

    public bool Mute
    {
        get => session.SimpleAudioVolume.Mute;
        set => session.SimpleAudioVolume.Mute = value;
    }

    public void Dispose() => session.Dispose();
}