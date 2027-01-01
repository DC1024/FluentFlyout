// Copyright (c) 2026 anync
// SPDX-License-Identifier: MIT
//
// 本文件源自 TaskbarLyrics (https://github.com/ANYNC/TaskbarLyrics)
// 的 TaskbarLyrics.Core，原始许可为 MIT（见仓库根目录 LICENSE-TaskbarLyrics）。
// 本仓库整体按 GPL-3.0-or-later 分发。

using FluentFlyout.Lyrics.Abstractions;
using FluentFlyout.Lyrics.Models;
using static FluentFlyout.Lyrics.Services.ResolvedLyricCacheRecords;

namespace FluentFlyout.Lyrics.Services;

/// <summary>
/// Stores final lyric selections on disk and keeps recently used selections in memory.
/// </summary>
public sealed class SqliteLyricCache : IContextualResolvedLyricCache, IDisposable
{
    private readonly LyricCacheDatabase _database;

    public SqliteLyricCache(string directory, string? legacyDirectory = null)
    {
        _database = new LyricCacheDatabase(Path.GetFullPath(directory),
            legacyDirectory is null ? null : Path.GetFullPath(legacyDirectory));
    }

    public static ILyricPipelineCache Pipeline => NoOpLyricPipelineCache.Instance;

    public static SqliteLyricCache CreateDefault()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return new SqliteLyricCache(Path.Combine(appData, "FluentFlyout", "Lyrics"),
            Path.Combine(appData, "TaskbarLyrics", "database"));
    }

    public ValueTask PrepareAsync(CancellationToken cancellationToken) =>
        _database.PrepareAsync(cancellationToken);

    public bool TryGet(TrackInfo track, out ResolvedLyrics? resolvedLyrics) =>
        TryGetCore(track, null, out resolvedLyrics, out _);

    public bool TryGet(TrackInfo track, string context, out ResolvedLyrics? resolvedLyrics) =>
        TryGetCore(track, context, out resolvedLyrics, out _);

    internal bool TryGetCore(TrackInfo track, string? context, out ResolvedLyrics? lyrics, out TimeSpan recordedDuration)
    {
        lyrics = null;
        recordedDuration = TimeSpan.Zero;
        if (track is null || !TryCreateCacheKey(track.Title, track.Artist, context, out var key) ||
            !_database.TryGet(key, out var entry, out var acquisition))
        {
            return false;
        }

        if (entry is not null && IsValidEntry(key, entry) && TryCreateResolvedLyrics(entry, acquisition, out lyrics))
        {
            recordedDuration = entry.Duration;
            return true;
        }

        _database.Remove(key);
        return false;
    }

    public bool Store(TrackInfo track, ResolvedLyrics resolvedLyrics) =>
        StoreCore(track, resolvedLyrics, null).IsSaved;

    public bool Store(TrackInfo track, ResolvedLyrics resolvedLyrics, string context) =>
        StoreCore(track, resolvedLyrics, context).IsSaved;

    public ResolvedLyricCacheStoreResult StoreWithResult(TrackInfo track, ResolvedLyrics resolvedLyrics) =>
        StoreCore(track, resolvedLyrics, null);

    public ResolvedLyricCacheStoreResult StoreWithResult(TrackInfo track, ResolvedLyrics resolvedLyrics, string context) =>
        StoreCore(track, resolvedLyrics, context);

    public bool StoreManualSelection(TrackInfo track, ResolvedLyrics lyrics, CancellationToken cancellationToken) =>
        StoreCore(track, lyrics, LyricSourceSelection.ManualCacheContext, cancellationToken).IsSaved;

    private ResolvedLyricCacheStoreResult StoreCore(TrackInfo track, ResolvedLyrics lyrics, string? context,
        CancellationToken cancellationToken = default)
    {
        var validation = PrepareStore(track, lyrics, context, out var key, out var entry);
        if (!validation.IsSaved)
        {
            return validation;
        }

        return _database.Store(key, entry, cancellationToken: cancellationToken)
            ? new(true, null)
            : new(false, "缓存文件写入失败，请检查用户数据目录和磁盘空间。");
    }

    internal bool TryRefresh(TrackInfo track, string? context, ResolvedLyrics expected,
        ResolvedLyrics replacement, CancellationToken cancellationToken) =>
        PrepareStore(track, replacement, context, out var key, out var entry).IsSaved &&
        _database.Store(key, entry, expected, cancellationToken);

    public bool ForgetManualSelection(TrackInfo track) => ForgetManualSelection(track, CancellationToken.None);

    public bool ForgetManualSelection(TrackInfo track, CancellationToken cancellationToken) =>
        TryCreateCacheKey(track.Title, track.Artist, LyricSourceSelection.ManualCacheContext, out var key)
        && _database.Remove(key, isExplicitReset: true, cancellationToken);

    public void Clear() => _database.Clear();

    public void Dispose() => _database.Dispose();
}
