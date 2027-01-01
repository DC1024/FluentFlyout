// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net.Http;
using FluentFlyout.Lyrics.Frames;
using FluentFlyout.Lyrics.Models;
using FluentFlyout.Lyrics.Services;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

/// <summary>Drive the frame pump, search, parser and SQLite together. Only the player samples
/// and provider responses are synthetic. Never use a user's application data or a live service.</summary>
public sealed class PlayerHandoffTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private readonly StubLyricSource _source = new(KnownLyricProviders.LrcLib);
    private static readonly TrackInfo First = new("one", "Fixture", "Artist A", "Test", "Player A", TimeSpan.FromMinutes(3));
    private static readonly TrackInfo Second = First with { Id = "two", SourceApp = "Player B", Artist = "Artist B" };

    public PlayerHandoffTests()
    {
        _source.SearchHandler = (plan, _) =>
        {
            var song = plan.OriginalTrack;
            return Task.FromResult<IReadOnlyList<SourceTrackCandidate>>([
                new(_source.ProviderId, song.Artists[0], song.Title, song.Artists, song.Album,
                    song.Duration, plan.Variants[0].Id, new Dictionary<string, string>())]);
        };
        _source.FetchHandler = (candidate, _) => Task.FromResult<RawLyricPayload?>(
            new(_source.ProviderId, candidate.CandidateId, LyricPayloadFormat.Lrc,
                $"[00:00.00]{candidate.CandidateId} start\n[00:10.00]{candidate.CandidateId} end",
                null, false, false, new Dictionary<string, string>()));
    }

    private LyricResolutionCoordinator Open(SqliteLyricCache cache) =>
        new([_source], [new LyricifyPayloadDecoder()], [new LyricifyPayloadParser()], SqliteLyricCache.Pipeline,
            mappingResolver: new PassThroughMappingResolver(), resolvedLyricCache: cache,
            trustPolicy: new LyricProviderTrustPolicy([_source.ProviderId], [_source.ProviderId]));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangingPlayersCancelsOldWorkBeforeItCanReachDisplayOrDisk(bool duringFetch)
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var search = _source.SearchHandler;
        var fetch = _source.FetchHandler;
        // A real provider may finish a request even after the player has disappeared.
        async Task HoldFirstAsync(CancellationToken token)
        {
            if (started.TrySetResult(token)) await release.Task;
        }
        _source.SearchHandler = async (plan, token) =>
        {
            if (!duringFetch) await HoldFirstAsync(token);
            return await search(plan, token);
        };
        _source.FetchHandler = async (candidate, token) =>
        {
            if (duringFetch) await HoldFirstAsync(token);
            return await fetch(candidate, token);
        };

        using var cache = new SqliteLyricCache(_directory.FullName);
        using var sync = new LyricSyncService(Open(cache), metadataStabilizationDelay: TimeSpan.Zero);
        var snapshot = new PlaybackSnapshot(true, TimeSpan.FromSeconds(2), First);
        var clock = new ManualTimeProvider();
        using var pump = new LyricFramePumpCore(() => snapshot, sync, timeProvider: clock);
        pump.Start();
        LyricDisplayFrame? frame;
        try
        {
            await pump.TickAsync();
            var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            snapshot = snapshot with { Track = Second };
            clock.AdvanceMilliseconds(40);
            frame = await pump.TickAsync();
            Assert.True(token.IsCancellationRequested);
        }
        finally
        {
            release.TrySetResult();
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (frame == null || frame.CurrentLine == LyricSyncService.SearchingText)
        {
            await Task.Delay(10, timeout.Token);
            clock.AdvanceMilliseconds(40);
            frame = await pump.TickAsync(timeout.Token);
        }
        Assert.Equal("Artist B start", frame.CurrentLine);
        Assert.Equal("Player B", sync.CurrentOffsetTarget?.Track.SourceApp);
        snapshot = snapshot with { IsPlaying = false, Position = TimeSpan.FromSeconds(15) };
        clock.AdvanceMilliseconds(40);
        Assert.Equal("Artist B end", (await pump.TickAsync())?.CurrentLine);
        pump.Stop();
        using var reopened = new SqliteLyricCache(_directory.FullName);
        Assert.False(reopened.TryGet(First, out _));
        Assert.True(reopened.TryGet(Second, out var hit));
        Assert.Equal("Artist B", hit!.CandidateId);
    }

    [Fact]
    public async Task SelectionBelongsToItsOriginalPlayerUntilExplicitlyRememberedForTheSong()
    {
        using var runner = new LyricDiagnosticRunner([_source], [new LyricifyPayloadDecoder()],
            [new LyricifyPayloadParser()], mappingResolver: new PassThroughMappingResolver(),
            trustPolicy: new LyricProviderTrustPolicy([_source.ProviderId], [_source.ProviderId]));
        await runner.RunAsync(First);
        var sameSongElsewhere = First with { Id = "other", SourceApp = Second.SourceApp };
        var id = _source.ProviderId.Value;
        Assert.Null(await runner.ResolveCandidateAsync(sameSongElsewhere, id, First.Artist));
        var choice = Assert.IsType<ResolvedLyrics>(await runner.ResolveCandidateAsync(First, id, First.Artist));
        using (var cache = new SqliteLyricCache(_directory.FullName))
        {
            Assert.True(cache.StoreManualSelection(First, choice, CancellationToken.None));
        }
        using var reopened = new SqliteLyricCache(_directory.FullName);
        using var coordinator = Open(reopened);
        var restored = await coordinator.ResolveWithResultAsync(sameSongElsewhere);
        Assert.Equal(LyricMatchPath.RememberedSelection, restored.Path);
        Assert.Equal(First.Artist, restored.Lyrics?.CandidateId);
        var other = await coordinator.ResolveWithResultAsync(Second);
        Assert.Equal(LyricMatchPath.KeywordSearch, other.Path);
        Assert.Equal(Second.Artist, other.Lyrics?.CandidateId);
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("timeout")]
    [InlineData("empty")]
    public async Task ProviderRecoveryKeepsCachedPlayerAndDoesNotCacheTheOtherPlayersFailure(string fault)
    {
        using var cache = new SqliteLyricCache(_directory.FullName);
        using var coordinator = Open(cache);
        Assert.Equal(First.Artist, (await coordinator.ResolveAsync(First))?.CandidateId);
        var search = _source.SearchHandler;
        _source.SearchHandler = (_, _) => fault switch
        {
            "offline" => throw new HttpRequestException(),
            "timeout" => throw new TaskCanceledException(),
            _ => Task.FromResult<IReadOnlyList<SourceTrackCandidate>>([])
        };
        var failure = await coordinator.ResolveWithResultAsync(Second);
        Assert.Null(failure.Lyrics);
        Assert.Equal(fault == "empty" ? LyricResolutionStatus.NotFound : LyricResolutionStatus.TransientFailure,
            failure.Status);
        Assert.False(cache.TryGet(Second, out _));
        Assert.Equal(First.Artist, (await coordinator.ResolveAsync(First))?.CandidateId);
        _source.SearchHandler = search;
        Assert.Equal(Second.Artist, (await coordinator.ResolveAsync(Second))?.CandidateId);
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
