// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Lyrics.Layout;
using System.Drawing;

namespace FluentFlyoutWPF.Classes.Services;

internal sealed record TaskbarSnapshot(Rectangle Frame, Rectangle Widgets, Rectangle[] Buttons)
{
    internal bool SameBounds(TaskbarSnapshot? other) =>
        other != null && Frame == other.Frame && Widgets == other.Widgets &&
        Buttons.AsSpan().SequenceEqual(other.Buttons);

    // UIA and user32 report screen coordinates. Clip on both axes before
    // translating to the selected taskbar's origin, including negative monitors.
    internal List<TaskbarInterval> Occupied(Rectangle taskbar, bool vertical, bool padWidgets, Rectangle? tray)
    {
        var intervals = new List<TaskbarInterval>(Buttons.Length + 2);
        foreach (var button in Buttons) Add(button);
        if (padWidgets) Add(Widgets);
        if (tray is { } bounds) Add(bounds);
        return intervals;

        void Add(Rectangle bounds)
        {
            var clipped = Rectangle.Intersect(taskbar, bounds);
            if (clipped.Width <= 0 || clipped.Height <= 0) return;
            intervals.Add(vertical
                ? new TaskbarInterval(clipped.Top - taskbar.Top, clipped.Bottom - taskbar.Top)
                : new TaskbarInterval(clipped.Left - taskbar.Left, clipped.Right - taskbar.Left));
        }
    }
}

// Dispatcher-owned. Only completed tasks may be read. Never wait on a worker
// which could itself be waiting for a response from our taskbar child window.
internal sealed class TaskbarSnapshotCache(Func<nint, Task<TaskbarSnapshot?>> query)
{
    private TaskbarPositionPoll.Host? _host;
    private Task<TaskbarSnapshot?>? _pending;
    private TaskbarSnapshot? _current;
    private TimeSpan? _started;

    internal bool HasNewBounds => _pending is { IsCompletedSuccessfully: true } &&
        _pending.Result is { } next && !next.SameBounds(_current);

    internal void Reset()
    {
        _host = null;
        _pending = null;
        _current = null;
        _started = null;
    }

    internal TaskbarSnapshot? Get(TaskbarPositionPoll.Host host, TimeSpan now)
    {
        if (_host != host)
        {
            Reset();
            _host = host;
        }
        if (_pending is { IsCompleted: true })
        {
            if (_pending.IsCompletedSuccessfully)
                _current = _pending.Result ?? _current;
            else
                _ = _pending.Exception;
            _pending = null;
        }
        if (_pending == null && (_started == null || now - _started >= TaskbarPositionPoll.Interval))
        {
            _started = now;
            _pending = query(host.Handle);
        }
        return _current;
    }
}