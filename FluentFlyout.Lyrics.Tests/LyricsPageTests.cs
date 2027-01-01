// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FluentFlyout.Lyrics.Adapter;
using FluentFlyout.Lyrics.Models;
using FluentFlyout.Lyrics.Services;
using FluentFlyoutWPF.Classes.Converters;
using FluentFlyoutWPF.Pages;
using FluentFlyoutWPF.ViewModels;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class LyricsPageTests
{
    [Fact]
    public void RightToLeftLyricsSettingsKeepHexColorsAndSignedOffsetsReadable()
    {
        WpfStaHost.Invoke(() =>
        {
            var page = CreatePage();
            var settings = new UserSettings { FlowDirection = FlowDirection.RightToLeft };
            page.DataContext = settings;
            page.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal(FlowDirection.RightToLeft, page.FlowDirection);
            Assert.Equal(FlowDirection.LeftToRight, page.LyricsColorInput.FlowDirection);
            Assert.Equal(FlowDirection.LeftToRight, page.LyricsOffsetInput.FlowDirection);
            settings.FlowDirection = FlowDirection.LeftToRight;
            page.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal(FlowDirection.LeftToRight, page.FlowDirection);
            return true;
        });
    }

    [Fact]
    public void SearchSettings_LoadWithManualSelectionDisabledUntilATrackIsLoaded()
    {
        WpfStaHost.Invoke(() =>
        {
            var page = CreatePage();
            Assert.NotNull(page.FindName("LyricsSearchCard"));
            Assert.NotNull(page.FindName("LyricsMatchCard"));
            Assert.False(page.MatchForm.IsEnabled);
            Assert.Equal(Visibility.Collapsed, page.MatchResults.Visibility);
            Assert.False(page.MatchRemember.IsChecked);
            return true;
        });
    }

    [Fact]
    public void ReloadingAndUnloadingTheFormDetachThePlaybackObserver()
    {
        WpfStaHost.Invoke(() =>
        {
            var page = CreatePage();
            var first = new MatchSession();
            var next = new MatchSession();
            first.Provider.SetLastTrack(Original);
            next.Provider.SetLastTrack(Original with { Title = "New track" });
            page.BindMatchSession(first);
            page.BindMatchSession(first);
            Assert.Equal(1, first.ObserverCount);
            page.BindMatchSession(next);
            Assert.Equal(0, first.ObserverCount);
            Assert.Equal(1, next.ObserverCount);
            Assert.Equal("New track", page.MatchTitle.Text);

            page.LyricsMatchCard.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Assert.Equal(0, next.ObserverCount);
            Assert.False(page.MatchForm.IsEnabled);
            Assert.Empty(page.MatchTitle.Text);
            next.Provider.SetLastTrack(null);
            Assert.Empty(page.MatchStatus.Text);
            return true;
        });
    }

    [Fact]
    public async Task NeteaseNoticeFollowsTheSourceSwitch()
    {
        var (page, settings) = WpfStaHost.Invoke(() =>
        {
            var editor = CreatePage();
            var model = new UserSettings { LyricsNeteaseEnabled = false };
            editor.DataContext = model;
            return (editor, model);
        });
        // A style trigger can attach on the next DataBind pass. Let it observe
        // the same INPC source as the real checkbox before changing the value.
        foreach (var enabled in new[] { false, true, false })
        {
            await page.Dispatcher.InvokeAsync(() => settings.LyricsNeteaseEnabled = enabled);
            await page.Dispatcher.InvokeAsync(() =>
                Assert.Equal(enabled ? Visibility.Visible : Visibility.Collapsed, page.NeteaseTimingNotice.Visibility),
                DispatcherPriority.Background);
        }
    }

    [Theory]
    [InlineData("song")]
    [InlineData("player")]
    [InlineData("closed")]
    public void ChangingPlaybackExpiresCandidatesButLateMetadataDoesNot(string change)
    {
        WpfStaHost.Invoke(() =>
        {
            var page = CreatePage();
            var session = new MatchSession();
            session.Provider.SetLastTrack(Original);
            page.BindMatchSession(session);
            page.MatchTitle.Text = "User's custom query";
            page.MatchCandidates.ItemsSource = new[] { "old candidate" };
            page.MatchRemember.IsChecked = true;
            page.MatchResults.Visibility = Visibility.Visible;

            session.Provider.SetLastTrack(Original with { SongId = "late", Duration = TimeSpan.FromSeconds(180) });
            Assert.True(page.MatchForm.IsEnabled);
            Assert.True(page.MatchRemember.IsChecked);
            Assert.Equal("User's custom query", page.MatchTitle.Text);

            session.Provider.SetLastTrack(change switch
            {
                "song" => Original with { Title = "New track" },
                "player" => Original with { SourceApp = "Other player" },
                _ => null
            });
            Assert.Equal("changed", page.MatchStatus.Text);
            Assert.False(page.MatchForm.IsEnabled);
            Assert.False(page.MatchRemember.IsChecked);
            Assert.Equal(Visibility.Collapsed, page.MatchResults.Visibility);
            Assert.Null(page.MatchCandidates.ItemsSource);
            Assert.Empty(page.MatchTarget.Text);
            return true;
        });
    }

    [Theory]
    [InlineData("MatchWorking", false)]
    [InlineData("MatchApplying", false)]
    [InlineData("MatchSaving", false)]
    [InlineData("MatchWorking", true)]
    [InlineData("MatchApplying", true)]
    [InlineData("MatchSaving", true)]
    public async Task LateCompletionCannotReplaceTheNewTracksStatus(string busyStatus, bool changePlayer)
    {
        var next = changePlayer ? Original with { SourceApp = "Player B" } : Original with { Title = "New track" };
        var session = new MatchSession { PauseAt = busyStatus };
        var page = WpfStaHost.Invoke(() =>
        {
            var editor = CreatePage();
            session.Provider.SetLastTrack(Original);
            editor.BindMatchSession(session);
            return editor;
        });
        var operation = WpfStaHost.Invoke(() => page.SearchMatchAsync(session.CreateRunner));
        if (busyStatus != "MatchWorking")
        {
            await operation.WaitAsync(TimeSpan.FromSeconds(5));
            operation = WpfStaHost.Invoke(() =>
            {
                Assert.Equal(Visibility.Visible, page.MatchResults.Visibility);
                page.MatchRemember.IsChecked = busyStatus == "MatchSaving";
                session.Applying = true;
                return page.ApplyMatchAsync();
            });
        }

        try
        {
            var token = await session.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            WpfStaHost.Invoke(() =>
            {
                Assert.Equal(busyStatus, page.MatchStatus.Text);
                Assert.False(page.MatchEditor.IsEnabled);
                session.Provider.SetLastTrack(next);
                Assert.True(token.IsCancellationRequested);
                Assert.Equal("changed", page.MatchStatus.Text);
                page.BindMatchSession(session);
                return true;
            });
        }
        finally
        {
            session.Finish.TrySetResult();
        }
        await operation.WaitAsync(TimeSpan.FromSeconds(5));
        WpfStaHost.Invoke(() =>
        {
            Assert.Equal(busyStatus == "MatchSaving" ? 1 : 0, session.Applied);
            Assert.Equal(0, session.Saved);
            Assert.True(page.MatchEditor.IsEnabled);
            Assert.Equal(next.Title, page.MatchTitle.Text);
            Assert.Empty(page.MatchStatus.Text);
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditedSearchIsAppliedToTheOriginalSong(bool remember)
    {
        var session = new MatchSession();
        var page = WpfStaHost.Invoke(() =>
        {
            var editor = CreatePage();
            session.Provider.SetLastTrack(Original);
            editor.BindMatchSession(session);
            editor.MatchTitle.Text = "Edited title";
            return editor;
        });
        await WpfStaHost.Invoke(() => page.SearchMatchAsync(session.CreateRunner));
        await WpfStaHost.Invoke(() =>
        {
            session.Provider.SetLastTrack(Original with { Duration = TimeSpan.FromSeconds(181), SongId = "late" });
            page.MatchRemember.IsChecked = remember;
            return page.ApplyMatchAsync();
        });
        WpfStaHost.Invoke(() =>
        {
            Assert.Equal(1, session.Applied);
            Assert.Equal(remember ? 1 : 0, session.Saved);
            Assert.Equal(remember ? "MatchSaved" : "MatchApplied", page.MatchStatus.Text);
            return true;
        });
    }

    [Theory]
    [InlineData("disabled", "MatchNoSources")]
    [InlineData("offline", "MatchSourceFailed")]
    [InlineData("timeout", "MatchSourceFailed")]
    [InlineData("empty", "MatchNoResults")]
    public async Task SearchExplainsWhyThereAreNoCandidatesAndCanRetry(string problem, string message)
    {
        var session = new MatchSession { SearchProblem = problem };
        var page = WpfStaHost.Invoke(() =>
        {
            var editor = CreatePage();
            session.Provider.SetLastTrack(Original);
            editor.BindMatchSession(session);
            return editor;
        });
        await WpfStaHost.Invoke(() => page.SearchMatchAsync(session.CreateRunner));
        await WpfStaHost.Invoke(() =>
        {
            Assert.Equal(message, page.MatchStatus.Text);
            Assert.True(page.MatchEditor.IsEnabled);
            Assert.Null(page.MatchCandidates.ItemsSource);
            Assert.Equal(Visibility.Collapsed, page.MatchResults.Visibility);
            Assert.Equal(0, session.Applied);
            Assert.Equal(0, session.Saved);
            session.SearchProblem = null;
            return page.SearchMatchAsync(session.CreateRunner);
        });
        await WpfStaHost.Invoke(() =>
        {
            Assert.Equal("MatchSelect", page.MatchStatus.Text);
            Assert.Equal(Visibility.Visible, page.MatchResults.Visibility);
            page.MatchRemember.IsChecked = true;
            return page.ApplyMatchAsync();
        });
        WpfStaHost.Invoke(() =>
        {
            Assert.Equal("MatchSaved", page.MatchStatus.Text);
            Assert.Equal(1, session.Applied);
            Assert.Equal(1, session.Saved);
            page.BindMatchSession(null);
            Assert.Equal(0, session.ObserverCount);
            return true;
        });
    }

    private static readonly TrackInfo Original = new("id", "Song", "Artist", "Album", "Player", TimeSpan.FromMinutes(3));

    private sealed class MatchSession : ILyricMatchSession
    {
        public string? PauseAt { get; init; }
        public TaskCompletionSource<CancellationToken> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? SearchProblem { get; set; }
        public bool Applying { get; set; }
        public int Applied { get; private set; }
        public int Saved { get; private set; }
        public FluentFlyoutMusicSessionProvider Provider { get; } = new(() => null);
        public TrackInfo? CurrentTrack => Provider.LastTrack;
        public int ObserverCount { get; private set; }
        public event Action? TrackChanged
        {
            add
            {
                Provider.TrackChanged += value;
                ObserverCount++;
            }
            remove
            {
                Provider.TrackChanged -= value;
                ObserverCount--;
            }
        }
        public bool IsCurrentTrack(TrackInfo track) => CurrentTrack is { } current &&
            LyricSyncService.BuildStableTrackIdentity(current) == LyricSyncService.BuildStableTrackIdentity(track);
        public bool TryApplyMatch(TrackInfo track, ResolvedLyrics lyrics)
        {
            Assert.Equal(Original, track);
            Applied++;
            return true;
        }

        public async Task<bool> RememberMatchAsync(TrackInfo track, ResolvedLyrics lyrics, CancellationToken cancellationToken)
        {
            await PauseAsync("MatchSaving", cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(Original, track);
            Saved++;
            return true;
        }

        public Task<bool> RestoreAutomaticMatchAsync(TrackInfo track, CancellationToken cancellationToken) =>
            throw new InvalidOperationException();

        public LyricDiagnosticRunner CreateRunner(LyricSearchOptions options)
        {
            if (SearchProblem == "disabled")
                return (options with { QqMusic = false, QqMusicV2 = false, Kugou = false, Netease = false, LrcLib = false })
                    .CreateSearch();

            var source = new StubLyricSource(KnownLyricProviders.QQMusic);
            source.SearchHandler = async (plan, token) =>
            {
                if (SearchProblem == "timeout") throw new TaskCanceledException();
                if (SearchProblem == "offline") throw new System.Net.Http.HttpRequestException();
                if (SearchProblem == "empty") return [];
                await PauseAsync("MatchWorking", token);
                var track = plan.OriginalTrack;
                return [new SourceTrackCandidate(source.ProviderId, "candidate", track.Title, track.Artists,
                    track.Album, track.Duration, plan.Variants[0].Id, new Dictionary<string, string>())];
            };
            source.FetchHandler = async (candidate, token) =>
            {
                if (Applying) await PauseAsync("MatchApplying", token);
                return new RawLyricPayload(source.ProviderId, candidate.CandidateId, LyricPayloadFormat.PlainText,
                    "test line", null, false, false, new Dictionary<string, string>());
            };
            var order = new[] { source.ProviderId };
            return new LyricDiagnosticRunner([source], [], [new PlainTextLyricParser()],
                trustPolicy: new LyricProviderTrustPolicy(order, order),
                minimumAcceptedMatchScore: options.Minimum, immediateAcceptanceScore: options.Preferred);
        }

        private Task PauseAsync(string phase, CancellationToken token)
        {
            if (PauseAt != phase) return Task.CompletedTask;
            Started.TrySetResult(token);
            return Finish.Task;
        }
    }

    private static LyricsPage CreatePage()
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
            page.MatchStatus.Resources["MatchTrackChanged"] = "changed";
            foreach (var key in new[] { "MatchWorking", "MatchApplying", "MatchSaving", "MatchSaved", "MatchApplied",
                "MatchUnavailable", "MatchNoResults", "MatchNoSources", "MatchSourceFailed", "MatchFailed", "MatchSelect", "MatchSearchAgain" })
                page.MatchStatus.Resources[key] = key;
            return page;
        }
        finally
        {
            resources.MergedDictionaries.Remove(pageResources);
        }
    }
}
