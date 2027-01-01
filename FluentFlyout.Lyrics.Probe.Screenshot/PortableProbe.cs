// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using FluentFlyout.Classes;
using FluentFlyout.Classes.Settings;
using FluentFlyout.Classes.Utils;
using FluentFlyoutWPF;
using Microsoft.Data.Sqlite;

namespace FluentFlyout.Lyrics.Probe.Screenshot;

/// <summary>Runs alongside the extracted portable files, with the application's own deps manifest.</summary>
internal static class PortableProbe
{
    internal static int Run(string rid)
    {
        var (architecture, machine) = rid switch
        {
            "win-arm64" => (Architecture.Arm64, Machine.Arm64),
            "win-x64" => (Architecture.X64, Machine.Amd64),
            _ => throw new ArgumentException("Expected a Windows x64 or ARM64 RID.", nameof(rid))
        };
        if (RuntimeInformation.ProcessArchitecture != architecture || RuntimeInformation.OSArchitecture != architecture)
            throw new InvalidOperationException($"Expected native {rid}, got {RuntimeInformation.RuntimeIdentifier}.");

        CheckMachine("FluentFlyoutLyrics.exe", machine);
        CheckMachine("e_sqlite3.dll", machine);
        const string mica = "MicaWPFRuntimeComponent.dll";
        if (architecture == Architecture.X64 || File.Exists(Path.Combine(AppContext.BaseDirectory, mica)))
            CheckMachine(mica, machine);

        using var database = new SqliteConnection("Data Source=:memory:");
        database.Open();
        using var command = database.CreateCommand();
        command.CommandText = "SELECT sqlite_version()";
        string sqlite = (string)command.ExecuteScalar()!;

        // Load App.xaml without running App.OnStartup, telemetry, global hooks or logon registration.
        var app = new App();
        app.InitializeComponent();
        // Assign content before creating the HWND. Adding the first logical child
        // initializes the window style, which can set the creation-only transparency flag.
        var title = new TextBlock();
        title.SetResourceReference(TextBlock.TextProperty, "LyricsTitle");
        app.MainWindow = new Window { ShowInTaskbar = false, WindowStyle = WindowStyle.None, Content = title };
        new WindowInteropHelper(app.MainWindow).EnsureHandle();
        try
        {
            VerifyLanguageSwitches(app, title);
            foreach (var theme in new[] { 1, 2, 0 })
            {
                SettingsManager.Current.AppTheme = theme;
                ThemeManager.ApplySavedTheme();
                var brushes = BitmapHelper.GetDominantColors(2);
                if (brushes.Count != 2 || brushes.Any(brush => !brush.IsFrozen || brush.Color.A == 0))
                    throw new InvalidOperationException($"Theme {theme} returned unusable accent brushes.");
                Console.WriteLine($"Theme {theme} accents {brushes[0].Color}, {brushes[1].Color}");
            }
        }
        finally
        {
            app.MainWindow.Close();
            app.Shutdown();
        }
        Console.WriteLine($"::notice::Portable native {rid} SQLite {sqlite} WPF light/dark/system accents OK, RTL and English fallback OK");
        return 0;
    }

    private static void VerifyLanguageSwitches(Application app, TextBlock title)
    {
        // Exercise the dictionaries shipped in the extracted package and the
        // same live binding as the flyout, without starting its system hooks.
        var settings = SettingsManager.Current;
        var window = app.MainWindow;
        window.DataContext = settings;
        window.SetBinding(FrameworkElement.FlowDirectionProperty, nameof(settings.FlowDirection));
        if (app.TryFindResource("LyricsTitle") is not string english || string.IsNullOrWhiteSpace(english) || title.Text != english)
            throw new InvalidOperationException("The default English dictionary did not load.");
        int initialCount = app.Resources.MergedDictionaries.Count;
        foreach (var tag in new[] { "fa", "ar", "he", "zh-CN", "en-US" })
        {
            settings.AppLanguage = tag;
            LocalizationManager.ApplyLocalization();
            var direction = tag is "fa" or "ar" or "he" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            if (window.FlowDirection != direction || string.IsNullOrWhiteSpace(title.Text) ||
                title.Text != app.TryFindResource("LyricsTitle") as string ||
                (tag == "fa" && title.Text == english) ||
                (tag == "en-US" && (title.Text != english || app.Resources.MergedDictionaries.Count != initialCount)))
                throw new InvalidOperationException($"Portable language switch failed for {tag}.");
        }
    }

    private static void CheckMachine(string name, Machine expected)
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, name));
        using var pe = new PEReader(file);
        var actual = pe.PEHeaders.CoffHeader.Machine;
        if (actual != expected)
            throw new BadImageFormatException($"{name} targets {actual}, expected {expected}.");
    }
}