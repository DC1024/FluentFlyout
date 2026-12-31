// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Lyrics.Layout;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class TaskbarWidgetSlotTests
{
    [Theory]
    [InlineData(48)]  // Start only
    [InlineData(96)]  // Start and search icon
    [InlineData(320)] // Expanded search box
    public void StartAnchorUsesTheActualGapEvenWhenWidgetsAreOff(int occupiedEnd)
    {
        var slot = TaskbarWidgetSlot.Find(1920, 240, 0, 0, 1, [new(0, 48), new(48, occupiedEnd), new(1680, 1920)]);
        Assert.True(slot.HasValue);
        var placement = slot.Value.Arrange(240, false, 0);
        Assert.Equal(occupiedEnd + 8, placement.WidgetStart);
        Assert.Equal(240, slot.Value.WidgetLimit);
    }

    [Theory]
    [InlineData(0, 0, 1.0)]
    [InlineData(0, 1, 1.5)]
    [InlineData(1, 0, 1.25)]
    [InlineData(1, 1, 2.0)]
    [InlineData(2, 0, 2.0)]
    [InlineData(2, 1, 1.75)]
    public void LyricsAndSpectrumStayInsideOneFreeSpan(int position, int side, double dpi)
    {
        TaskbarInterval[] blocked = [new(0, 165.5), new(640, 1312), new(1624.1, 1920)];
        int visualizer = (int)Math.Ceiling(84 * dpi);
        var slot = TaskbarWidgetSlot.Find(1920, (int)(480 * dpi), visualizer, position, dpi, blocked);
        Assert.True(slot.HasValue);
        Assert.Equal(visualizer, slot.Value.VisualizerWidth);
        foreach (int offset in new[] { -2000, -15, 0, 24, 2000 })
        {
            var width = slot.Value.WidgetLimit;
            var placement = slot.Value.Arrange(width, side == 0, offset);
            int left = Math.Min(placement.WidgetStart, placement.VisualizerStart);
            int right = Math.Max(placement.WidgetStart + width, placement.VisualizerStart + visualizer);
            Assert.Equal(side == 0, placement.VisualizerStart < placement.WidgetStart);
            Assert.True(right - left >= width + visualizer);
            Assert.InRange(left, 0, 1920);
            Assert.InRange(right, left, 1920);
            Assert.All(blocked, r => Assert.True(right <= r.Start || left >= r.End));
        }
    }

    [Fact]
    public void NearEndFollowsReplacementTrayAndRealMeasuredWidth()
    {
        foreach (int tray in new[] { 1680, 1492, 1770, 1680 })
        {
            var slot = TaskbarWidgetSlot.Find(1920, 300, 0, 2, 1, [new(0, 400), new(tray, 1920)]);
            Assert.True(slot.HasValue);
            var placement = slot.Value.Arrange(240, false, 0);
            Assert.Equal(tray - 8 - 240, placement.WidgetStart);
            Assert.Equal(placement.WidgetStart - 10, slot.Value.Arrange(240, false, -10).WidgetStart);
        }
    }

    [Fact]
    public void DropSpectrumBeforeHidingWidgetThenRecoverWhenSpaceReturns()
    {
        TaskbarWidgetSlot? Find(int end) =>
            TaskbarWidgetSlot.Find(1000, 480, 84, 2, 1, [new(0, 640), new(end, 1000)]);

        Assert.Null(Find(740));
        var compact = Find(800);
        Assert.True(compact.HasValue);
        Assert.Equal(144, compact.Value.WidgetLimit);
        Assert.Equal(0, compact.Value.VisualizerWidth);
        Assert.Equal(648, compact.Value.Arrange(144, true, 0).WidgetStart);
        Assert.Equal(84, Find(960)?.VisualizerWidth);
    }

    [Fact]
    public void UnknownBoundsCannotCreateAFullWidthHitRegion()
    {
        Assert.Null(TaskbarWidgetSlot.Find(1920, 240, 0, 0, 1, null));
        Assert.Null(TaskbarWidgetSlot.Find(1920, 240, 0, 2, 1, [new(0, 1920)]));
        Assert.Null(TaskbarWidgetSlot.Find(0, 240, 0, 0, 1, []));
    }

    [Fact]
    public void ShortCoverAndCenteredContentUseMeasuredWidth()
    {
        var slot = TaskbarWidgetSlot.Find(1080, 52, 0, 1, 1.5, [new(0, 80), new(850, 1080)]);
        Assert.True(slot.HasValue);
        Assert.Equal(52, slot.Value.WidgetLimit);
        Assert.Equal(520, slot.Value.Arrange(40, false, 0).WidgetStart);
    }
}
