// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows.Threading;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace FluentFlyoutWPF.Classes.Services;

// All transitions run on the window's dispatcher. A repeated pause must not
// restart the delay or bring a previously hidden widget back on screen.
internal sealed class TaskbarAutoHide(Func<bool> enabled, Action<bool> setVisible)
{
    internal DispatcherTimer? Pending { get; private set; }

    public void Update(PlaybackStatus? status, bool visible)
    {
        if (!enabled() || status == PlaybackStatus.Playing)
        {
            Cancel();
            setVisible(true);
            return;
        }

        if (!visible || Pending is not null) return;
        Pending = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        Pending.Tick += OnTick;
        Pending.Start();
    }

    public void Cancel()
    {
        if (Pending is not { } timer) return;
        timer.Stop();
        timer.Tick -= OnTick;
        Pending = null;
    }

    internal void OnTick(object? sender, EventArgs args)
    {
        // A queued callback from a previous delay cannot consume a newer one.
        if (Pending is null || sender != Pending) return;
        Cancel();
        if (enabled()) setVisible(false);
    }
}