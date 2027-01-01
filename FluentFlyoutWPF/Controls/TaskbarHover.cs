// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FluentFlyout.Controls;

/// <summary>Shared hover feedback for the media widget and visualizer.</summary>
internal sealed class TaskbarHover
{
    private readonly Border _surface;
    private readonly Border _edge;
    private readonly SolidColorBrush _background = new(Colors.Transparent) { Opacity = 0 };

    internal TaskbarHover(Border surface, Border edge, Func<bool>? canHover = null, Action? onEnter = null)
    {
        _surface = surface;
        _edge = edge;
        Reset();
        surface.MouseEnter += (_, _) =>
        {
            if (!surface.IsHitTestVisible || canHover?.Invoke() == false) return;
            onEnter?.Invoke();
            WindowsThemeDetector.GetWindowsTheme(out _, out var theme);
            bool dark = theme == WindowsThemeDetector.ThemeMode.Dark;
            // Reclaim the private brush if a theme or template replaced it with a frozen resource.
            surface.Background = _background;
            _background.Color = dark ? Color.FromArgb(197, 255, 255, 255) : Colors.White;
            edge.BorderBrush = new SolidColorBrush(Color.FromArgb(93, 255, 255, 255)) { Opacity = dark ? 0.25 : 1 };
            FadeTo(dark ? 0.075 : 0.6, EasingMode.EaseOut);
        };

        // Leaving must clear feedback even when the title or audio disappeared first.
        surface.MouseLeave += (_, _) =>
        {
            edge.BorderBrush = Brushes.Transparent;
            FadeTo(0, EasingMode.EaseInOut);
        };
        surface.IsHitTestVisibleChanged += ResetIfUnavailable;
        surface.IsVisibleChanged += ResetIfUnavailable;
        surface.Unloaded += (_, _) => Reset();
    }

    private void ResetIfUnavailable(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false) Reset();
    }

    internal void Reset()
    {
        _background.BeginAnimation(Brush.OpacityProperty, null);
        _background.Opacity = 0;
        _surface.Background = _background;
        _edge.BorderBrush = Brushes.Transparent;
    }

    private void FadeTo(double opacity, EasingMode easing)
    {
        double from = _background.Opacity;
        _background.Opacity = opacity;
        _background.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(from, opacity, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = easing },
            FillBehavior = FillBehavior.Stop
        });
    }
}
