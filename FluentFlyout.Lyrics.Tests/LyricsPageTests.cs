// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using FluentFlyoutWPF.Classes.Converters;
using FluentFlyoutWPF.Pages;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class LyricsPageTests
{
    [Fact]
    public void SearchSettings_LoadWithManualSelectionDisabledUntilATrackIsLoaded()
    {
        WpfStaHost.Invoke(() =>
        {
            var resources = Application.Current.Resources;
            var pageResources = new ResourceDictionary
            {
                [typeof(Wpf.Ui.Controls.InfoBar)] = new Style(typeof(Wpf.Ui.Controls.InfoBar)),
                ["LyricsColorBrushConverter"] = new LyricsColorBrushConverter(),
            };
            resources.MergedDictionaries.Add(pageResources);
            try
            {
                var page = new LyricsPage();
                Assert.NotNull(page.FindName("LyricsSearchCard"));
                Assert.NotNull(page.FindName("LyricsMatchCard"));
                Assert.False(Assert.IsType<StackPanel>(page.FindName("MatchForm")).IsEnabled);
                Assert.Equal(Visibility.Collapsed, Assert.IsType<StackPanel>(page.FindName("MatchResults")).Visibility);
                Assert.False(Assert.IsType<CheckBox>(page.FindName("MatchRemember")).IsChecked);
            }
            finally
            {
                resources.MergedDictionaries.Remove(pageResources);
            }

            return true;
        });
    }
}
