// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Classes.Settings;
using FluentFlyout.Lyrics.Abstractions;
using FluentFlyout.Lyrics.Models;
using FluentFlyout.Lyrics.Services;
using FluentFlyoutWPF.ViewModels;

namespace FluentFlyout.Lyrics.Adapter;

// Snapshot the settings once per lookup. Editing a number must not restart playback,
// erase a manual offset or send a new request for each keystroke.
internal sealed class ConfiguredLyricCoordinator(IResolvedLyricCache cache) : ILyricResolutionCoordinator
{
    private LyricResolutionCoordinator? _current;
    private LyricSearchOptions _options;

    public async Task<ResolvedLyrics?> ResolveAsync(TrackInfo track, CancellationToken cancellationToken = default) =>
        (await ResolveWithResultAsync(track, cancellationToken)).Lyrics;

    public Task<LyricResolutionResult> ResolveWithResultAsync(TrackInfo track, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var options = LyricSearchOptions.FromSettings(SettingsManager.Current);
        if (_current is null || options != _options)
        {
            var previous = _current;
            _current = options.CreateCoordinator(cache);
            _options = options;
            previous?.Dispose();
        }

        // Settings belong to the dispatcher. A prepared SQLite cache can still
        // block on a file lock, so run the snapshot's lookup off the UI thread.
        var current = _current;
        return Task.Run(() => current.ResolveWithResultAsync(track, cancellationToken), cancellationToken);
    }

    public void Dispose() => _current?.Dispose();
}

internal readonly record struct LyricSearchOptions(
    int Minimum, int Preferred, bool QqMusic, bool QqMusicV2, bool Kugou, bool Netease, bool LrcLib)
{
    internal static LyricSearchOptions FromSettings(UserSettings settings) =>
        new(settings.LyricsMinimumScore, settings.LyricsPreferredScore, settings.LyricsQqMusicEnabled,
            settings.LyricsQqMusicV2Enabled, settings.LyricsKugouEnabled, settings.LyricsNeteaseEnabled,
            settings.LyricsLrcLibEnabled);

    private List<ILyricSource> CreateSources()
    {
        // Only instantiate enabled sources, including for refreshes of old manual selections.
        List<ILyricSource> sources = [];
        if (QqMusic) sources.Add(new QqMusicLyricSource());
        if (QqMusicV2) sources.Add(new QqMusicV2LyricSource());
        if (Kugou) sources.Add(new KugouLyricSource());
        if (Netease) sources.Add(new NeteaseLyricSource());
        if (LrcLib) sources.Add(new LrcLibLyricSource());

        return sources;
    }

    internal LyricDiagnosticRunner CreateSearch()
    {
        var sources = CreateSources();
        var order = sources.Select(source => source.ProviderId).ToArray();
        return new LyricDiagnosticRunner(
            sources, [new LyricifyPayloadDecoder()], [new LyricifyPayloadParser()],
            trustPolicy: new LyricProviderTrustPolicy(order, order),
            minimumAcceptedMatchScore: Minimum, immediateAcceptanceScore: Preferred);
    }

    internal LyricResolutionCoordinator CreateCoordinator(IResolvedLyricCache cache)
    {
        var sources = CreateSources();
        var order = sources.Select(source => source.ProviderId).ToArray();
        var selection = new LyricSourceSelection(order, CacheContext);
        return new LyricResolutionCoordinator(
            sources, [new LyricifyPayloadDecoder()], [new LyricifyPayloadParser()], SqliteLyricCache.Pipeline,
            trustPolicy: new LyricProviderTrustPolicy(order, order),
            resolvedLyricCache: cache, sourceSelectionResolver: _ => selection,
            minimumAcceptedMatchScore: Minimum, immediateAcceptanceScore: Preferred);
    }

    // Keep the unscoped keys used by the original JSON cache for default settings.
    // Manual choices have a separate, configuration-independent scope.
    internal string? CacheContext =>
        QqMusic && QqMusicV2 && Kugou && Netease && LrcLib &&
        Minimum == LyricMatchingPolicy.MinimumAcceptedMatchScore && Preferred == LyricMatchingPolicy.ImmediateAcceptanceScore
            ? null
            : FormattableString.Invariant($"ff-v1:{QqMusic},{QqMusicV2},{Kugou},{Netease},{LrcLib}|min={Minimum},pref={Preferred}");
}