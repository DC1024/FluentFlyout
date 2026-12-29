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

    private static LyricsService? Service => (Application.Current?.MainWindow as MainWindow)?.lyricsService;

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

    private void LoadMatchTrack(object sender, RoutedEventArgs e)
    {
        ClearSearch();
        _target = Service?.CurrentTrack;
        MatchForm.IsEnabled = _target is not null;
        MatchTitle.Text = _target?.Title ?? string.Empty;
        MatchArtist.Text = _target?.Artist ?? string.Empty;
        MatchAlbum.Text = _target?.Album ?? string.Empty;
        MatchTarget.Text = _target is null ? string.Empty : $"{_target.Title} — {_target.Artist}";
        if (_target is null) SetMatchStatus("MatchNoTrack");
        else MatchStatus.Text = string.Empty;
    }

    private void OnMatchUnloaded(object sender, RoutedEventArgs e)
    {
        _request?.Cancel();
        _request = null;
        ClearSearch();
        MatchStatus.Text = string.Empty;
        MatchEditor.IsEnabled = true;
    }

    private async void SearchMatch(object sender, RoutedEventArgs e)
    {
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
            _search = _options.CreateSearch();
            var report = await _search.RunAsync(track, query, token);
            token.ThrowIfCancellationRequested();
            if (!service.IsCurrentTrack(track)) return "MatchTrackChanged";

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
            if (items.Count == 0) return "MatchNoResults";

            MatchCandidates.ItemsSource = items;
            MatchCandidates.SelectedIndex = 0;
            MatchResults.Visibility = Visibility.Visible;
            return "MatchSelect";
        });
    }

    private async void ApplyMatch(object sender, RoutedEventArgs e)
    {
        if (_search is not { } search || MatchCandidates.SelectedItem is not MatchItem item) return;
        var remember = MatchRemember.IsChecked == true;
        await RunMatchOperation(async (service, track, token) =>
        {
            if (_options != LyricSearchOptions.FromSettings(SettingsManager.Current)) return "MatchSearchAgain";
            var lyrics = await search.ResolveCandidateAsync(track, item.Provider, item.Id, token);
            token.ThrowIfCancellationRequested();
            if (!service.IsCurrentTrack(track)) return "MatchTrackChanged";
            if (lyrics is null || !service.TryApplyMatch(track, lyrics)) return "MatchUnavailable";
            if (!remember) return "MatchApplied";
            return await service.RememberMatchAsync(track, lyrics) ? "MatchSaved" : "MatchSaveFailed";
        });
    }

    private async void RestoreAutoMatch(object sender, RoutedEventArgs e)
    {
        await RunMatchOperation(async (service, track, token) =>
            await service.RestoreAutomaticMatchAsync(track, token) ? "MatchRestored" : "MatchFailed");
    }

    private async Task RunMatchOperation(Func<LyricsService, TrackInfo, CancellationToken, Task<string>> operation)
    {
        if (_request is not null) return;
        if (_target is not { } track || Service is not { } service || !service.IsCurrentTrack(track))
        {
            ClearSearch();
            SetMatchStatus("MatchTrackChanged");
            return;
        }

        using var request = new CancellationTokenSource();
        _request = request;
        MatchEditor.IsEnabled = false;
        SetMatchStatus("MatchWorking");
        try
        {
            var message = await operation(service, track, request.Token);
            if (request.IsCancellationRequested) return;
            if (message is "MatchTrackChanged" or "MatchNoResults" or "MatchSearchAgain" or "MatchRestored")
                ClearSearch();
            SetMatchStatus(message);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            NLog.LogManager.GetCurrentClassLogger().Warn(ex, "Manual lyric selection failed");
            if (!request.IsCancellationRequested)
            {
                ClearSearch();
                SetMatchStatus("MatchFailed");
            }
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