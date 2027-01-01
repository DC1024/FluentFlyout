// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Windows;
using FluentFlyout.Classes;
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
    public void EverySupportedLanguageResolvesAllEnglishKeysAndPreservesFormatArguments()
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
                foreach (string key in fallback.Keys)
                {
                    var english = Assert.IsType<string>(fallback[key]);
                    var resolved = Assert.IsType<string>(resources[key]);
                    Assert.False(string.IsNullOrWhiteSpace(resolved), $"{language}/{key}");
                    Assert.Equal(localized[key] as string ?? english, resolved);
                    if (english.Contains('{') || resolved.Contains('{'))
                    {
                        var expected = string.Format(CultureInfo.InvariantCulture, english, "first-argument", "second-argument");
                        var formatted = string.Format(CultureInfo.InvariantCulture, resolved, "first-argument", "second-argument");
                        Assert.Equal(expected.Contains("first-argument"), formatted.Contains("first-argument"));
                        Assert.Equal(expected.Contains("second-argument"), formatted.Contains("second-argument"));
                    }
                }
            }
            return true;
        });
    }

    [Theory]
    [InlineData("fa")]
    [InlineData("zh-CN")]
    public void PersianAndSimplifiedChineseHaveCompleteDictionaries(string language)
    {
        WpfStaHost.Invoke(() =>
        {
            var english = Load("en-US");
            var localized = Load(language);
            Assert.DoesNotContain(english.Keys.Cast<string>(), key => string.IsNullOrWhiteSpace(localized[key] as string));
            return true;
        });
    }

    private static ResourceDictionary Load(string language)
    {
        var assembly = typeof(LocalizationManager).Assembly.GetName().Name;
        var uri = new Uri($"/{assembly};component/Resources/Localization/Dictionary-{language}.xaml", UriKind.Relative);
        return (ResourceDictionary)Application.LoadComponent(uri);
    }
}
