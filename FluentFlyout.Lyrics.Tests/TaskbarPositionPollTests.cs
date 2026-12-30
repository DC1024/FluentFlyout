// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyoutWPF.Classes.Services;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class TaskbarPositionPollTests
{
    private static readonly TaskbarPositionPoll.Host Main = new(1, 0, 1032, 1920, 1080, 96);

    [Fact]
    public void IdleHostKeepsThePreviousFullLayoutBudget()
    {
        var poll = new TaskbarPositionPoll();
        Assert.Equal(TimeSpan.FromMilliseconds(500), TaskbarPositionPoll.Interval);
        int refreshes = 0;
        for (var now = TimeSpan.Zero; now < TimeSpan.FromMinutes(1); now += TaskbarPositionPoll.Interval)
        {
            if (poll.ShouldRefresh(now, Main, elementChanged: false)) refreshes++;
        }
        Assert.Equal(40, refreshes);
    }

    [Fact]
    public void HostChangesAndNewAutomationBoundsBypassIdleDelay()
    {
        var poll = new TaskbarPositionPoll();
        var now = TimeSpan.Zero;
        var host = Main;
        Assert.True(poll.ShouldRefresh(now, host, false));
        now += TaskbarPositionPoll.Interval;
        Assert.False(poll.ShouldRefresh(now, host, false));
        TaskbarPositionPoll.Host[] changes =
        [
            Main with { Handle = 2 },
            Main with { Handle = 2, Dpi = 144 },
            Main with { Handle = 2, Dpi = 144, Top = 1008 }
        ];
        foreach (var next in changes)
        {
            now += TaskbarPositionPoll.Interval;
            Assert.True(poll.ShouldRefresh(now, next, false));
            host = next;
        }
        Assert.True(poll.ShouldRefresh(now + TaskbarPositionPoll.Interval, host, elementChanged: true));
        Assert.False(poll.ShouldRefresh(now + TaskbarPositionPoll.Interval * 2, host, elementChanged: false));
    }
}
