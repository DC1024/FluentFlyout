// Copyright (c) 2026 anync
// SPDX-License-Identifier: MIT
//
// 本文件源自 TaskbarLyrics (https://github.com/ANYNC/TaskbarLyrics)
// 的 TaskbarLyrics.Core.Tests，原始许可为 MIT（见仓库根目录 LICENSE-TaskbarLyrics）。
// 本仓库整体按 GPL-3.0-or-later 分发。

using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using FluentFlyout.Lyrics.Models;
using FluentFlyout.Lyrics.Services;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class SqliteLyricCacheTests : IDisposable
{
    private const string ManualContext = LyricSourceSelection.ManualCacheContext;
    private const string DatabaseFile = "lyrics-cache-v2.db";
    private const string RawFile = "lyric-pipeline-raw-v1.json";
    private const string ParsedFile = "lyric-pipeline-parsed-v1.json";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"sqlite-lyric-cache-{Guid.NewGuid():N}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APlayerChangeCancelsPendingWritesWithoutAlteringMemoryOrDisk(bool restore)
    {
        var track = CreateTrack("same song");
        using (var cache = new SqliteLyricCache(_directory))
        {
            Assert.True(cache.Store(track, CreateLyrics("saved", "a"), ManualContext));
            using var blocker = new SqliteConnection($"Data Source={Path.Combine(_directory, DatabaseFile)};Pooling=False");
            blocker.Open();
            using var transaction = blocker.BeginTransaction();
            using var playerChanged = new CancellationTokenSource();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var operation = Task.Run(() =>
            {
                started.SetResult();
                return restore
                    ? cache.ForgetManualSelection(track, playerChanged.Token)
                    : cache.StoreManualSelection(track, CreateLyrics("late", "b"), playerChanged.Token);
            });
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            playerChanged.Cancel();
            transaction.Rollback();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
            Assert.True(cache.TryGet(track, ManualContext, out var previous));
            Assert.Equal("saved", previous!.CandidateId);
            Assert.Equal(LyricAcquisitionKind.MemoryCache, previous.Acquisition);
        }

        using var reopened = new SqliteLyricCache(_directory);
        Assert.True(reopened.TryGet(track, ManualContext, out var result));
        Assert.Equal("saved", result!.CandidateId);
    }

    [Fact]
    public void ForgetOnlyRemovesTheCurrentTracksManualSelection()
    {
        var track = CreateTrack("first");
        var other = CreateTrack("second");
        using (var cache = new SqliteLyricCache(_directory))
        {
            Assert.True(cache.Store(track, CreateLyrics("auto", "line")));
            Assert.True(cache.Store(track, CreateLyrics("manual", "line"), ManualContext));
            Assert.True(cache.Store(other, CreateLyrics("other", "line"), ManualContext));
            Assert.True(cache.ForgetManualSelection(track));
            Assert.False(cache.TryGet(track, ManualContext, out _));
        }

        using var reopened = new SqliteLyricCache(_directory);
        Assert.False(reopened.TryGet(track, ManualContext, out _));
        Assert.True(reopened.TryGet(track, out var automatic));
        Assert.Equal("auto", automatic!.CandidateId);
        Assert.True(reopened.TryGet(other, ManualContext, out var remembered));
        Assert.Equal("other", remembered!.CandidateId);
    }

    [Fact]
    public async Task ForkImportsAutomaticLyricsWithoutMutatingTheStandaloneAppsDirectory()
    {
        var legacy = Path.Combine(_directory, "old");
        var current = Path.Combine(_directory, "new");
        Directory.CreateDirectory(legacy);
        var track = CreateTrack("song");
        var path = Path.Combine(legacy, JsonResolvedLyricCache.DefaultFileName);
        using (var oldCache = new JsonResolvedLyricCache(path))
        {
            Assert.True(oldCache.Store(track, CreateLyrics("candidate", "line", TimeSpan.FromMinutes(4))));
        }

        var original = File.ReadAllBytes(path);
        using (var cache = new SqliteLyricCache(current, legacy))
        {
            await cache.PrepareAsync(CancellationToken.None);
            Assert.True(cache.TryGet(track, out var lyrics));
            Assert.Equal(TimeSpan.FromMinutes(4), lyrics!.SourceTrackDuration);
            Assert.True(File.Exists(Path.Combine(current, DatabaseFile)));
            cache.Clear();
        }

        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.False(File.Exists(Path.Combine(legacy, DatabaseFile)));
        using var reopened = new SqliteLyricCache(current, legacy);
        Assert.False(reopened.TryGet(track, out _));
    }

    [Fact]
    public async Task LockedLegacyFileDoesNotBlockNewChoicesOrPreventTheNextImport()
    {
        var legacy = Directory.CreateDirectory(Path.Combine(_directory, "old")).FullName;
        var path = Path.Combine(legacy, JsonResolvedLyricCache.DefaultFileName);
        var original = CreateTrack("original");
        var recent = CreateTrack("recent");
        using (var old = new JsonResolvedLyricCache(path))
            Assert.True(old.Store(original, CreateLyrics("old", "line"), ManualContext));

        var bytes = File.ReadAllBytes(path);
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (var cache = new SqliteLyricCache(_directory, legacy))
        {
            await cache.PrepareAsync(CancellationToken.None);
            Assert.True(cache.Store(recent, CreateLyrics("new", "line"), ManualContext));
        }

        using var reopened = new SqliteLyricCache(_directory, legacy);
        Assert.True(reopened.TryGet(recent, ManualContext, out var fresh));
        Assert.Equal("new", fresh!.CandidateId);
        Assert.True(reopened.TryGet(original, ManualContext, out var imported));
        Assert.Equal("old", imported!.CandidateId);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task DelayedImportCannotUndoAnExplicitReset(int failedStarts)
    {
        var legacy = Directory.CreateDirectory(Path.Combine(_directory, "old")).FullName;
        var path = Path.Combine(legacy, JsonResolvedLyricCache.DefaultFileName);
        var track = CreateTrack("song");
        var other = CreateTrack("other");
        using (var old = new JsonResolvedLyricCache(path))
        {
            Assert.True(old.Store(track, CreateLyrics("automatic", "line")));
            Assert.True(old.Store(track, CreateLyrics("obsolete", "line"), ManualContext));
            Assert.True(old.Store(other, CreateLyrics("unrelated", "line"), ManualContext));
        }

        var original = File.ReadAllBytes(path);
        File.AppendAllText(path, "{");
        for (var attempt = 0; attempt < failedStarts; attempt++)
        {
            using var cache = new SqliteLyricCache(_directory, legacy);
            await cache.PrepareAsync(CancellationToken.None);
            if (attempt == 0)
            {
                Assert.True(cache.Store(track, CreateLyrics("choice", "line"), ManualContext));
                Assert.True(cache.ForgetManualSelection(track));
            }
            Assert.False(cache.TryGet(track, ManualContext, out _));
        }

        File.WriteAllBytes(path, original);
        using var reopened = new SqliteLyricCache(_directory, legacy);
        Assert.False(reopened.TryGet(track, ManualContext, out _));
        Assert.True(reopened.TryGet(track, out var automatic));
        Assert.Equal("automatic", automatic!.CandidateId);
        Assert.True(reopened.TryGet(other, ManualContext, out var unrelated));
        Assert.Equal("unrelated", unrelated!.CandidateId);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ImportsManualSelectionsWithoutImportingCandidateCaches()
    {
        Directory.CreateDirectory(_directory);
        var track = CreateTrack("song");
        var raw = CreateRaw("candidate", new string('a', 50_000));
        var lyrics = CreateLyrics(raw.CandidateId, new string('中', 18_000), TimeSpan.FromSeconds(231));
        var legacy = new LyricPipelineCache(
            new JsonLyricCacheStore<RawLyricCacheEnvelope>(Path.Combine(_directory, RawFile)),
            new JsonLyricCacheStore<ParsedLyricCacheEnvelope>(Path.Combine(_directory, ParsedFile)));
        legacy.StoreRaw(raw, DateTimeOffset.UtcNow);
        legacy.StoreParsed(raw, lyrics.Content, "parser", "1", "1");
        var resolvedPath = Path.Combine(_directory, JsonResolvedLyricCache.DefaultFileName);
        using (var oldResolved = new JsonResolvedLyricCache(resolvedPath))
        {
            Assert.True(oldResolved.Store(track, lyrics, ManualContext));
        }
        // Old files may carry a UTF-8 BOM, and a single record can exceed the read buffer.
        File.WriteAllText(resolvedPath, File.ReadAllText(resolvedPath), new UTF8Encoding(true));

        using (var cache = new SqliteLyricCache(_directory))
        {
            await cache.PrepareAsync(CancellationToken.None);
            Assert.False(cache.TryGet(track, out _));
            Assert.True(cache.TryGet(track with { Album = "Different title release" }, ManualContext, out var stored));
            Assert.Equal(LyricAcquisitionKind.DiskCache, stored!.Acquisition);
            Assert.Equal(lyrics.Content.Lines[0].Text, stored.Content.Lines[0].Text);
            Assert.Equal(2L, Count("legacy_import"));

            await SqliteLyricCache.Pipeline.PrepareAsync(CancellationToken.None);
            Assert.False(SqliteLyricCache.Pipeline.TryGetRaw(raw.ProviderId, raw.CandidateId, out _, out _));
            Assert.False(SqliteLyricCache.Pipeline.TryGetParsed(raw, "parser", "1", "1", out _, out _));
            Assert.Equal(2L, Count("legacy_import"));
            Assert.Equal(1L, Count("cache_entry"));
            Assert.Equal(1L, Count("lyric_content"));
        }

        Assert.True(File.Exists(Path.Combine(_directory, RawFile)));
        Assert.True(File.Exists(Path.Combine(_directory, ParsedFile)));
        Assert.True(File.Exists(resolvedPath));
        using var reopened = new SqliteLyricCache(_directory);
        Assert.False(SqliteLyricCache.Pipeline.TryGetRaw(raw.ProviderId, raw.CandidateId, out _, out _));
        Assert.True(reopened.TryGet(track, ManualContext, out var pinned));
        Assert.Equal(lyrics.Content.Lines[0].Text, pinned!.Content.Lines[0].Text);
        Assert.Equal(lyrics.SourceTrackDuration, pinned.SourceTrackDuration);
    }

    [Fact]
    public async Task OpeningAnExistingDatabasePrunesCandidateRowsAndRetainsAutomaticAndManualSelections()
    {
        var track = CreateTrack("song");
        var automaticTrack = CreateTrack("automatic");
        const string selectedText = "selected lyric";
        using (var existing = new SqliteLyricCache(_directory))
        {
            var lyrics = CreateLyrics("candidate", selectedText);
            Assert.True(existing.Store(track, lyrics, ManualContext));
            Assert.True(existing.Store(automaticTrack, lyrics));
        }

        var databasePath = Path.Combine(_directory, DatabaseFile);
        using (var database = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
            Pooling = false
        }.ToString()))
        {
            database.Open();
            using var seed = database.CreateCommand();
            seed.CommandText = """
                INSERT INTO lyric_content(id, payload) VALUES (zeroblob(32), zeroblob(1048576));
                INSERT INTO cache_entry(kind, cache_key, metadata, content_id)
                    VALUES (1, 'RAW', zeroblob(1048576), NULL);
                INSERT INTO cache_entry(kind, cache_key, metadata, content_id)
                    SELECT 2, 'SHARED', X'7B7D', content_id FROM cache_entry WHERE kind = 3 LIMIT 1;
                INSERT INTO cache_entry(kind, cache_key, metadata, content_id)
                    VALUES (2, 'INTERMEDIATE', X'7B7D', zeroblob(32));
                """;
            seed.ExecuteNonQuery();
        }

        var oldDatabaseBytes = new FileInfo(databasePath).Length;
        using var reopened = new SqliteLyricCache(_directory);
        await reopened.PrepareAsync(CancellationToken.None);

        Assert.Equal(2L, Count("cache_entry"));
        Assert.Equal(1L, Count("lyric_content"));
        Assert.True(new FileInfo(databasePath).Length < oldDatabaseBytes);
        Assert.True(reopened.TryGet(track, ManualContext, out var remembered));
        Assert.Equal(selectedText, remembered!.Content.Lines[0].Text);
        Assert.True(reopened.TryGet(automaticTrack, out var automatic));
        Assert.Equal(selectedText, automatic!.Content.Lines[0].Text);
    }

    [Fact]
    public async Task CancellationLeavesPreparationAvailableForTheNextRequest()
    {
        using var cache = new SqliteLyricCache(_directory);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await cache.PrepareAsync(cancellation.Token));
        Assert.False(File.Exists(Path.Combine(_directory, DatabaseFile)));

        await cache.PrepareAsync(CancellationToken.None);
        Assert.Equal(2L, Count("legacy_import"));
    }

    [Fact]
    public void IncompleteMigrationRollsBackAndCanBeRetriedWithRepairedJson()
    {
        Directory.CreateDirectory(_directory);
        var track = CreateTrack("song");
        var path = Path.Combine(_directory, JsonResolvedLyricCache.DefaultFileName);
        using (var oldCache = new JsonResolvedLyricCache(path))
        {
            Assert.True(oldCache.Store(track, CreateLyrics("candidate", "line"), ManualContext));
        }

        var validJson = File.ReadAllText(path);
        var invalidJson = validJson + "{";
        File.WriteAllText(path, invalidJson);
        using (var cache = new SqliteLyricCache(_directory))
        {
            Assert.False(cache.TryGet(track, ManualContext, out _));
            Assert.Equal(0L, Count("cache_entry"));
            Assert.Equal(0L, Count("lyric_content"));
            Assert.Equal(0L, Count("legacy_import"));
        }
        Assert.Equal(invalidJson, File.ReadAllText(path));

        File.WriteAllText(path, validJson);
        using var reopened = new SqliteLyricCache(_directory);
        Assert.True(reopened.TryGet(track, ManualContext, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("custom-sources")]
    public async Task VersionOneBindingsOverrideOnlyUntilResetAcrossSourcesAndRestarts(string? context)
    {
        var track = CreateTrack("song");
        var other = CreateTrack("other");
        var path = WriteBindings((track, "older"), (track, "latest"), (other, "other-choice"));
        var original = File.ReadAllBytes(path);
        using (var cache = new SqliteLyricCache(_directory))
        {
            await cache.PrepareAsync(CancellationToken.None);
            Assert.False(cache.TryGet(track, out _));
            Assert.True(cache.TryGet(track, ManualContext, out var stored));
            Assert.Equal("latest", stored!.CandidateId);
            Assert.Equal(2L, Count("lyric_content"));
            Assert.True(cache.Store(track, CreateLyrics("automatic", "auto")));
            Assert.True(cache.Store(track, CreateLyrics("configured", "auto"), "custom-sources"));
            using var coordinator = CreateCacheReader(cache, context);
            var hit = await coordinator.ResolveWithResultAsync(track);
            Assert.Equal(LyricMatchPath.RememberedSelection, hit.Path);
            Assert.Equal("latest", hit.Lyrics!.CandidateId);
            Assert.True(cache.ForgetManualSelection(track));
            Assert.False(cache.TryGet(track, ManualContext, out _));
        }

        using var reopened = new SqliteLyricCache(_directory);
        using var reader = CreateCacheReader(reopened, context);
        var automatic = await reader.ResolveWithResultAsync(track);
        Assert.Equal(context is null ? "automatic" : "configured", automatic.Lyrics!.CandidateId);
        Assert.Equal("other-choice", (await reader.ResolveAsync(other))!.CandidateId);
        Assert.False(reopened.TryGet(track, ManualContext, out _));
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void DelayedVersionOneImportRespectsAResetAndANewerChoice()
    {
        var track = CreateTrack("reset");
        var changed = CreateTrack("changed");
        var other = CreateTrack("untouched");
        var path = WriteBindings((track, "obsolete"), (changed, "old"), (other, "kept"));
        var original = File.ReadAllBytes(path);
        File.AppendAllText(path, "{");
        using (var cache = new SqliteLyricCache(_directory))
        {
            Assert.True(cache.ForgetManualSelection(track));
            Assert.True(cache.Store(changed, CreateLyrics("new", "line"), ManualContext));
        }

        File.WriteAllBytes(path, original);
        using var reopened = new SqliteLyricCache(_directory);
        Assert.False(reopened.TryGet(track, ManualContext, out _));
        Assert.False(reopened.TryGet(track, out _));
        Assert.True(reopened.TryGet(changed, ManualContext, out var newer));
        Assert.Equal("new", newer!.CandidateId);
        Assert.True(reopened.TryGet(other, ManualContext, out var untouched));
        Assert.Equal("kept", untouched!.CandidateId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpgradingAnExistingDatabaseMovesOnlyVerifiedV1Copies(bool resetWhileLocked)
    {
        var old = CreateTrack("old");
        var newer = CreateTrack("newer");
        var automatic = CreateTrack("auto");
        var refreshed = CreateTrack("refreshed");
        var absent = CreateTrack("absent");
        using (var cache = new SqliteLyricCache(_directory))
        {
            Assert.True(cache.Store(old, CreateLyrics("v1", "v1")));
            Assert.True(cache.Store(newer, CreateLyrics("v1", "v1")));
            Assert.True(cache.Store(newer, CreateLyrics("new", "new"), ManualContext));
            Assert.True(cache.Store(automatic, CreateLyrics("different", "v1")));
            Assert.True(cache.Store(refreshed, CreateLyrics("v1", "new content")));
        }
        // Recreate the old import marker without changing the schema or payloads.
        using (var database = new SqliteConnection($"Data Source={Path.Combine(_directory, DatabaseFile)};Pooling=False"))
        {
            database.Open();
            using var command = database.CreateCommand();
            command.CommandText = "DELETE FROM legacy_import WHERE kind = 4";
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        var path = WriteBindings((old, "v1"), (newer, "v1"), (automatic, "v1"), (refreshed, "v1"), (absent, "v1"));
        var bytes = File.ReadAllBytes(path);
        if (resetWhileLocked)
        {
            using var locked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var cache = new SqliteLyricCache(_directory);
            Assert.True(cache.ForgetManualSelection(old));
        }

        using (var upgraded = new SqliteLyricCache(_directory))
        {
            Assert.Equal(!resetWhileLocked, upgraded.TryGet(old, ManualContext, out _));
            Assert.False(upgraded.TryGet(old, out _));
            Assert.True(upgraded.TryGet(newer, ManualContext, out var saved));
            Assert.Equal("new", saved!.CandidateId);
            Assert.False(upgraded.TryGet(newer, out _));
            Assert.True(upgraded.TryGet(automatic, out var auto));
            Assert.Equal("different", auto!.CandidateId);
            Assert.True(upgraded.TryGet(refreshed, out var fresh));
            Assert.Equal("new content", fresh!.Content.Lines[0].Text);
            Assert.False(upgraded.TryGet(absent, ManualContext, out _));
            Assert.True(upgraded.ForgetManualSelection(old));
        }
        using var reopened = new SqliteLyricCache(_directory);
        Assert.False(reopened.TryGet(old, ManualContext, out _));
        Assert.False(reopened.TryGet(old, out _));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    private static LyricResolutionCoordinator CreateCacheReader(SqliteLyricCache cache, string? context)
    {
        var source = new StubLyricSource(KnownLyricProviders.QQMusic);
        LyricProviderId[] order = [source.ProviderId];
        return new LyricResolutionCoordinator([source], [], [new LyricifyPayloadParser()], SqliteLyricCache.Pipeline,
            mappingResolver: new PassThroughMappingResolver(),
            trustPolicy: new LyricProviderTrustPolicy(order, order), resolvedLyricCache: cache,
            sourceSelectionResolver: _ => new LyricSourceSelection(order, context));
    }

    private string WriteBindings(params (TrackInfo Track, string Candidate)[] choices)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, JsonResolvedLyricCache.LegacyFileName);
        var bindings = choices.Select(pair => new
        {
            trackId = pair.Track.Id,
            title = pair.Track.Title,
            artist = pair.Track.Artist,
            album = pair.Track.Album,
            sourceApp = pair.Track.SourceApp,
            duration = pair.Track.Duration,
            providerId = KnownLyricProviders.QQMusic.Value,
            candidateId = pair.Candidate,
            acquisition = LyricAcquisitionKind.Remote,
            diagnostics = new Dictionary<string, string>(),
            content = CreateLyrics(pair.Candidate, pair.Candidate).Content
        });
        File.WriteAllText(path, JsonSerializer.Serialize(new { bindings, version = 1 }));
        return path;
    }

    [Fact]
    public void ClearBeforeFirstUsePreventsReimportOfOldSelections()
    {
        Directory.CreateDirectory(_directory);
        var track = CreateTrack("song");
        var path = Path.Combine(_directory, JsonResolvedLyricCache.DefaultFileName);
        using (var oldCache = new JsonResolvedLyricCache(path))
        {
            Assert.True(oldCache.Store(track, CreateLyrics("candidate", "line"), ManualContext));
        }
        var backup = File.ReadAllText(path);
        using (var cache = new SqliteLyricCache(_directory))
        {
            cache.Clear();
            Assert.False(File.Exists(path));
        }

        // An old copy returning later must not resurrect a cleared selection.
        File.WriteAllText(path, backup);
        using var reopened = new SqliteLyricCache(_directory);
        Assert.False(reopened.TryGet(track, ManualContext, out _));
    }

    [Fact]
    public void MemoryCacheEvictsLeastRecentlyUsedEntriesAndFallsBackToDisk()
    {
        using var cache = new SqliteLyricCache(_directory);
        var lyrics = CreateLyrics("candidate", "line");
        var tracks = Enumerable.Range(1, 33).Select(index => CreateTrack($"song {index}")).ToArray();
        foreach (var track in tracks.Take(32))
        {
            Assert.True(cache.Store(track, lyrics));
        }

        Assert.True(cache.TryGet(tracks[0], out var oldest));
        Assert.Equal(LyricAcquisitionKind.MemoryCache, oldest!.Acquisition);
        Assert.True(cache.Store(tracks[32], lyrics));

        Assert.True(cache.TryGet(tracks[0], out var recent));
        Assert.Equal(LyricAcquisitionKind.MemoryCache, recent!.Acquisition);
        Assert.True(cache.TryGet(tracks[1], out var evicted));
        Assert.Equal(LyricAcquisitionKind.DiskCache, evicted!.Acquisition);
    }

    [Fact]
    public void MemoryBudgetAlsoEvictsLargeRecordsBelowTheEntryLimit()
    {
        using var cache = new SqliteLyricCache(_directory);
        var largeText = new string('a', 600_000);
        var tracks = Enumerable.Range(0, 8).Select(index => CreateTrack($"song {index}")).ToArray();
        var lyrics = CreateLyrics("candidate", largeText);
        foreach (var track in tracks)
        {
            Assert.True(cache.Store(track, lyrics));
        }

        Assert.True(cache.TryGet(tracks[7], out var recent));
        Assert.Equal(LyricAcquisitionKind.MemoryCache, recent!.Acquisition);
        Assert.True(cache.TryGet(tracks[0], out var evicted));
        Assert.Equal(LyricAcquisitionKind.DiskCache, evicted!.Acquisition);
    }

    [Fact]
    public void CandidateWritesDoNotPersistOrChangeTheResolvedMemoryCache()
    {
        using var cache = new SqliteLyricCache(_directory);
        var track = CreateTrack("cached song");
        Assert.True(cache.Store(track, CreateLyrics("candidate", "line")));

        var raw = CreateRaw("candidate", "original");
        SqliteLyricCache.Pipeline.StoreRaw(raw, DateTimeOffset.UtcNow);
        SqliteLyricCache.Pipeline.StoreParsed(raw, CreateLyrics("candidate", "intermediate").Content, "parser", "1", "1");
        Assert.False(SqliteLyricCache.Pipeline.TryGetRaw(raw.ProviderId, raw.CandidateId, out _, out _));
        Assert.False(SqliteLyricCache.Pipeline.TryGetParsed(raw, "parser", "1", "1", out _, out _));
        Assert.Equal(1L, Count("cache_entry"));
        Assert.Equal(1L, Count("lyric_content"));

        Assert.True(cache.TryGet(track, out var remembered));
        Assert.Equal(LyricAcquisitionKind.MemoryCache, remembered!.Acquisition);
    }

    private long Count(string table)
    {
        using var database = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_directory, DatabaseFile),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        database.Open();
        using var command = database.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)command.ExecuteScalar()!;
    }

    private static TrackInfo CreateTrack(string title) =>
        new(title, title, "Artist", "Album", "QQMusic", TimeSpan.FromMinutes(3));

    private static RawLyricPayload CreateRaw(string candidate, string text) =>
        new(KnownLyricProviders.QQMusic, candidate, LyricPayloadFormat.Lrc, text, null, false, false,
            new Dictionary<string, string>());

    private static ResolvedLyrics CreateLyrics(string candidate, string text, TimeSpan? duration = null) =>
        new(new ParsedLyrics(
                [new ParsedLyricLine(TimeSpan.Zero, null, text)],
                LyricTimingKind.LineTimed, LyricTimingProvenance.ProviderSupplied, LyricPayloadFormat.Lrc),
            KnownLyricProviders.QQMusic, candidate, LyricAcquisitionKind.Remote, new Dictionary<string, string>(), duration);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
