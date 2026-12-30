// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows.Threading;
using FluentFlyoutWPF.Classes.Services;
using Xunit;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace FluentFlyout.Lyrics.Tests;

public sealed class TaskbarAutoHideTests
{
    [Theory]
    [InlineData(PlaybackStatus.Paused)]
    [InlineData(PlaybackStatus.Closed)]
    [InlineData(null)]
    [InlineData(PlaybackStatus.Playing)]
    public void DisablingAutoHideInvalidatesPendingPause(PlaybackStatus? next)
    {
        WpfStaHost.Invoke(() =>
        {
            bool enabled = true, visible = true;
            var hide = new TaskbarAutoHide(() => enabled, value => visible = value);
            hide.Update(PlaybackStatus.Paused, visible);
            var timer = Assert.IsType<DispatcherTimer>(hide.Pending);
            Assert.True(timer.IsEnabled);
            Assert.Equal(TimeSpan.FromMilliseconds(750), timer.Interval);

            enabled = false;
            hide.Update(next, visible);
            Assert.False(timer.IsEnabled);
            Assert.Null(hide.Pending);
            hide.OnTick(timer, EventArgs.Empty);
            Assert.True(visible);
            return true;
        });
    }

    [Fact]
    public void ReEnablingStartsAFreshDelayAndIgnoresAlreadyQueuedTicks()
    {
        WpfStaHost.Invoke(() =>
        {
            bool enabled = true, visible = true;
            var hide = new TaskbarAutoHide(() => enabled, value => visible = value);
            hide.Update(PlaybackStatus.Paused, visible);
            var old = Assert.IsType<DispatcherTimer>(hide.Pending);
            enabled = false;
            hide.Update(PlaybackStatus.Paused, visible);
            enabled = true;
            hide.Update(PlaybackStatus.Paused, visible);
            var current = Assert.IsType<DispatcherTimer>(hide.Pending);
            Assert.NotSame(old, current);

            hide.OnTick(old, EventArgs.Empty);
            hide.Update(PlaybackStatus.Closed, visible);
            Assert.True(visible);
            Assert.Same(current, hide.Pending);
            Assert.True(current.IsEnabled);
            hide.OnTick(current, EventArgs.Empty);
            Assert.False(visible);
            Assert.False(current.IsEnabled);
            hide.Update(null, visible);
            Assert.Null(hide.Pending);
            Assert.False(visible);
            hide.Update(PlaybackStatus.Playing, visible);
            Assert.True(visible);
            return true;
        });
    }

    [Fact]
    public void TickRechecksSettingsEvenWithoutAnotherMediaEvent()
    {
        WpfStaHost.Invoke(() =>
        {
            bool enabled = true, visible = true;
            var hide = new TaskbarAutoHide(() => enabled, value => visible = value);
            hide.Update(PlaybackStatus.Paused, visible);
            enabled = false;
            hide.OnTick(hide.Pending, EventArgs.Empty);
            Assert.True(visible);
            Assert.Null(hide.Pending);
            return true;
        });
    }
}
