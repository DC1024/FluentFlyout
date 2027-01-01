// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FluentFlyout.Classes;
using FluentFlyout.Classes.Settings;
using FluentFlyout.Controls;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

[CollectionDefinition(nameof(LocalizationTests), DisableParallelization = true)]
public sealed class LocalizationCollection { }

[Collection(nameof(LocalizationTests))]
public sealed class LocalizationTests
{
    [Theory]
    [InlineData("fa", FlowDirection.RightToLeft)]
    [InlineData("ar", FlowDirection.RightToLeft)]
    [InlineData("he", FlowDirection.RightToLeft)]
    [InlineData("fa-IR", FlowDirection.RightToLeft)]
    [InlineData("AR-eg", FlowDirection.RightToLeft)]
    [InlineData("he_IL", FlowDirection.RightToLeft)]
    [InlineData("zh", FlowDirection.LeftToRight)]
    [InlineData("en", FlowDirection.LeftToRight)]
    public void LanguageUsesTheExpectedReadingDirection(string language, FlowDirection expected) =>
        Assert.Equal(expected, LocalizationManager.GetFlowDirection(language));

    [Fact]
    public void UnchangedTrackIsRemeasuredWhenTheLanguageFontChanges()
    {
        WpfStaHost.Invoke(() =>
        {
            var original = SettingsManager.Current;
            try
            {
                SettingsManager.Current = new()
                {
                    FontFamily = "Consolas",
                    TaskbarWidgetFixedWidth = false,
                    TaskbarWidgetAnimated = false,
                    TaskbarWidgetControlsEnabled = false,
                    TaskbarWidgetBackgroundBlur = false
                };
                var widget = new TaskbarWidgetControl();
                widget.UpdateUi("iiiiiiiiiiiiiiiiii", "", null, null);
                var wide = widget.CalculateSize(1.0, 420).logicalWidth;
                SettingsManager.Current.FontFamily = "Arial";
                var narrow = widget.CalculateSize(1.0, 420).logicalWidth;
                Assert.True(narrow < wide, $"Expected a narrower title, got {narrow} after {wide}.");
                SettingsManager.Current.FontFamily = "Consolas";
                Assert.Equal(wide, widget.CalculateSize(1.0, 420).logicalWidth);
            }
            finally { SettingsManager.Current = original; }
            return true;
        });
    }

    [Fact]
    public void LiveSwitchesReplaceOnlyTheActiveDictionaryAndPreservePhysicalCoverDirection()
    {
        WpfStaHost.Invoke(() =>
        {
            var original = SettingsManager.Current;
            var originalCulture = CultureInfo.CurrentUICulture;
            var previousCode = LocalizationManager.LanguageCode;
            var previousWidth = LocalizationManager.maxLength;
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            var english = Load("en-US");
            dictionaries.Add(english);
            var count = dictionaries.Count;
            try
            {
                // Keep the fresh profile in initialization mode to avoid writes to disk.
                SettingsManager.Current = new();
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fa-IR");
                var widget = new TaskbarWidgetControl();
                var cover = Assert.IsType<Grid>(widget.FindName("SongImageContent"));
                var home = new TextBlock();
                home.SetResourceReference(TextBlock.TextProperty, "HomeTitle");
                var host = new Window { Content = home };
                try
                {
                    foreach (var language in new[] { "system", "ar", "he", "zh-CN", "fa", "en-US" })
                    {
                        SettingsManager.Current.AppLanguage = language;
                        LocalizationManager.ApplyLocalization();
                        widget.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                        var tag = language == "system" ? "fa" : language;
                        var localized = Load(tag);
                        Assert.Equal(localized["HomeTitle"], home.Text);
                        Assert.Equal(localized["MatchNoSources"] ?? english["MatchNoSources"],
                            Application.Current.TryFindResource("MatchNoSources"));
                        Assert.Equal(count + (tag == "en-US" ? 0 : 1), dictionaries.Count);
                        Assert.Equal(tag is "fa" or "ar" or "he" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                            widget.FlowDirection);
                        Assert.Equal(FlowDirection.LeftToRight, cover.FlowDirection);
                        Assert.True(LocalizationManager.maxLength > 0);
                    }
                    // A three-letter Windows language must not load the first two letters' dictionary.
                    CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fil-PH");
                    SettingsManager.Current.AppLanguage = "system";
                    LocalizationManager.ApplyLocalization();
                    Assert.Equal(english["HomeTitle"], home.Text);
                    Assert.Equal(count, dictionaries.Count);
                }
                finally { host.Close(); }
            }
            finally
            {
                SettingsManager.Current.AppLanguage = "en-US";
                LocalizationManager.ApplyLocalization();
                dictionaries.Remove(english);
                SettingsManager.Current = original;
                CultureInfo.CurrentUICulture = originalCulture;
                LocalizationManager.LanguageCode = previousCode;
                LocalizationManager.maxLength = previousWidth;
            }
            return true;
        });
    }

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
