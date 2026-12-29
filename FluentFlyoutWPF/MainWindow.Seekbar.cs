// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyoutWPF.Classes.Services;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Windows.Media.Control;
using static WindowsMediaController.MediaManager;

namespace FluentFlyoutWPF;

public partial class MainWindow
{
    private readonly SeekbarInteraction _seek = new();
    private SeekTarget? _displayedTarget;

    private static SeekTarget GetSeekTarget(GlobalSystemMediaTransportControlsSession control,
        GlobalSystemMediaTransportControlsSessionMediaProperties song) =>
        new(control, song.Title, song.Artist, song.AlbumTitle, song.TrackNumber);

    private void SetSeekTarget(SeekTarget? target)
    {
        if (_displayedTarget == target) return;
        StopSeekbar();
        _displayedTarget = target;
        _lastTimelinePush = 0;
        _lastTimeline = null;
        Seekbar.IsEnabled = false;
        UpdateSeekbarCurrentDuration(TimeSpan.Zero);
        SeekbarMaxDuration.Text = "-:--";
    }

    private void CancelSeek()
    {
        _seek.Cancel();
        if (Seekbar.IsMouseCaptureWithin) Mouse.Capture(null);
    }

    private void Seekbar_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isCleaningUp || _isHiding || !_mediaSessionSupportsSeekbar || _displayedTarget is not { } target || !_seek.Begin(target))
        {
            e.Handled = true;
            return;
        }

        // Slider handles track clicks itself (IsMoveToPointEnabled). Keep receiving mouse-up
        // outside the slider without preventing the thumb from taking capture.
        _timelineRevision++;
        if (!Mouse.Capture(Seekbar, CaptureMode.SubTree))
        {
            _seek.Cancel();
            RestoreSeekbar();
            return;
        }

        UpdateSeekbarCurrentDuration(TimeSpan.FromSeconds(Seekbar.Value));
    }

    private void Seekbar_OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_seek.IsDragging || Seekbar.IsMouseCaptureWithin) return;

        _seek.Cancel();
        RestoreSeekbar();
    }

    private async Task<SeekTarget?> ReadSeekTargetAsync(CancellationToken token)
    {
        if (GetActiveMediaSession()?.ControlSession is not { } control) return null;

        var song = await control.TryGetMediaPropertiesAsync().AsTask(token);
        token.ThrowIfCancellationRequested();
        if (song is null || !ReferenceEquals(control, GetActiveMediaSession()?.ControlSession)) return null;

        return GetSeekTarget(control, song);
    }

    private async void Seekbar_OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_seek.IsDragging || _displayedTarget?.Session is not GlobalSystemMediaTransportControlsSession control)
            return;

        try
        {
            var operation = _seek.SubmitAsync(TimeSpan.FromSeconds(Seekbar.Value), ReadSeekTargetAsync,
                (position, token) => control.TryChangePlaybackPositionAsync(position.Ticks).AsTask(token));
            if (Mouse.Captured == Seekbar) Seekbar.ReleaseMouseCapture();

            var outcome = await operation;
            if (outcome == SeekOutcome.Ignored || _isCleaningUp) return;
            if (outcome == SeekOutcome.Accepted)
            {
                // Give the player one refresh interval to push the new position. Paused
                // players may never send a push, so read back once if nothing changed.
                var revision = _timelineRevision;
                await Task.Delay(_positionTimer.Interval);
                if (revision != _timelineRevision) return;
            }
            else
            {
                Logger.Debug("Seek request ended with {0}", outcome);
            }
            RestoreSeekbar();
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Could not change playback position");
            RestoreSeekbar();
        }
    }

    private void Seekbar_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_seek.IsDragging) return;
        SeekbarCurrentDuration.Text = FormatTime(TimeSpan.FromSeconds(e.NewValue));
    }

    private readonly DispatcherTimer _positionTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(300)
    };
    private bool _polling;
    private long _timelineRevision;
    private long _lastTimelinePush;
    private SeekbarTimeline? _lastTimeline;

    private static bool PlayerUnavailable(Exception ex) =>
        ex is COMException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException;

    private static GlobalSystemMediaTransportControlsSessionPlaybackInfo? TryGetPlaybackInfo(
        GlobalSystemMediaTransportControlsSession? control)
    {
        try
        {
            return control?.GetPlaybackInfo();
        }
        catch (Exception ex) when (PlayerUnavailable(ex))
        {
            Logger.Debug(ex, "Player unavailable while reading playback state");
            return null;
        }
    }

    private static SeekbarTimeline? ReadTimeline(GlobalSystemMediaTransportControlsSession control,
        GlobalSystemMediaTransportControlsSessionTimelineProperties? timeline = null,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback = null)
    {
        try
        {
            timeline ??= control.GetTimelineProperties();
            playback ??= control.GetPlaybackInfo();
            if (timeline is null || playback is null) return null;
            return new SeekbarTimeline(timeline.Position, timeline.MaxSeekTime, timeline.EndTime,
                timeline.LastUpdatedTime, playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                timeline.StartTime)
            {
                ObservedAt = DateTimeOffset.UtcNow
            };
        }
        catch (Exception ex) when (PlayerUnavailable(ex))
        {
            Logger.Debug(ex, "Player unavailable while reading timeline");
            return null;
        }
    }

    private void StopSeekbar()
    {
        _positionTimer.Stop();
        _timelineRevision++;
        CancelSeek();
    }

    private void Seekbar_OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (Seekbar.IsVisible)
            RestoreSeekbar();
        else
            StopSeekbar();
    }

    private void RestoreSeekbar()
    {
        if (_isCleaningUp || _isHiding || _seek.IsBusy || !IsVisible || !_seekBarEnabled) return;
        if (_displayedTarget?.Session is not GlobalSystemMediaTransportControlsSession control) return;
        if ((ReadTimeline(control) ?? _lastTimeline) is { } timeline)
            ApplyTimeline(timeline);
    }

    private void ApplyTimeline(SeekbarTimeline timeline)
    {
        _timelineRevision++;
        timeline = timeline.WithFirstObservation(_lastTimeline);
        _lastTimeline = timeline;
        Seekbar.IsEnabled = timeline.CanSeek;
        if (_mediaSessionSupportsSeekbar != timeline.CanSeek)
        {
            _mediaSessionSupportsSeekbar = timeline.CanSeek;
            UpdateUILayout();
        }

        if (!timeline.CanSeek)
        {
            StopSeekbar();
            return;
        }

        Seekbar.Maximum = timeline.Maximum.TotalSeconds;
        SeekbarMaxDuration.Text = FormatTime(timeline.Maximum);
        if (!_seek.IsBusy)
            UpdateSeekbarCurrentDuration(timeline.PositionAt(DateTimeOffset.UtcNow));

        if (timeline.Playing && Seekbar.IsVisible && !_isHiding && !_isCleaningUp)
            _positionTimer.Start();
        else
            _positionTimer.Stop();
    }

    private static string FormatTime(TimeSpan time) =>
        time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : time.ToString(@"mm\:ss");

    private void UpdateSeekbarCurrentDuration(TimeSpan position)
    {
        Seekbar.Value = position.TotalSeconds;
        SeekbarCurrentDuration.Text = FormatTime(position);
    }

    private void UpdateTaskbarPlaybackProgress(MediaSession session, GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback)
    {
        if (taskbarWindow is not { WantsPlaybackProgress: true } window) return;
        var sample = session.ControlSession is { } control ? ReadTimeline(control, playback: playback) : null;
        window.Widget.UpdatePlaybackProgress(sample?.ForWidget() ?? default);
    }

    private void MediaManager_OnAnyTimelinePropertyChanged(MediaSession session,
        GlobalSystemMediaTransportControlsSessionTimelineProperties timeline)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_isCleaningUp || session.ControlSession is not { } control) return;

            // The taskbar still receives pushes while the media flyout is hidden.
            var widget = taskbarWindow is { WantsPlaybackProgress: true } window &&
                ReferenceEquals(GetActiveMediaSession()?.ControlSession, control) ? window.Widget : null;
            bool updateFlyout = !_isHiding && IsVisible && _seekBarEnabled &&
                ReferenceEquals(_displayedTarget?.Session, control);
            if (widget is null && !updateFlyout) return;
            if (ReadTimeline(control, timeline) is not { } sample) return;

            widget?.UpdatePlaybackProgress(sample.ForWidget());
            if (!updateFlyout) return;
            _lastTimelinePush = Environment.TickCount64;
            ApplyTimeline(sample);
        });
    }

    private async void SeekbarUpdateUi(object? sender, EventArgs e)
    {
        if (_isCleaningUp || _isHiding || _seek.IsBusy || !Seekbar.IsVisible || _polling ||
            Environment.TickCount64 - _lastTimelinePush < 1000 ||
            _displayedTarget?.Session is not GlobalSystemMediaTransportControlsSession control) return;

        _polling = true;
        var revision = _timelineRevision;
        try
        {
            // Only the WinRT read runs off the dispatcher. Never let a slow poll overwrite
            // a newer push, a pending seek, a session switch or shutdown.
            var sample = await Task.Run(() => ReadTimeline(control));
            if (revision != _timelineRevision || _isCleaningUp || _isHiding || _seek.IsBusy) return;
            if (sample is { } timeline) ApplyTimeline(timeline);
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Seekbar refresh failed");
        }
        finally
        {
            _polling = false;
        }
    }
}