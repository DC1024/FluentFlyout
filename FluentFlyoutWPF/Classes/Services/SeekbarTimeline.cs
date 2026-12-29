// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

namespace FluentFlyoutWPF.Classes.Services;

internal readonly record struct SeekbarTimeline(
    TimeSpan Position, TimeSpan Maximum, TimeSpan End, DateTimeOffset LastUpdated, bool Playing, TimeSpan Start = default)
{
    // Evaluate freshness once at observation. Time spent displaying an initially
    // valid sample must not make progress jump back to its original position.
    internal DateTimeOffset? ObservedAt { get; init; }

    // A poll can return the very same sample. Its first observation still
    // determines freshness. A seek, state change or new timestamp starts over.
    public SeekbarTimeline WithFirstObservation(SeekbarTimeline? previous)
    {
        if (previous is not { ObservedAt: not null } prior) return this;
        return (this with { ObservedAt = prior.ObservedAt }) == prior ? prior : this;
    }

    public bool CanSeek => Maximum >= TimeSpan.FromSeconds(1);

    // The widget can display read-only timelines even when the player disallows seeking.
    // Its progress is relative to StartTime, unlike the flyout's absolute seek target.
    public SeekbarTimeline ForWidget()
    {
        var limit = Maximum > Start ? Maximum : End;
        if (End > Start && End < limit) limit = End;
        if (limit <= Start || (Start < TimeSpan.Zero && limit > TimeSpan.MaxValue + Start)) return default;

        var duration = limit - Start;
        return new SeekbarTimeline(TimeSpan.FromTicks(Math.Clamp(Position.Ticks, Start.Ticks, limit.Ticks)) - Start,
            duration, duration, LastUpdated, Playing)
        {
            ObservedAt = ObservedAt ?? DateTimeOffset.UtcNow
        };
    }

    public TimeSpan PositionAt(DateTimeOffset now)
    {
        if (!CanSeek) return TimeSpan.Zero;
        var limit = End > TimeSpan.Zero && End < Maximum ? End : Maximum;
        var raw = TimeSpan.FromTicks(Math.Clamp(Position.Ticks, 0, limit.Ticks));
        var age = now - LastUpdated;
        // Some players use the FILETIME epoch or retain the previous track's timestamp.
        if (!Playing || LastUpdated <= DateTimeOffset.UnixEpoch || age <= TimeSpan.Zero ||
            (ObservedAt ?? now) - LastUpdated > Maximum)
            return raw;

        return age >= limit - raw ? limit : raw + age;
    }
}