// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Lyrics.Layout;
using FluentFlyoutWPF.Classes.Services;
using System.Drawing;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class TaskbarSnapshotTests
{
    private static readonly TaskbarPositionPoll.Host Host = new(1, 0, 1032, 1920, 1080, 96);
    private static readonly TaskbarSnapshot Visible = new(default, default, [new(0, 1032, 48, 48)]);

    [Fact]
    public void ClipControlsToTheSelectedMonitorBeforePlacing()
    {
        var frame = new Rectangle(-1920, 1032, 1920, 48);
        var snapshot = new TaskbarSnapshot(frame, default,
        [
            new(-1930, 1032, 58, 48), new(-1872, 1032, 48, 48), // Start + search
            new(-1260, 1034, 400, 42), // pinned icons
            new(-1824, 990, 800, 42), new(0, 1032, 1880, 48) // other screens
        ]);
        var occupied = snapshot.Occupied(frame, false, true, new(-240, 1032, 240, 48));
        Assert.Equal([new(0, 48), new(48, 96), new(660, 1060), new(1680, 1920)], occupied);
        var slot = TaskbarWidgetSlot.Find(frame.Width, 240, 0, 0, 1, occupied);
        Assert.True(slot.HasValue);
        Assert.Equal(104, slot.Value.Arrange(240, false, 0).WidgetStart);
    }

    [Fact]
    public void VerticalTaskbarUsesItsOwnOriginAndTheSameSafetyGap()
    {
        var frame = new Rectangle(0, -1080, 48, 1080);
        var snapshot = new TaskbarSnapshot(frame, new(0, -1080, 48, 80), [new(0, -500, 48, 150)]);
        var occupied = snapshot.Occupied(frame, true, true, new(0, -140, 48, 140));
        var slot = TaskbarWidgetSlot.Find(frame.Height, 400, 0, 2, 1, occupied);
        Assert.True(slot.HasValue);
        Assert.Equal(194, slot.Value.WidgetLimit);
        Assert.Equal(738, slot.Value.Arrange(194, false, 0).WidgetStart);
    }

    [Fact]
    public void SlowQueryCannotBlockOrStartOneRequestPerFrame()
    {
        var first = new TaskCompletionSource<TaskbarSnapshot?>();
        var next = new TaskCompletionSource<TaskbarSnapshot?>();
        int count = 0;
        var cache = new TaskbarSnapshotCache(_ => ++count == 1 ? first.Task : next.Task);
        Assert.Null(cache.Get(Host, TimeSpan.Zero));
        Assert.False(cache.HasNewBounds);
        first.SetResult(Visible);
        Assert.True(cache.HasNewBounds);
        for (int ms = 1; ms < 5000; ms += 10)
        {
            Assert.Same(Visible, cache.Get(Host, TimeSpan.FromMilliseconds(ms)));
            Assert.False(cache.HasNewBounds);
            Assert.Equal(ms < 500 ? 1 : 2, count);
        }
        next.SetResult(new TaskbarSnapshot(default, default, [new(0, 1032, 48, 48)]));
        Assert.False(cache.HasNewBounds);
    }

    [Fact]
    public void LateQueryFromPreviousScreenOrDpiCannotMoveWidget()
    {
        var current = Host;
        foreach (var changed in new[] { Host with { Handle = 2 }, Host with { Dpi = 144 }, Host with { Top = 1010 } })
        {
            var old = new TaskCompletionSource<TaskbarSnapshot?>();
            var replacement = new TaskCompletionSource<TaskbarSnapshot?>();
            int count = 0;
            var cache = new TaskbarSnapshotCache(_ => ++count == 1 ? old.Task : replacement.Task);
            Assert.Null(cache.Get(current, TimeSpan.Zero));
            Assert.Null(cache.Get(changed, TimeSpan.FromMilliseconds(50)));
            old.SetResult(Visible);
            Assert.False(cache.HasNewBounds);
            Assert.Null(cache.Get(changed, TimeSpan.FromMilliseconds(100)));
            var newer = new TaskbarSnapshot(default, default, [new(400, 1032, 200, 48)]);
            replacement.SetResult(newer);
            Assert.True(cache.HasNewBounds);
            Assert.Same(newer, cache.Get(changed, TimeSpan.FromMilliseconds(150)));
            cache.Reset();
            Assert.Null(cache.Get(changed, TimeSpan.FromMilliseconds(200)));
            current = changed;
        }
    }

    [Fact]
    public void FailureKeepsPreviousBoundsAndRetryCanReplaceThem()
    {
        var changed = new TaskbarSnapshot(default, default, [new(0, 1032, 200, 48)]);
        var responses = new Queue<TaskbarSnapshot?>([Visible, null, changed]);
        var cache = new TaskbarSnapshotCache(_ => Task.FromResult(responses.Dequeue()));
        Assert.Null(cache.Get(Host, TimeSpan.Zero));
        Assert.Same(Visible, cache.Get(Host, TimeSpan.FromMilliseconds(500)));
        Assert.Same(Visible, cache.Get(Host, TimeSpan.FromMilliseconds(1000)));
        Assert.True(cache.HasNewBounds);
        Assert.Same(changed, cache.Get(Host, TimeSpan.FromMilliseconds(1001)));
    }
}
