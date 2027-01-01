// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentFlyout.Classes.Utils;
using FluentFlyoutWPF.Classes;
using FluentFlyoutWPF.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace FluentFlyoutWPF.ViewModels;

/// <summary>
/// ViewModel for the volume mixer, exposing master volume and per-application audio sessions.
/// </summary>
public partial class VolumeMixerViewModel : ObservableObject, IDisposable
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    private readonly AudioDeviceMonitor _monitor;
    private readonly PlayerProcessResolver _players;
    private IAudioOutput? _device;
    private bool _syncing;
    private bool _retrySessionRefresh;
    private bool _disposed;
    private DispatcherTimer? _pollTimer;

    [ObservableProperty]
    public partial float MasterVolume { get; set; }

    [ObservableProperty]
    public partial bool IsMasterMuted { get; set; }

    [ObservableProperty]
    public partial string DeviceName { get; set; }

    [ObservableProperty]
    public partial AudioEndpointType EndpointType { get; set; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    public ObservableCollection<AudioSessionModel> Sessions { get; } = [];
    public event EventHandler? SessionVolumeChanged;

    public VolumeMixerViewModel() : this(AudioDeviceMonitor.Instance) { }

    internal VolumeMixerViewModel(AudioDeviceMonitor monitor, PlayerProcessResolver? players = null)
    {
        _monitor = monitor;
        _players = players ?? MediaPlayerData.Resolver;
        DeviceName = string.Empty;
        _monitor.DefaultDeviceChanged += OnDefaultDeviceChanged;

        AttachDevice();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        _pollTimer.Tick += OnPollTick;
        _pollTimer.Start();
    }

    partial void OnIsExpandedChanged(bool oldValue, bool newValue)
    {
        if (oldValue == newValue) return;
        RefreshSessions();
    }

    private void AttachDevice()
    {
        if (_disposed) return;
        DetachDevice();
        try
        {
            _device = _monitor.OpenOutput();
            if (_device is not null)
            {
                DeviceName = _device.Name;
                EndpointType = _device.EndpointType;
                SyncMasterFromDevice();
                RefreshSessions();
                return;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Could not attach the current default audio output");
            DetachDevice();
        }
        ResetDisplay();
    }

    private void DetachDevice()
    {
        _retrySessionRefresh = false;
        ClearSessions();
        var previous = _device;
        _device = null;
        try { previous?.Dispose(); }
        catch (Exception ex) { Logger.Warn(ex, "Could not release the previous audio output"); }
    }

    private void ResetDisplay()
    {
        DeviceName = string.Empty;
        EndpointType = AudioEndpointType.Speakers;
        MasterVolume = 0f;
        IsMasterMuted = false;
    }

    private void OnDefaultDeviceChanged(object? sender, DefaultDeviceChangedEventArgs e) => AttachDevice();

    private void OnSessionVolumeChanged(object? sender, EventArgs e)
    {
        SessionVolumeChanged?.Invoke(sender, e);
    }

    private void ClearSessions()
    {
        foreach (var session in Sessions)
        {
            session.VolumeChanged -= OnSessionVolumeChanged;
            ReleaseSession(session);
        }

        Sessions.Clear();
    }

    private static void ReleaseSession(IDisposable session)
    {
        // An endpoint may disappear between enumeration and release. Do not
        // leave the remaining sessions attached to an invalid endpoint.
        try { session.Dispose(); }
        catch (COMException ex) { Logger.Debug(ex, "Audio session disappeared during cleanup"); }
    }

    [RelayCommand]
    private void ToggleMasterMute() => IsMasterMuted = !IsMasterMuted;

    [RelayCommand]
    private void OpenVolumeMixer() => IsExpanded = !IsExpanded;

    partial void OnMasterVolumeChanged(float value)
    {
        if (_device == null || _syncing) return;
        try
        {
            _device.Volume = Math.Clamp(value, 0f, 1f);
            IsMasterMuted = value <= 0f;
        }
        catch (COMException ex) { DeviceUnavailable(ex); }
    }

    partial void OnIsMasterMutedChanged(bool value)
    {
        if (_device == null || _syncing) return;
        try { _device.Mute = value; }
        catch (COMException ex) { DeviceUnavailable(ex); }
    }

    private void DeviceUnavailable(COMException ex)
    {
        Logger.Warn(ex, "Audio output unavailable, retrying on the next poll");
        DetachDevice();
        ResetDisplay();
    }

    public bool TryAdjustMasterVolume(float delta)
    {
        // The hardware buttons can change the endpoint between one-second polls.
        // If it disappeared, discard this step instead of applying it to a replacement.
        if (_device == null || !float.IsFinite(delta) || delta == 0) return false;
        SyncMasterFromDevice();
        if (_device == null) return false;

        MasterVolume = Math.Clamp(MasterVolume + delta, 0f, 1f);
        return _device != null;
    }

    internal float? GetPlayerVolume(string playerId)
    {
        if (_players.Resolve(playerId).Process is not { } target) return null;
        var volume = GetSessionVolume(target.Id);
        return _players.IsCurrent(target) ? volume : null;
    }

    internal bool TryAdjustPlayerVolume(string playerId, float delta) =>
        _players.Resolve(playerId, forAction: true).Process is { } target &&
        TryAdjustSessionVolume(target.Id, delta, target);

    public bool TryAdjustSessionVolume(int processId, float delta) =>
        TryAdjustSessionVolume(processId, delta, null);

    private bool TryAdjustSessionVolume(int processId, float delta, PlayerProcess? expected)
    {
        if (_device == null || !float.IsFinite(delta) || delta == 0) return false;
        var session = FindSession(processId);
        // Refreshing the mixer may cross a player exit or a PID reuse.
        if (session == null || (expected != null && !_players.IsCurrent(expected))) return false;

        session.AdjustVolume(delta);
        return session.State != AudioSessionState.AudioSessionStateExpired;
    }

    public float? GetSessionVolume(int processId)
    {
        return FindSession(processId)?.Volume;
    }

    private AudioSessionModel? FindSession(int processId)
    {
        var session = Sessions.FirstOrDefault(session => session.ProcessId == processId);
        if (session != null)
            return session;

        RefreshSessions();
        return Sessions.FirstOrDefault(session => session.ProcessId == processId);
    }


    public void SyncMasterFromDevice()
    {
        if (_device == null) return;

        _syncing = true;
        try
        {
            var volume = _device.Volume;
            var mute = _device.Mute;
            if (MathF.Abs(MasterVolume - volume) > 0.001f) MasterVolume = volume;
            IsMasterMuted = mute;
        }
        catch (COMException ex) { DeviceUnavailable(ex); }
        finally { _syncing = false; }
    }

    [RelayCommand]
    public void RefreshSessions()
    {
        _retrySessionRefresh = false;
        ClearSessions();

        if (_device == null)
            return;

        try
        {
            var sessions = _device.RefreshSessions();
            if (sessions == null) return;
            for (int i = 0; i < sessions.Count; i++)
            {
                AudioSessionControl? session = sessions[i];
                try
                {
                    var state = session.State;
                    if (state == AudioSessionState.AudioSessionStateExpired) continue;
                    int pid = (int)session.GetProcessID;
                    string name = pid != 0 ? GetSessionDisplayName(session) : "System sounds";
                    if (name == "FluentFlyout") continue;

                    var icon = MediaPlayerData.GetAndCacheProcessIcon(pid);
                    var model = new AudioSessionModel(session, name, pid, state, icon);
                    session = null; // The model now owns this session.
                    model.VolumeChanged += OnSessionVolumeChanged;
                    Sessions.Add(model);
                }
                catch (COMException ex)
                {
                    Logger.Debug(ex, "Session expired during enumeration");
                }
                finally
                {
                    if (session != null) ReleaseSession(session);
                }
            }
        }
        catch (COMException ex)
        {
            // The endpoint can report its volume before its session manager
            // is ready. Retry only the failed enumeration on the next poll.
            _retrySessionRefresh = true;
            Logger.Debug(ex, "Audio session enumeration temporarily unavailable");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to enumerate audio sessions");
        }
    }

    private static string GetSessionDisplayName(AudioSessionControl session)
    {
        if (!string.IsNullOrWhiteSpace(session.DisplayName))
            return session.DisplayName;

        try
        {
            uint pid = session.GetProcessID;
            if (pid != 0)
            {
                using var process = Process.GetProcessById((int)pid);
                var mainModule = process.MainModule;

                if (mainModule != null)
                {
                    return !string.IsNullOrWhiteSpace(mainModule.FileVersionInfo.FileDescription)
                    ? mainModule.FileVersionInfo.FileDescription
                    : process.MainWindowTitle;
                }
                else
                {
                    return process.MainWindowTitle is { Length: > 0 } title
                    ? title
                    : process.ProcessName;
                }
            }
        }
        catch
        {
            // Process may have exited
        }

        return "Unknown";
    }


    public void OnPollTick(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (_device == null)
        {
            AttachDevice();
            return;
        }

        SyncMasterFromDevice();
        if (_retrySessionRefresh)
        {
            RefreshSessions();
            return;
        }

        // A tooltip update can refresh the session list during the callback.
        foreach (var session in Sessions.ToArray())
        {
            try
            {
                if (session.State != AudioSessionState.AudioSessionStateExpired)
                {
                    session.SyncFromDevice();
                    continue;
                }
            }
            catch (COMException ex) { Logger.Debug(ex, "Audio session unavailable"); }
            RefreshSessions();
            break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_pollTimer != null)
        {
            _pollTimer.Tick -= OnPollTick;
            _pollTimer.Stop();
            _pollTimer = null;
        }

        _monitor.DefaultDeviceChanged -= OnDefaultDeviceChanged;
        DetachDevice();

        GC.SuppressFinalize(this);
    }
}