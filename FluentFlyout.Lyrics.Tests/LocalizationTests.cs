// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Classes;
using System.Windows;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class LocalizationTests
{
    [Theory]
    [InlineData("fa", FlowDirection.RightToLeft)]
    [InlineData("ar", FlowDirection.RightToLeft)]
    [InlineData("he", FlowDirection.RightToLeft)]
    [InlineData("zh", FlowDirection.LeftToRight)]
    [InlineData("en", FlowDirection.LeftToRight)]
    public void LanguageUsesTheExpectedReadingDirection(string language, FlowDirection expected) =>
        Assert.Equal(expected, LocalizationManager.GetFlowDirection(language));

    [Fact]
    public void SupportedDictionariesLoadAlongsideTheDefaultLyricStrings()
    {
        WpfStaHost.Invoke(() =>
        {
            var languages = LocalizationManager.SupportedLanguages.Values;
            Assert.Contains("fa", languages);
            var fallback = Load("en-US");
            foreach (var language in languages.Where(code => code != "system"))
            {
                var localized = Load(language);
                var resources = new ResourceDictionary { MergedDictionaries = { fallback, localized } };
                Assert.False(string.IsNullOrWhiteSpace(resources["LyricsTitle"] as string), language);
                Assert.False(string.IsNullOrWhiteSpace(resources["MatchTrackChanged"] as string), language);
                if (language is "zh-CN" or "fa")
                {
                    Assert.NotNull(localized["TaskbarWidgetSeekbarModeCoverProgress"]);
                    Assert.NotNull(localized["KeyboardHookFlyoutActivationTitle"]);
                }
            }
            return true;
        });

        static ResourceDictionary Load(string language)
        {
            var assembly = typeof(LocalizationManager).Assembly.GetName().Name;
            var uri = new Uri($"/{assembly};component/Resources/Localization/Dictionary-{language}.xaml", UriKind.Relative);
            return (ResourceDictionary)Application.LoadComponent(uri);
        }
    }
}
