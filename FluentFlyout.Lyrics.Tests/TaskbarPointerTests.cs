// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FluentFlyout.Classes.Settings;
using FluentFlyout.Controls;
using FluentFlyoutWPF.Classes.Converters;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

[Collection(nameof(VisualizerLifecycleTests))]
public sealed class TaskbarPointerTests
{
    [Fact]
    public void WidgetClearsHoverEvenIfTheTrackDisappearsBeforeMouseLeave()
    {
        WpfStaHost.Invoke(() =>
        {
            var widget = new TaskbarWidgetControl();
            var surface = Assert.IsType<Border>(widget.FindName("MainBorder"));
            var edge = Assert.IsType<Border>(widget.FindName("TopBorder"));
            var title = Assert.IsType<TextBlock>(widget.FindName("SongTitle"));
            Hover(surface, true);
            Assert.Same(Brushes.Transparent, edge.BorderBrush);

            title.Text = "Playing";
            surface.Background = Brushes.Transparent;
            Hover(surface, true);
            Assert.NotSame(Brushes.Transparent, edge.BorderBrush);
            Assert.NotSame(Brushes.Transparent, surface.Background);
            title.Text = string.Empty;
            Hover(surface, false);
            Assert.Same(Brushes.Transparent, edge.BorderBrush);

            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = Mouse.MouseWheelEvent };
            surface.RaiseEvent(wheel);
            Assert.False(wheel.Handled); // no connected mixer
            return true;
        });
    }

    [Theory]
    [InlineData("clickable")]
    [InlineData("content")]
    [InlineData("enabled")]
    public void VisualizerUnavailableDuringHoverImmediatelyClearsTheBorderAndStopsInput(string change)
    {
        WpfStaHost.Invoke(() =>
        {
            var previous = SettingsManager.Current;
            var converters = new ResourceDictionary { ["BoolToVisibleCollapsedConverter"] = new BoolToVisibleCollapsedConverter() };
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            dictionaries.Add(converters);
            try
            {
                // Create the control with capture disabled. Change only the bindings
                // of this initializing profile, without opening a real audio endpoint.
                SettingsManager.Current = new();
                var settings = SettingsManager.Current;
                var control = new TaskbarVisualizerControl();
                var surface = Assert.IsType<Border>(control.FindName("MainBorder"));
                var edge = Assert.IsType<Border>(control.FindName("TopBorder"));
                settings.TaskbarVisualizerEnabled = true;
                settings.TaskbarVisualizerHasContent = true;
                control.Measure(new Size(84, 40));
                control.Arrange(new Rect(0, 0, 84, 40));
                control.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Assert.True(control.IsHitTestVisible);
                Hover(surface, true);
                Assert.NotSame(Brushes.Transparent, edge.BorderBrush);

                switch (change)
                {
                    case "clickable": settings.TaskbarVisualizerClickable = false; break;
                    case "content": settings.TaskbarVisualizerHasContent = false; break;
                    case "enabled": settings.TaskbarVisualizerEnabled = false; break;
                }
                control.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Assert.False(control.IsHitTestVisible);
                Assert.Same(Brushes.Transparent, edge.BorderBrush);
                Assert.Equal(0, surface.Background.Opacity);
                Hover(surface, true);
                Assert.Same(Brushes.Transparent, edge.BorderBrush);

                settings.TaskbarVisualizerEnabled = true;
                settings.TaskbarVisualizerClickable = true;
                settings.TaskbarVisualizerHasContent = true;
                control.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Assert.True(control.IsHitTestVisible);
                Hover(surface, true);
                Assert.NotSame(Brushes.Transparent, edge.BorderBrush);
                surface.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                Assert.Same(Brushes.Transparent, edge.BorderBrush);
                Assert.Equal(0, surface.Background.Opacity);
            }
            finally
            {
                SettingsManager.Current = previous;
                dictionaries.Remove(converters);
            }
            return true;
        });
    }

    private static void Hover(Border surface, bool enter) =>
        surface.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
        {
            RoutedEvent = enter ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent
        });
}
