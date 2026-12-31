// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Lyrics.Abstractions;

namespace FluentFlyout.Lyrics.Services;

/// <summary>Creates enabled adapters in trust order. The caller owns each returned source.</summary>
public static class OnlineLyricSources
{
    public static IEnumerable<ILyricSource> Create(
        bool qqMusic = true, bool qqMusicV2 = true, bool kugou = true, bool netease = true, bool lrcLib = true)
    {
        if (qqMusic) yield return new QqMusicLyricSource();
        if (qqMusicV2) yield return new QqMusicV2LyricSource();
        if (kugou) yield return new KugouLyricSource();
        if (netease) yield return new NeteaseLyricSource();
        if (lrcLib) yield return new LrcLibLyricSource();
    }
}
