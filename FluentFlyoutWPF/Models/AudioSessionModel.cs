// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentFlyoutWPF.Classes;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace FluentFlyoutWPF.Models;

public partial class AudioSessionModel : ObservableObject, IDisposable
{
    private readonly IAudioVolume _control;
    private bool _syncing;
    private bool _disposed;
    private bool IsUnavailable => _disposed || State == AudioSessionState.AudioSessionStateExpired;

    [ObservableProperty]
    public partial string DisplayName { get; set; }

    [ObservableProperty]
    public partial int ProcessId { get; set; }

    [ObservableProperty]
    public partial AudioSessionState State { get; set; }

    [ObservableProperty]
    public partial float Volume { get; set; }

    [ObservableProperty]
    public partial bool IsMuted { get; set; }

    public ImageSource? Icon { get; }

    public bool HasIcon => Icon != null;

    public bool IsActive => State == AudioSessionState.AudioSessionStateActive;

    public event EventHandler? VolumeChanged;

    public AudioSessionModel(AudioSessionControl sessionControl, string displayName, int processId, AudioSessionState sessionState, ImageSource? icon)
        : this(new SessionVolume(sessionControl), displayName, processId, sessionState, icon) { }

    internal AudioSessionModel(IAudioVolume control, string displayName, int processId, AudioSessionState sessionState, ImageSource? icon)
    {
        _control = control;
        DisplayName = displayName;
        ProcessId = processId;
        State = sessionState;
        Icon = icon;
        SyncFromDevice();
    }

    partial void OnVolumeChanged(float value)
    {
        if (_syncing || IsUnavailable) return;
        try
        {
            _control.Volume = Math.Clamp(value, 0f, 1f);
            IsMuted = value <= 0f;
        }
        catch (COMException)
        {
            // An app can close between a slider change and the next mixer poll.
            State = AudioSessionState.AudioSessionStateExpired;
        }
        if (State != AudioSessionState.AudioSessionStateExpired)
            VolumeChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnIsMutedChanged(bool value)
    {
        if (_syncing || IsUnavailable) return;
        try { _control.Mute = value; }
        catch (COMException) { State = AudioSessionState.AudioSessionStateExpired; }
    }

    public void AdjustVolume(float delta)
    {
        if (IsUnavailable || !float.IsFinite(delta) || delta == 0)
            return;
        try
        {
            // A relative wheel step needs the player's current volume and mute state.
            // Only notify the tooltip once, after applying the step.
            SyncFromDevice(notify: false);
        }
        catch (COMException)
        {
            State = AudioSessionState.AudioSessionStateExpired;
            return;
        }
        Volume = Math.Clamp(Volume + delta, 0f, 1f);
    }

    [RelayCommand]
    private void ToggleMute() => IsMuted = !IsMuted;

    /// <summary>
    /// refreshes Volume and IsMuted from the audio session without pushing changes back
    /// </summary>
    public void SyncFromDevice() => SyncFromDevice(notify: true);

    private void SyncFromDevice(bool notify)
    {
        if (IsUnavailable) return;
        var volume = _control.Volume;
        var mute = _control.Mute;
        var changed = MathF.Abs(Volume - volume) > 0.001f;
        _syncing = true;
        try
        {
            if (changed) Volume = volume;
            IsMuted = mute;
        }
        finally
        {
            _syncing = false;
        }
        if (changed && notify) VolumeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _control.Dispose();
        GC.SuppressFinalize(this);
    }
}