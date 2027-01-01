// Copyright (c) 2026 anync
// SPDX-License-Identifier: MIT
//
// 本文件源自 TaskbarLyrics (https://github.com/ANYNC/TaskbarLyrics)
// 的 TaskbarLyrics.Core.Tests，原始许可为 MIT（见仓库根目录 LICENSE-TaskbarLyrics）。
// 本仓库整体按 GPL-3.0-or-later 分发。

using System.Text.Json;
using FluentFlyout.Lyrics.Models;
using FluentFlyout.Lyrics.Services;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class ResolvedLyricCacheTests
{
    [Fact]
    public void WhitespaceSyllableIsPreservedWhenRememberingLyrics()
    {
        using var fixture = CacheFile.Create();
        var track = CreateTrack("Song", "Artist", "Album", "QQMusic", "track-id", null, TimeSpan.FromMinutes(3));
        var resolved = new ResolvedLyrics(
            new ParsedLyrics(
                [new ParsedLyricLine(
                    TimeSpan.Zero,
                    TimeSpan.FromSeconds(1),
                    "Two words",
                    segments:
                    [
                        new ParsedLyricSegment(TimeSpan.Zero, TimeSpan.FromMilliseconds(400), "Two"),
                        new ParsedLyricSegment(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(500), " "),
                        new ParsedLyricSegment(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), "words")
                    ])],
                LyricTimingKind.WordTimed,
                LyricTimingProvenance.ProviderSupplied,
                LyricPayloadFormat.Qrc),
            KnownLyricProviders.QQMusic,
            "candidate-1",
            LyricAcquisitionKind.Remote,
            new Dictionary<string, string>());

        using (var cache = new JsonResolvedLyricCache(fixture.Path))
        {
            Assert.True(cache.Store(track, resolved, LyricSourceSelection.ManualCacheContext));
        }

        using var reloaded = new JsonResolvedLyricCache(fixture.Path);
        Assert.True(reloaded.TryGet(track, LyricSourceSelection.ManualCacheContext, out var remembered));
        Assert.Equal(" ", remembered!.Content.Lines[0].Segments[1].Text);
    }

    /// <summary>
    /// 歌词源声明的曲长必须跟着缓存一起落盘。
    ///
    /// 落了盘，命中缓存的那条路径才能拿到真实曲长；否则每次热启动都会退回
    /// 「末行 + 尾奏余量」的退化估计，白丢精度——而网易云的播放场景里
    /// 缓存命中恰恰是常态（同一首歌反复听）。
    /// </summary>
    [Fact]
    public void SourceTrackDurationSurvivesCacheRoundTrip()
    {
        using var fixture = CacheFile.Create();
        var track = CreateTrack("Song", "Artist", "Album", "QQMusic", "track-id", null, TimeSpan.Zero);
        var resolved = new ResolvedLyrics(
            new ParsedLyrics(
                [new ParsedLyricLine(TimeSpan.FromSeconds(10), null, "line")],
                LyricTimingKind.LineTimed,
                LyricTimingProvenance.ProviderSupplied,
                LyricPayloadFormat.Lrc),
            KnownLyricProviders.QQMusic,
            "candidate-duration",
            LyricAcquisitionKind.Remote,
            new Dictionary<string, string>(),
            TimeSpan.FromSeconds(243));

        using (var cache = new JsonResolvedLyricCache(fixture.Path))
        {
            Assert.True(cache.Store(track, resolved));
        }

        using var reloaded = new JsonResolvedLyricCache(fixture.Path);
        Assert.True(reloaded.TryGet(track, out var remembered));
        Assert.Equal(TimeSpan.FromSeconds(243), remembered!.SourceTrackDuration);
    }

    [Fact]
    public void InvalidTrackIdentityReturnsAStoreFailureReason()
    {
        using var fixture = CacheFile.Create();
        using var cache = new JsonResolvedLyricCache(fixture.Path);
        var track = CreateTrack("Song", string.Empty, "Album", "QQMusic", "track-id", null, TimeSpan.Zero);

        var result = cache.StoreWithResult(track, CreateResolved("lyrics"));

        Assert.False(result.IsSaved);
        Assert.Contains("歌手", result.FailureReason);
        Assert.False(File.Exists(fixture.Path));
    }

    [Fact]
    public void SelectionContextsDoNotReuseDefaultOrOtherPlayerResults()
    {
        using var fixture = CacheFile.Create();
        var track = CreateTrack("Song", "Artist", "Album", "QQMusic", "id", null, TimeSpan.FromMinutes(3));
        using (var cache = new JsonResolvedLyricCache(fixture.Path))
        {
            Assert.True(cache.Store(track, CreateResolved("default")));
            Assert.True(cache.Store(track, CreateResolved("qq custom"), "QQMusic:Kugou:1"));
            Assert.False(cache.TryGet(track, "Spotify:Kugou:1", out _));
            Assert.True(cache.TryGet(track, out var defaultLyrics));
            Assert.Equal("default", defaultLyrics!.Content.Lines[0].Text);
        }

        using var reloaded = new JsonResolvedLyricCache(fixture.Path);
        Assert.True(reloaded.TryGet(track, "QQMusic:Kugou:1", out var customLyrics));
        Assert.Equal("qq custom", customLyrics!.Content.Lines[0].Text);
    }

    [Fact]
    public void VersionOneCacheRemainsReadableAndIsUpgradedOnWrite()
    {
        using var fixture = CacheFile.Create();
        var track = CreateTrack("Song", "Artist", "Album", "Player", "id", null, TimeSpan.FromMinutes(3));
        using (var cache = new JsonResolvedLyricCache(fixture.Path))
        {
            Assert.True(cache.Store(track, CreateResolved("existing")));
        }
        var versionTwo = File.ReadAllText(fixture.Path);
        File.WriteAllText(fixture.Path, versionTwo.Replace("\"version\": 2", "\"version\": 1", StringComparison.Ordinal));

        using var reloaded = new JsonResolvedLyricCache(fixture.Path);
        Assert.True(reloaded.TryGet(track, out var existing));
        Assert.Equal("existing", existing!.Content.Lines[0].Text);
        Assert.True(reloaded.Store(track, CreateResolved("new"), "Player:custom"));
        using var document = JsonDocument.Parse(File.ReadAllText(fixture.Path));
        Assert.Equal(2, document.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public void CacheKeyIgnoresPlayerAlbumDurationAndIdentifiers()
    {
        using var fixture = CacheFile.Create();
        var storedTrack = CreateTrack(
            "  Ｃａｆé\t Song ",
            "  THE  ARTIST ",
            "Original Album",
            "Player A",
            "track-a",
            "song-a",
            TimeSpan.FromMinutes(3));
        var equivalentTrack = CreateTrack(
            "café song",
            "the artist",
            "Different Album",
            "Player B",
            "track-b",
            "song-b",
            TimeSpan.FromSeconds(2));

        using var cache = new JsonResolvedLyricCache(fixture.Path);
        Assert.True(cache.Store(storedTrack, CreateResolved("remembered")));
        Assert.True(cache.TryGet(equivalentTrack, out var resolved));
        Assert.Equal(LyricAcquisitionKind.MemoryCache, resolved!.Acquisition);
        Assert.Equal("remembered", resolved.Content.Lines[0].Text);
    }

    [Fact]
    public void DifferentTitleOrArtistMisses()
    {
        using var fixture = CacheFile.Create();
        using var cache = new JsonResolvedLyricCache(fixture.Path);
        var track = CreateTrack("Song", "Artist", "Album", "Player", "id", null, TimeSpan.FromMinutes(3));

        Assert.True(cache.Store(track, CreateResolved("lyrics")));
        Assert.False(cache.TryGet(track with { Title = "Other Song" }, out _));
        Assert.False(cache.TryGet(track with { Artist = "Other Artist" }, out _));
        Assert.False(cache.TryGet(track with { Title = " " }, out _));
    }

    [Fact]
    public void LaterStoreReplacesEarlierValueForSameNormalizedKey()
    {
        using var fixture = CacheFile.Create();
        var track = CreateTrack("Song", "Artist", "Album", "Player", "id", null, TimeSpan.FromMinutes(3));
        using var cache = new JsonResolvedLyricCache(fixture.Path);

        Assert.True(cache.Store(track, CreateResolved("first")));
        Assert.True(cache.Store(track with { Album = "Deluxe", Duration = TimeSpan.FromSeconds(1) }, CreateResolved("second")));
        Assert.True(cache.TryGet(track, out var resolved));
        Assert.Equal("second", resolved!.Content.Lines[0].Text);

        using var document = JsonDocument.Parse(File.ReadAllText(fixture.Path));
        Assert.Single(document.RootElement.GetProperty("entries").EnumerateObject());
        using var reloaded = new JsonResolvedLyricCache(fixture.Path);
        Assert.True(reloaded.TryGet(track, out var reloadedLyrics));
        Assert.Equal(LyricAcquisitionKind.DiskCache, reloadedLyrics!.Acquisition);
        Assert.Equal("second", reloadedLyrics.Content.Lines[0].Text);
    }

    [Fact]
    public void InvalidRecordIsRemovedAndUnknownVersionIsSafeMiss()
    {
        using var invalidFixture = CacheFile.Create();
        File.WriteAllText(
            invalidFixture.Path,
            "{\"version\":1,\"entries\":{\"bad\":{\"providerId\":\"QQMusic\",\"candidateId\":\"candidate\",\"diagnostics\":{},\"content\":null}}}");
        var track = CreateTrack("Song", "Artist", "Album", "Player", "id", null, TimeSpan.Zero);
        using (var cache = new JsonResolvedLyricCache(invalidFixture.Path))
        {
            Assert.False(cache.TryGet(track, out _));
        }

        using (var document = JsonDocument.Parse(File.ReadAllText(invalidFixture.Path)))
        {
            Assert.Empty(document.RootElement.GetProperty("entries").EnumerateObject());
        }

        using var unknownFixture = CacheFile.Create();
        const string unknownVersion = "{\"version\":99,\"entries\":{}}";
        File.WriteAllText(unknownFixture.Path, unknownVersion);
        using (var cache = new JsonResolvedLyricCache(unknownFixture.Path))
        {
            Assert.False(cache.TryGet(track, out _));
            Assert.False(cache.Store(track, CreateResolved("must not overwrite")));
        }

        Assert.Equal(unknownVersion, File.ReadAllText(unknownFixture.Path));
    }

    [Fact]
    public void ClearRemovesCurrentAndLegacyFiles()
    {
        using var fixture = CacheFile.Create();
        var legacyPath = System.IO.Path.Combine(fixture.DirectoryPath, JsonResolvedLyricCache.LegacyFileName);
        var track = CreateTrack("Song", "Artist", "Album", "Player", "id", null, TimeSpan.FromMinutes(3));
        using var cache = new JsonResolvedLyricCache(fixture.Path);
        Assert.True(cache.Store(track, CreateResolved("lyrics")));
        Assert.True(File.Exists(fixture.Path));
        File.WriteAllText(legacyPath, "legacy");
        cache.Clear();
        Assert.False(File.Exists(fixture.Path));
        Assert.False(File.Exists(legacyPath));
        Assert.False(cache.TryGet(track, out _));
    }

    [Fact]
    public void LegacyBindingsMigrateByTitleAndArtistWithLastRecordWinning()
    {
        using var fixture = CacheFile.Create();
        var legacyPath = System.IO.Path.Combine(fixture.DirectoryPath, JsonResolvedLyricCache.LegacyFileName);
        var track = CreateTrack("Song", "Artist", "Album", "Player", "id", null, TimeSpan.FromMinutes(3));
        var first = CreateResolved("first");
        var second = CreateResolved("last");
        var bindings = new[]
        {
            new
            {
                trackId = "first-track",
                title = track.Title,
                artist = track.Artist,
                album = "Album One",
                sourceApp = "Player A",
                duration = TimeSpan.FromMinutes(2),
                songId = "first-song",
                providerId = first.ProviderId.Value,
                candidateId = first.CandidateId,
                acquisition = first.Acquisition,
                diagnostics = first.Diagnostics,
                content = first.Content
            },
            new
            {
                trackId = "last-track",
                title = track.Title,
                artist = track.Artist,
                album = "Album Two",
                sourceApp = "Player B",
                duration = TimeSpan.FromMinutes(4),
                songId = "last-song",
                providerId = second.ProviderId.Value,
                candidateId = second.CandidateId,
                acquisition = second.Acquisition,
                diagnostics = second.Diagnostics,
                content = second.Content
            }
        };
        File.WriteAllText(
            legacyPath,
            JsonSerializer.Serialize(new { version = 1, bindings }));

        using var cache = new JsonResolvedLyricCache(fixture.Path);
        Assert.False(cache.TryGet(track, out _));
        Assert.True(cache.TryGet(track with { Album = "Current Album", Duration = TimeSpan.FromSeconds(1) },
            LyricSourceSelection.ManualCacheContext, out var resolved));
        Assert.Equal("last", resolved!.Content.Lines[0].Text);
        Assert.Equal(LyricAcquisitionKind.DiskCache, resolved.Acquisition);
        Assert.True(File.Exists(fixture.Path));
        Assert.False(File.Exists(legacyPath));
    }

    private static TrackInfo CreateTrack(
        string title,
        string artist,
        string album,
        string sourceApp,
        string id,
        string? songId,
        TimeSpan duration) =>
        new(id, title, artist, album, sourceApp, duration, songId);

    private static ResolvedLyrics CreateResolved(string text) =>
        new(
            new ParsedLyrics(
                [new ParsedLyricLine(TimeSpan.Zero, null, text)],
                LyricTimingKind.LineTimed,
                LyricTimingProvenance.ProviderSupplied,
                LyricPayloadFormat.PlainText),
            KnownLyricProviders.QQMusic,
            "candidate-1",
            LyricAcquisitionKind.Remote,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["selectedBy"] = "test"
            });

    private sealed class CacheFile : IDisposable
    {
        private CacheFile(string directoryPath)
        {
            DirectoryPath = directoryPath;
            Path = System.IO.Path.Combine(directoryPath, JsonResolvedLyricCache.DefaultFileName);
        }

        public string DirectoryPath { get; }
        public string Path { get; }

        public static CacheFile Create()
        {
            var directory = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "TaskbarLyrics",
                "ResolvedLyricCacheTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            return new CacheFile(directory);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(DirectoryPath))
                {
                    Directory.Delete(DirectoryPath, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
