// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Lyrics.Abstractions;
using FluentFlyout.Lyrics.Models;

namespace FluentFlyout.Lyrics.Probe;

internal static class OnlineSourceProbe
{
    // QQ Music and QQ Music V2 use their own clients. The other adapters load these
    // Lyricify types only when searching or downloading, after construction.
    private static readonly string[] RequiredTypes =
    [
        "Lyricify.Lyrics.Helpers.ProviderHelper",
        "Lyricify.Lyrics.Providers.Web.Kugou.Api",
        "Lyricify.Lyrics.Providers.Web.Kugou.SearchSongResponse",
        "Lyricify.Lyrics.Providers.Web.Kugou.SearchSongResponse+DataItem+InfoItem",
        "Lyricify.Lyrics.Providers.Web.Kugou.SearchLyricsResponse",
        "Lyricify.Lyrics.Providers.Web.Kugou.SearchLyricsResponse+Candidate",
        "Lyricify.Lyrics.Providers.Web.Netease.Api",
        "Lyricify.Lyrics.Providers.Web.Netease.SearchResult",
        "Lyricify.Lyrics.Providers.Web.Netease.Song",
        "Lyricify.Lyrics.Providers.Web.Netease.LyricResult",
        "Lyricify.Lyrics.Providers.Web.LRCLIB.Api",
        "Lyricify.Lyrics.Providers.Web.LRCLIB.SearchResultItem",
        "Lyricify.Lyrics.Providers.Web.LRCLIB.GetLyricResult",
    ];

    internal static string Verify(IEnumerable<ILyricSource> sources, Func<string, Type?> resolveType)
    {
        List<LyricProviderId> providers = [];
        foreach (var source in sources)
        {
            using var disposable = source as IDisposable;
            providers.Add(source.ProviderId);
        }

        var expected = KnownLyricProviders.OnlineTrustOrder;
        if (!providers.SequenceEqual(expected))
            throw new InvalidOperationException($"Expected [{string.Join(", ", expected)}], loaded [{string.Join(", ", providers)}]");

        var missing = RequiredTypes.Where(name => resolveType(name) is null).ToArray();
        if (missing.Length > 0)
            throw new TypeLoadException($"Missing Lyricify types: {string.Join(", ", missing)}");

        return $"adapters={providers.Count}/{expected.Count} [{string.Join(", ", providers)}], Lyricify types={RequiredTypes.Length}/{RequiredTypes.Length}";
    }
}
