// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Classes.Settings;
using FluentFlyout.Classes.Utils;
using System.Globalization;
using System.Windows;

namespace FluentFlyout.Classes;

public static class LocalizationManager
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    public static double maxLength = 0;

    // Primary language of the dictionary currently in use.
    public static string LanguageCode { get; set; } = string.Empty;

    // dictionary of supported languages where key is the local language name and value is the language/culture code
    // check https://simplelocalize.io/data/locales/ for additional language info
    private static readonly Dictionary<string, string> _supportedLanguages = new()
    {
        { "System", "system" },
        { "English", "en-US" },
        { "العربية", "ar" },                // Arabic
        { "català", "ca" },                 // Catalan
        { "中文（简体）", "zh-CN" },          // Chinese (Simplified)
        { "中文（繁體）", "zh-TW" },          // Chinese (Traditional)
        { "hrvatski jezik", "hr" },         // Croatian
        { "čeština", "cs" },                // Czech
        { "Nederlands", "nl" },             // Dutch
        { "suomi", "fi" },                  // Finnish
        { "français", "fr" },               // French
        { "Deutsch", "de" },                // German
        { "עברית", "he" },                  // Hebrew
        { "हिन्दी", "hi" },                    // Hindi
        { "magyar", "hu" },                 // Hungarian
        { "Bahasa Indonesia", "id" },       // Indonesian
        { "Italiano", "it" },               // Italian
        { "日本語", "ja" },                  // Japanese
        { "한국어", "ko" },                  // Korean
        { "فارسی", "fa" },                  // Persian
        { "polski", "pl" },                 // Polish
        { "Português (Brasil)", "pt-BR" },  // Portuguese (Brazil)
        { "Русский", "ru" },                // Russian
        { "slovenčina", "sk" },             // Slovak
        { "Español", "es" },                // Spanish
        { "தமிழ்", "ta" },                  // Tamil
        { "ไทย", "th" },                    // Thai
        { "Türkçe", "tr" },                 // Turkish
        { "Українська", "uk" },             // Ukrainian
        { "Tiếng Việt", "vi" },             // Vietnamese
    };

    // dictionary of font families for specific languages, priorities are switched around
    private static readonly Dictionary<string, string> _languageFontFamilies = new()
    {
        { "default", "Segoe UI Variable, Microsoft YaHei UI, Yu Gothic UI, Malgun Gothic" }, // default support for multiple languages
        //{ "zh-CN", "Segoe UI Variable, Microsoft YaHei UI, Yu Gothic UI, Malgun Gothic" }, // same as default
        { "zh-TW", "Segoe UI Variable, Microsoft JhengHei UI, Yu Gothic UI, Malgun Gothic" },
        { "ja", "Segoe UI Variable, Yu Gothic UI, Microsoft YaHei UI, Malgun Gothic" },
        { "ko", "Segoe UI Variable, Malgun Gothic, Microsoft YaHei UI, Yu Gothic UI" },
    };

    // right-to-left languages
    private static readonly HashSet<string> _rtlLanguages = ["ar", "fa", "he"];

    // readonly property to access supported languages
    public static Dictionary<string, string> SupportedLanguages => _supportedLanguages;

    // WPF normally falls back to the English dictionary. These callers also
    // need usable text while resources are unavailable or have the wrong type.
    internal static string GetText(string key, string fallback) =>
        Application.Current?.TryFindResource(key) is string text && !string.IsNullOrWhiteSpace(text)
            ? text
            : fallback;

    internal static string FormatText(string key, string fallback, params object[] args)
    {
        try
        {
            return string.Format(CultureInfo.CurrentCulture, GetText(key, fallback), args);
        }
        catch (FormatException ex)
        {
            Logger.Warn(ex, "Invalid format in text resource {Key}", key);
            return string.Format(CultureInfo.CurrentCulture, fallback, args);
        }
    }

    // Select the same resource for a saved preference and its regional Windows locale.
    // A language subtag can have more than two letters (e.g. fil is not Finnish).
    internal static string DictionaryLanguage(string? name)
    {
        var tag = (name ?? string.Empty).Trim().Replace('_', '-').ToLowerInvariant();
        var language = tag.Split('-')[0];
        return language switch
        {
            "zh" when tag is "zh-tw" or "zh-hk" or "zh-mo" or "zh-cht" or "zh-hant" ||
                tag.StartsWith("zh-hant-", StringComparison.Ordinal) => "zh-TW",
            "zh" => "zh-CN",
            "en" => "en-US",
            "pt" => "pt-BR",
            _ => language
        };
    }

    private static ResourceDictionary? _translation;

    public static void ApplyLocalization()
    {
        var settings = SettingsManager.Current;
        var culture = DictionaryLanguage(settings.AppLanguage == "system"
            ? CultureInfo.CurrentUICulture.Name
            : settings.AppLanguage);
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        ResourceDictionary? next = null;
        if (culture is not ("" or "en-US"))
        {
            try
            {
                // The entry assembly can be a test host or the portable verification probe.
                var assembly = typeof(LocalizationManager).Assembly.GetName().Name;
                var path = $"/{assembly};component/Resources/Localization/Dictionary-{culture}.xaml";
                next = new ResourceDictionary { Source = new Uri(path, UriKind.Relative) };
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Could not load language {Culture}, using English", culture);
            }
        }

        // App.xaml keeps the English dictionary. Replace only our own overlay so a
        // missing key always falls through to English, even after several switches.
        if (_translation != null) dictionaries.Remove(_translation);
        _translation = next;
        if (next != null) dictionaries.Add(next);
        else culture = "en-US";

        LanguageCode = culture.Split('-')[0];
        settings.FlowDirection = GetFlowDirection(LanguageCode);
        ApplyFontFamily(culture);
        Logger.Info("Applied language {Culture} with direction {Direction}", culture, settings.FlowDirection);

        // Character count does not predict rendered width. Measure both full labels
        // in the same word order as LockWindow, including after a return to English.
        var on = GetText("LockWindow_LockOn", "on");
        var off = GetText("LockWindow_LockOff", "off");
        double longest = StringWidth.GetStringWidth(GetText("LockWindow_InsertPressed", "Insert Pressed"));
        foreach (var key in new[] { "CapsLock", "NumLock", "ScrollLock" })
        {
            var label = GetText("LockWindow_" + key, key);
            longest = Math.Max(longest, StringWidth.GetStringWidth($"{label} {on}"));
            longest = Math.Max(longest, StringWidth.GetStringWidth($"{label} {off}"));
        }
        maxLength = longest + 8;
    }

    internal static FlowDirection GetFlowDirection(string languageCode) =>
        _rtlLanguages.Contains(DictionaryLanguage(languageCode))
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

    private static void ApplyFontFamily(string culture)
    {
        string fontFamily;
        if (_languageFontFamilies.TryGetValue(culture, out string? value))
        {
            fontFamily = value;
        }
        else if (_languageFontFamilies.TryGetValue(LanguageCode, out string? value1))
        {
            fontFamily = value1;
        }
        else
        {
            fontFamily = _languageFontFamilies["default"];
        }
        SettingsManager.Current.FontFamily = fontFamily;

        Logger.Debug("Applied font family: " + fontFamily);
    }
}