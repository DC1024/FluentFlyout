// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Classes.Settings;
using FluentFlyout.Lyrics.Adapter;
using FluentFlyout.Lyrics.Models;
using FluentFlyout.Lyrics.Services;
using System.Windows;
using System.Windows.Controls;

namespace FluentFlyoutWPF.Pages;

public partial class LyricsPage
{
    private sealed record MatchItem(string Provider, string Id, string Label);

    private TrackInfo? _target;
    private LyricSearchOptions _options;
    private LyricDiagnosticRunner? _search;
    private CancellationTokenSource? _request;

    private ILyricMatchSession? _matchSession;

    private void ClearSearch()
    {
        _search?.Dispose();
        _search = null;
        MatchCandidates.ItemsSource = null;
        MatchRemember.IsChecked = false;
        MatchResults.Visibility = Visibility.Collapsed;
    }

    private void OnMatchQueryChanged(object sender, TextChangedEventArgs e)
    {
        if (_search is null) return;
        ClearSearch();
        MatchStatus.Text = string.Empty;
    }

    private void SetMatchStatus(string key) => MatchStatus.SetResourceReference(TextBlock.TextProperty, key);

    private void LoadMatchTrack(object sender, RoutedEventArgs e) =>
        BindMatchSession((Application.Current?.MainWindow as MainWindow)?.lyricsService);

    internal void BindMatchSession(ILyricMatchSession? session)
    {
        ResetMatch();
        if (session?.CurrentTrack is not { } track)
        {
            SetMatchStatus("MatchNoTrack");
            return;
        }

        _target = track;
        _matchSession = session;
        session.TrackChanged += OnMatchTrackChanged;
        MatchForm.IsEnabled = true;
        MatchTitle.Text = track.Title;
        MatchArtist.Text = track.Artist;
        MatchAlbum.Text = track.Album;
        MatchTarget.Text = $"{track.Title} — {track.Artist}";
    }

    private void OnMatchTrackChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnMatchTrackChanged);
            return;
        }

        if (_matchSession is not { } session || _target is not { } track) return;
        // The editable title/artist can differ from the playback metadata.
        if (session.CurrentTrack is { } current &&
            (_search?.MatchesOriginalTrack(current) ?? session.IsCurrentTrack(track))) return;
        ExpireMatch();
    }

    private void ExpireMatch()
    {
        ResetMatch();
        SetMatchStatus("MatchTrackChanged");
    }

    private void OnMatchUnloaded(object sender, RoutedEventArgs e) => ResetMatch();

    private void ResetMatch()
    {
        if (_matchSession is not null) _matchSession.TrackChanged -= OnMatchTrackChanged;
        _matchSession = null;
        _target = null;
        var request = _request;
        _request = null;
        request?.Cancel();
        ClearSearch();
        MatchTarget.Text = MatchTitle.Text = MatchArtist.Text = MatchAlbum.Text = string.Empty;
        MatchStatus.Text = string.Empty;
        MatchForm.IsEnabled = false;
        MatchEditor.IsEnabled = true;
    }

    private async void SearchMatch(object sender, RoutedEventArgs e) =>
        await SearchMatchAsync(static options => options.CreateSearch());

    internal async Task SearchMatchAsync(Func<LyricSearchOptions, LyricDiagnosticRunner> createSearch)
    {
        if (_request is not null) return;
        ClearSearch();
        if (string.IsNullOrWhiteSpace(MatchTitle.Text))
        {
            SetMatchStatus("MatchMissingTitle");
            return;
        }

        var query = new LyricDiagnosticCustomQuery(MatchTitle.Text, MatchArtist.Text, MatchAlbum.Text);
        await RunMatchOperation(async (service, track, token) =>
        {
            _options = LyricSearchOptions.FromSettings(SettingsManager.Current);
            _search = createSearch(_options);
            var report = await _search.RunAsync(track, query, token);
            token.ThrowIfCancellationRequested();
            if (!service.IsCurrentTrack(track)) return "MatchTrackChanged";
            if (_options != LyricSearchOptions.FromSettings(SettingsManager.Current)) return "MatchSearchAgain";

            var items = report.Providers.SelectMany(provider => provider.Candidates
                .Select(candidate => (provider.ProviderId, Candidate: candidate)))
                .OrderByDescending(item => item.Candidate.Score)
                .DistinctBy(item => (item.ProviderId, item.Candidate.CandidateId))
                .Select(item =>
                {
                    var candidate = item.Candidate;
                    var artists = string.Join(", ", candidate.Artists);
                    var label = $"{candidate.Title} — {artists} · {candidate.Album} · {item.ProviderId} · {candidate.Score}";
                    return new MatchItem(item.ProviderId, candidate.CandidateId, label);
                }).ToList();
            if (items.Count == 0)
            {
                if (report.Providers.Count == 0) return "MatchNoSources";
                return report.Providers.Any(provider => provider.State is LyricSourceTerminalState.Failed
                    or LyricSourceTerminalState.TimedOut or LyricSourceTerminalState.Disabled)
                    ? "MatchSourceFailed" : "MatchNoResults";
            }

            MatchCandidates.ItemsSource = items;
            MatchCandidates.SelectedIndex = 0;
            MatchResults.Visibility = Visibility.Visible;
            return "MatchSelect";
        });
    }

    private async void ApplyMatch(object sender, RoutedEventArgs e) => await ApplyMatchAsync();

    internal async Task ApplyMatchAsync()
    {
        if (_search is not { } search || MatchCandidates.SelectedItem is not MatchItem item) return;
        var remember = MatchRemember.IsChecked == true;
        await RunMatchOperation(async (service, track, token) =>
        {
            if (_options != LyricSearchOptions.FromSettings(SettingsManager.Current)) return "MatchSearchAgain";
            if (service.CurrentTrack is not { } current || !search.MatchesOriginalTrack(current)) return "MatchTrackChanged";
            var lyrics = await search.ResolveCandidateAsync(current, item.Provider, item.Id, token);
            token.ThrowIfCancellationRequested();
            if (!service.IsCurrentTrack(track)) return "MatchTrackChanged";
            if (_options != LyricSearchOptions.FromSettings(SettingsManager.Current)) return "MatchSearchAgain";
            if (lyrics is null || !service.TryApplyMatch(track, lyrics)) return "MatchUnavailable";
            if (!remember) return "MatchApplied";
            return await service.RememberMatchAsync(track, lyrics, token) ? "MatchSaved" : "MatchSaveFailed";
        }, remember ? "MatchSaving" : "MatchApplying");
    }

    private async void RestoreAutoMatch(object sender, RoutedEventArgs e)
    {
        await RunMatchOperation(async (service, track, token) =>
            await service.RestoreAutomaticMatchAsync(track, token) ? "MatchRestored" : "MatchFailed");
    }

    private async Task RunMatchOperation(Func<ILyricMatchSession, TrackInfo, CancellationToken, Task<string>> operation,
        string busyStatus = "MatchWorking")
    {
        if (_request is not null) return;
        if (_target is not { } track || _matchSession is not { } service || !service.IsCurrentTrack(track))
        {
            ExpireMatch();
            return;
        }

        using var request = new CancellationTokenSource();
        _request = request;
        MatchEditor.IsEnabled = false;
        SetMatchStatus(busyStatus);
        try
        {
            var message = await operation(service, track, request.Token);
            if (request.IsCancellationRequested) return;
            if (message == "MatchTrackChanged" || !service.IsCurrentTrack(track))
            {
                ExpireMatch();
                return;
            }
            if (message is "MatchNoResults" or "MatchNoSources" or "MatchSourceFailed" or "MatchSearchAgain" or "MatchRestored")
                ClearSearch();
            SetMatchStatus(message);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            NLog.LogManager.GetCurrentClassLogger().Warn(ex, "Manual lyric selection failed");
            if (request.IsCancellationRequested) return;
            ClearSearch();
            SetMatchStatus("MatchFailed");
        }
        finally
        {
            if (_request == request)
            {
                _request = null;
                MatchEditor.IsEnabled = true;
            }
        }
    }
}