// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FluentFlyout.Classes.Settings;
using FluentFlyoutWPF;
using FluentFlyoutWPF.Classes.Services;
using FluentFlyoutWPF.Pages;
using Windows.Media;
using MediaPlayer = Windows.Media.Playback.MediaPlayer;

namespace FluentFlyout.Lyrics.Probe.Screenshot;

/// <summary>Exercise the packaged window in the disposable, offline profile prepared by Test-PortableStartup.</summary>
internal static class MediaFlyoutProbe
{
    internal static int RunWindow()
    {
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
            throw new InvalidOperationException("The flyout test requires a disposable GitHub-hosted runner.");
        // Resolve the packaged application's relative icon and dictionary URIs in this host.
        System.Reflection.Assembly.SetEntryAssembly(typeof(App).Assembly);
        var app = new App();
        app.InitializeComponent();
        var verification = app.Dispatcher.InvokeAsync(() => VerifyAsync(app)).Task.Unwrap();
        int result = app.Run();
        if (!verification.IsCompletedSuccessfully)
            throw new InvalidOperationException("Application exited before completing the flyout checks.", verification.Exception);
        return result;
    }

    private static async Task VerifyAsync(App app)
    {
        try
        {
            await UntilAsync(() => app.MainWindow is MainWindow { taskbarWindow: not null, mediaManager.IsStarted: true },
                "initialize the media window");
            var window = (MainWindow)app.MainWindow;
            VerifyLinks(window);
            var settings = SettingsManager.Current;
            settings.MediaFlyoutAlwaysDisplay = true;
            settings.PlayerInfoEnabled = true;
            settings.MediaFlyoutEnabled = true;
            settings.FlyoutAnimationSpeed = 1;
            foreach (bool compact in new[] { false, true })
            {
                settings.CompactLayout = compact;
                string title = compact ? "Compact fixture" : "Normal fixture";
                using (var player = new MediaPlayer())
                {
                    PlayerSessionProbe.Publish(player, "Flyout probe", title, 8, MediaPlaybackStatus.Paused);
                    await UntilAsync(() => window.GetActiveMediaSession() != null, "receive the media session");
                    window.ShowMediaFlyout();
                    await UntilAsync(() => window.IsVisible && window.SongTitle.Text == title, "show " + title);
                    await CheckDismissalAsync(window, title);

                    // Put a non-null image in every slot, including currently hidden styles.
                    var cover = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
                    window.BackgroundImageStyle1.Source = window.BackgroundImageStyle2.Source = window.BackgroundImageStyle3.Source = cover;
                    window.MediaIdIcon.Source = window.SongImage.ImageSource = cover;
                    window.MediaId.Text = "Previous player";
                    player.SystemMediaTransportControls.IsEnabled = false;
                }

                await UntilAsync(() => window.GetActiveMediaSession() == null && window.SongTitle.Text != title, "clear the last session");
                var button = compact ? window.ControlClose : window.MediaFlyoutCloseButton;
                if (!window.IsVisible || !button.IsVisible)
                    throw new InvalidOperationException($"Missing close button for {title}.");
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await UntilAsync(() => !window.IsVisible, "close " + title + " without a session");
                if (window.SongTitle.Text != window.FindResource("MediaFlyoutNoMedia") as string ||
                    window.SongImagePlaceholder.Visibility != Visibility.Visible || window.ControlPlayPause.IsEnabled ||
                    window.BackgroundImageStyle1.Source != null || window.BackgroundImageStyle2.Source != null ||
                    window.BackgroundImageStyle3.Source != null || window.MediaId.Text.Length != 0 ||
                    window.MediaIdIcon.Source != null || window.SongImage.ImageSource != null || window.Seekbar.IsEnabled)
                    throw new InvalidOperationException("Stale artwork, player or seek target after session loss.");
            }
            Console.WriteLine("::notice::Disabled flyout dismissal and reopening during close animation OK");
            Console.WriteLine("::notice::WPF normal and compact close buttons and media cleanup OK");
            app.Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            app.Shutdown(1);
        }
    }

    private static async Task CheckDismissalAsync(MainWindow window, string title)
    {
        var settings = SettingsManager.Current;
        settings.MediaFlyoutEnabled = false;
        window.ShowMediaFlyout(toggleMode: true);
        await UntilAsync(() => !window.IsVisible, "dismiss the disabled flyout");
        window.ShowMediaFlyout(toggleMode: true);
        if (window.IsVisible) throw new InvalidOperationException("Reopened a disabled flyout.");

        settings.MediaFlyoutEnabled = true;
        window.ShowMediaFlyout();
        window.ShowMediaFlyout(toggleMode: true);
        window.ShowMediaFlyout();
        await Task.Delay(MainWindow.getDuration() + 100);
        if (!window.IsVisible || window.SongTitle.Text != title)
            throw new InvalidOperationException("A previous close animation hid the reopened flyout.");
    }

    private static void VerifyLinks(MainWindow window)
    {
        static bool Matches(ICommandSource source, string destination) =>
            ReferenceEquals(source.Command, ProjectLinks.Open) &&
            Equals(source.CommandParameter, destination) && ProjectLinks.Open.CanExecute(destination);

        var home = new HomePage();
        var about = new AboutPage();
        if (!Matches(window.NotifyIconReportBug, ProjectLinks.ReportBug) ||
            !Matches(window.NotifyIconRepository, ProjectLinks.Repository) ||
            !Matches(home.ReportBugButton, ProjectLinks.ReportBug) ||
            home.RepositoryLink.NavigateUri != ProjectLinks.Repository ||
            about.RepositoryLink.NavigateUri != ProjectLinks.Repository)
            throw new InvalidOperationException("Unexpected project link in the tray menu or settings.");
        Console.WriteLine("::notice::Home, about and tray repository and issue links OK");
    }

    private static async Task UntilAsync(Func<bool> condition, string action)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed >= TimeSpan.FromSeconds(15)) throw new TimeoutException("Could not " + action + ".");
            await Task.Delay(100);
        }
    }
}
