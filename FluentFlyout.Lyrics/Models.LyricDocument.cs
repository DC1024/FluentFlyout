// Copyright (c) 2026 anync
// SPDX-License-Identifier: MIT
//
// 本文件源自 TaskbarLyrics (https://github.com/ANYNC/TaskbarLyrics)
// 的 TaskbarLyrics.Core，原始许可为 MIT（见仓库根目录 LICENSE-TaskbarLyrics）。
// 本仓库整体按 GPL-3.0-or-later 分发。

using System.ComponentModel;
using System.Text.Json.Serialization;

namespace FluentFlyout.Lyrics.Models;

public sealed class LyricDocument
{
    private readonly int _bestScore;

    public LyricDocument(IEnumerable<LyricLine> lines, int bestScore = 0, bool isPureMusic = false)
        : this(lines as IReadOnlyList<LyricLine> ?? lines.ToArray(), bestScore, isPureMusic)
    {
    }

    [JsonConstructor]
    public LyricDocument(IReadOnlyList<LyricLine> lines, int bestScore = 0, bool isPureMusic = false)
    {
        Lines = lines.OrderBy(x => x.Timestamp).ToArray();
        _bestScore = bestScore;
        IsPureMusic = isPureMusic || LooksLikePureMusic(Lines);
    }

    public IReadOnlyList<LyricLine> Lines { get; }

    // 最后一条可见歌词的结束位置，仅用于滚动，不参与曲终循环判断。
    internal TimeSpan? FinalLineEnd { get; init; }

    /// <summary>
    /// Retained only so existing serialized lyric documents remain readable.
    /// The resolution pipeline does not use this value for selection.
    /// </summary>
    [Obsolete("Compatibility-only serialized field; the lyric resolution pipeline does not read it.")]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public int BestScore => _bestScore;
    public bool IsPureMusic { get; }

    private static bool LooksLikePureMusic(IReadOnlyList<LyricLine> lines)
    {
        var contentLines = lines
            .Select(line => NormalizeText(line.Text))
            .Where(text => text.Length > 0 && !IsInformationalLine(text))
            .ToList();

        return contentLines.Count == 1 &&
               contentLines[0].Contains("纯音乐", StringComparison.Ordinal);
    }

    private static string NormalizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return text
            .Trim()
            .Trim('[', ']', '【', '】', '(', ')', '（', '）', ' ', '\t');
    }

    private static bool IsInformationalLine(string text)
    {
        if (text.Contains("纯音乐", StringComparison.Ordinal))
        {
            return false;
        }

        return ContainsAny(text,
            "获取", "来源", "提供", "贡献", "上传", "制作", "校对", "翻译",
            "作词", "作曲", "编曲", "歌词", "歌詞",
            "lyric", "lyrics", "provided", "generated", "synced", "composer");
    }

    private static bool ContainsAny(string text, params string[] keywords)
    {
        foreach (var keyword in keywords)
        {
            if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
