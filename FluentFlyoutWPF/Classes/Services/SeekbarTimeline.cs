// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

namespace FluentFlyoutWPF.Classes.Services;

internal readonly record struct SeekbarTimeline(
    TimeSpan Position, TimeSpan Maximum, TimeSpan End, DateTimeOffset LastUpdated, bool Playing)
{
    public bool CanSeek => Maximum >= TimeSpan.FromSeconds(1);

    public TimeSpan PositionAt(DateTimeOffset now)
    {
        if (!CanSeek) return TimeSpan.Zero;
        var limit = End > TimeSpan.Zero && End < Maximum ? End : Maximum;
        var raw = TimeSpan.FromTicks(Math.Clamp(Position.Ticks, 0, limit.Ticks));
        var age = now - LastUpdated;
        // Some players use the FILETIME epoch or retain the previous track's timestamp.
        if (!Playing || LastUpdated <= DateTimeOffset.UnixEpoch || age <= TimeSpan.Zero || age > Maximum)
            return raw;

        return age >= limit - raw ? limit : raw + age;
    }
}