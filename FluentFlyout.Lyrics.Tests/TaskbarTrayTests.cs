// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Classes;
using FluentFlyout.Lyrics.Layout;
using FluentFlyoutWPF.Classes.Services;
using System.Runtime.InteropServices;
using Xunit;
using Rect = System.Windows.Rect;

namespace FluentFlyout.Lyrics.Tests;

public sealed class TaskbarTrayTests
{
    [Fact]
    public void ReplacingOnlyTheNativeChildDoesNotLeaveAnOffscreenWidget()
    {
        // A private, invisible hierarchy exercises user32 without touching Explorer.
        nint parent = CreateWindowEx(0, "STATIC", null, 0x80000000, 0, 0, 1920, 48, 0, 0, 0, 0);
        Assert.NotEqual(0, parent);
        try
        {
            foreach (int left in new[] { 1680, 1540, 1770 })
            {
                var child = CreateWindowEx(0, "STATIC", null, 0x40000000, left, 0, 1920 - left, 48, parent, 0, 0, 0);
                Assert.NotEqual(0, child);
                var tray = TaskbarShell.GetChildBounds(parent, "STATIC");
                Assert.Equal(left, tray?.Left);
                var slot = TaskbarWidgetSlot.Find(1920, 240, 0, 2, 1, [new(0, 320), new(tray!.Value.Left, 1920)]);
                Assert.True(slot.HasValue);
                Assert.Equal(left - 248, slot.Value.Arrange(240, false, 0).WidgetStart);
                Assert.True(DestroyWindow(child));
                Assert.Null(TaskbarShell.GetChildBounds(parent, "STATIC"));
            }
        }
        finally
        {
            DestroyWindow(parent);
        }
    }

    [Fact]
    public void NativeClickRegionExcludesStartSearchTrayAndTheGapBetweenControls()
    {
        nint window = CreateWindowEx(0, "STATIC", null, 0x80000000, 0, 0, 1920, 48, 0, 0, 0, 0);
        Assert.NotEqual(0, window);
        var region = NativeMethods.CreateRectRgn(0, 0, 0, 0);
        try
        {
            var slot = TaskbarWidgetSlot.Find(1920, 240, 84, 0, 1, [new(0, 96), new(1680, 1920)]);
            Assert.True(slot.HasValue);
            var placement = slot.Value.Arrange(240, true, 0);
            var widget = new Rect(placement.WidgetStart, 4, 240, 40);
            var spectrum = new Rect(placement.VisualizerStart, 4, 84, 40);
            Assert.True(TaskbarShell.TryApplyRegion(window, widget, spectrum));
            Assert.NotEqual(0, GetWindowRgn(window, region));
            for (int x = 0; x < 1920; x++)
            {
                bool expected = (x >= 104 && x < 188) || (x >= 192 && x < 432);
                Assert.Equal(expected, PtInRegion(region, x, 24));
            }
            Assert.True(TaskbarShell.TryApplyRegion(window, Rect.Empty, Rect.Empty));
            Assert.NotEqual(0, GetWindowRgn(window, region));
            Assert.False(PtInRegion(region, 200, 24));

            Assert.True(TaskbarShell.TryApplyRegion(window, widget, Rect.Empty));
            Assert.NotEqual(0, GetWindowRgn(window, region));
            Assert.True(PtInRegion(region, 200, 24));
            Assert.False(PtInRegion(region, 120, 24));
        }
        finally
        {
            NativeMethods.DeleteObject(region);
            DestroyWindow(window);
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(nint window, nint region);

    [DllImport("gdi32.dll")]
    private static extern bool PtInRegion(nint region, int x, int y);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string? title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint window);
}
