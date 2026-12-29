// Copyright (c) 2026 anync
// SPDX-License-Identifier: MIT
//
// 本文件源自 TaskbarLyrics (https://github.com/ANYNC/TaskbarLyrics)
// 的 TaskbarLyrics.Core，原始许可为 MIT（见仓库根目录 LICENSE-TaskbarLyrics）。
// 本仓库整体按 GPL-3.0-or-later 分发。

namespace FluentFlyout.Lyrics.Models;

public enum LyricResolutionStatus
{
    Succeeded,
    NotFound,
    TransientFailure,
    Failed,
    Unavailable
}

public sealed record OfficialTrackIdentity(string LyricId, string? NativeId, string Source);

public sealed record LyricResolutionResult(ResolvedLyrics? Lyrics, LyricResolutionStatus Status)
{
    public string? RequestId { get; init; }
    public OfficialTrackIdentity? OfficialIdentity { get; init; }
    public LyricMatchPath Path { get; init; }
    public OfficialLyricFallbackReason OfficialFallbackReason { get; init; }

    public static LyricResolutionResult FromLyrics(ResolvedLyrics? lyrics) =>
        new(lyrics, lyrics is null ? LyricResolutionStatus.NotFound : LyricResolutionStatus.Succeeded);
}

public enum LyricMatchPath
{
    None,
    OfficialDirect,
    KeywordSearch,
    LocalFile,
    SongMapping,
    RememberedSelection,
    ManualSelection
}

public enum OfficialLyricFallbackReason
{
    None,
    SourceDisabled,
    IdentifierUnavailable,
    IdentifierChanged,
    TimedOut,
    NoUsableLyrics,
    RequestFailed
}
