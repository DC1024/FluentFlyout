// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Lyrics.Probe;
using FluentFlyout.Lyrics.Services;
using Lyricify.Lyrics.Parsers;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class OnlineSourceProbeTests
{
    [Fact]
    public void ChecksBothBuiltInQqClientsWithoutRequiringTheObsoleteWebType()
    {
        var result = OnlineSourceProbe.Verify(OnlineLyricSources.Create(), typeof(QrcParser).Assembly.GetType);
        Assert.Contains("QQMusic, QQMusicV2, Kugou, Netease, LRCLIB", result);
    }

    [Theory]
    [InlineData("Lyricify.Lyrics.Providers.Web.Kugou.SearchSongResponse")]
    [InlineData("Lyricify.Lyrics.Providers.Web.Kugou.SearchLyricsResponse+Candidate")]
    [InlineData("Lyricify.Lyrics.Providers.Web.Netease.Song")]
    [InlineData("Lyricify.Lyrics.Providers.Web.LRCLIB.GetLyricResult")]
    public void ARequiredTypeMissingFromOneProviderFailsTheProbe(string missing)
    {
        var error = Assert.Throws<TypeLoadException>(() => OnlineSourceProbe.Verify(
            OnlineLyricSources.Create(), name => name == missing ? null : typeof(QrcParser).Assembly.GetType(name)));
        Assert.Contains(missing, error.Message);
    }

    [Fact]
    public void NoLoadableTypesCannotProduceASuccessfulReport()
    {
        var error = Assert.Throws<TypeLoadException>(() =>
            OnlineSourceProbe.Verify(OnlineLyricSources.Create(), _ => null));
        Assert.Contains("Kugou", error.Message);
        Assert.Contains("Netease", error.Message);
        Assert.Contains("LRCLIB", error.Message);
    }

    [Fact]
    public void MissingBuiltInAdapterFailsEvenWhenAllExternalTypesLoad()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            OnlineSourceProbe.Verify(OnlineLyricSources.Create(qqMusicV2: false), typeof(QrcParser).Assembly.GetType));
        Assert.Contains("QQMusicV2", error.Message);
    }
}
