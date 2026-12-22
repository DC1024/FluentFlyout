// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyoutWPF.Classes.Services;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Windows.Media.Control;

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
        _displayedTarget = target;
        CancelSeek();
    }

    private void CancelSeek()
    {
        _seek.Cancel();
        if (Seekbar.IsMouseCaptureWithin) Mouse.Capture(null);
    }

    private void Seekbar_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isCleaningUp || _isHiding || _displayedTarget is not { } target || !_seek.Begin(target))
        {
            e.Handled = true;
            return;
        }

        // Slider handles track clicks itself (IsMoveToPointEnabled). Keep receiving mouse-up
        // outside the slider without preventing the thumb from taking capture.
        if (!Mouse.Capture(Seekbar, CaptureMode.SubTree))
        {
            _seek.Cancel();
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
            if (outcome != SeekOutcome.Accepted)
                Logger.Debug("Seek request ended with {0}", outcome);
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
        var time = TimeSpan.FromSeconds(e.NewValue);
        SeekbarCurrentDuration.Text = time.ToString(time.TotalHours >= 1 ? @"hh\:mm\:ss" : @"mm\:ss");
    }

    private void RestoreSeekbar()
    {
        if (_isCleaningUp || _isHiding || _seek.IsBusy || !IsVisible) return;
        try
        {
            if (GetActiveMediaSession()?.ControlSession?.GetTimelineProperties() is { } timeline)
                UpdateSeekbarCurrentDuration(timeline.Position);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            Logger.Debug(ex, "Player unavailable after seek");
        }
    }
}