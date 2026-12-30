// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

namespace FluentFlyoutWPF.Classes.Services;

// Check the current host every 500 ms. Keep the more expensive display
// enumeration, new UIA requests and window-region work at the old idle rate.
internal sealed class TaskbarPositionPoll
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan IdleRefresh = TimeSpan.FromMilliseconds(1500);
    internal readonly record struct Host(nint Handle, int Left, int Top, int Right, int Bottom, uint Dpi);

    private Host? _previous;
    private TimeSpan _refreshedAt;

    public bool ShouldRefresh(TimeSpan now, Host host, bool elementChanged)
    {
        if (!elementChanged && _previous == host && now - _refreshedAt < IdleRefresh)
            return false;

        _previous = host;
        _refreshedAt = now;
        return true;
    }
}