// Copyright (c) 2026 anync
// SPDX-License-Identifier: MIT
//
// 本文件源自 TaskbarLyrics (https://github.com/ANYNC/TaskbarLyrics)
// 的 TaskbarLyrics.Core，原始许可为 MIT（见仓库根目录 LICENSE-TaskbarLyrics）。
// 本仓库整体按 GPL-3.0-or-later 分发。

using FluentFlyout.Lyrics.Abstractions;
using FluentFlyout.Lyrics.Models;
using FluentFlyout.Lyrics.Utilities;

namespace FluentFlyout.Lyrics.Services;

public sealed class LyricSyncService : IDisposable
{
    public const string SearchingText = "正在检索歌词...";
    public const string NoLyricsText = "暂未找到歌词";
    private static readonly TimeSpan StartupLineGuardPositionThreshold = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan DefaultMetadataStabilizationDelay = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan[] NetworkRetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    /// <summary>
    /// 歌词源没给曲长时，用「最后一句的时间 + 这段余量」近似曲终。
    ///
    /// <para>
    /// 取 30 秒是有意偏大：归位晚了只是第二遍开头几秒仍卡在末行，
    /// 归位早了会让歌词在歌还没唱完时跳回第一句——后者更像故障。
    /// </para>
    /// </summary>
    private static readonly TimeSpan EstimatedTailMargin = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultFinalLineDuration = TimeSpan.FromSeconds(5);

    private readonly ILyricResolutionCoordinator _coordinator;
    private readonly Func<string?, TimeSpan> _getPlayerLeadTime;
    private readonly Func<TrackInfo?, string?, TimeSpan> _getTrackLeadTime;
    private readonly TimeSpan _metadataStabilizationDelay;
    private readonly TimeProvider _timeProvider;
    private readonly Action<TimeSpan?>? _onTrackEndEstimateChanged;
    private TrackInfo? _currentTrack;
    private string? _currentTrackId;
    private LyricDocument? _currentDocument;
    private bool _currentDocumentHasTranslation;
    private string? _currentLyricSourceApp;
    private LyricAcquisitionKind _currentLyricAcquisition = LyricAcquisitionKind.Unknown;
    private TimeSpan? _resolutionElapsed;
    private DateTimeOffset? _currentLyricResolvedAtUtc;
    private LyricMatchPath _matchPath;
    private OfficialLyricFallbackReason _officialFallbackReason;
    private LyricLookupTrigger _lookupTrigger;
    private TimeSpan? _firstMatchDuration;
    private int _lookupCount;
    private int _networkRetryCount;
    private string? _requestId;
    private OfficialTrackIdentity? _officialIdentity;
    private LyricContentDiagnostics? _contentDiagnostics;
    private bool _isUpdating;
    private CancellationTokenSource? _searchCts;
    private Task? _searchTask;
    private bool _isDisposed;
    private bool _durationCorrectionConsumed;
    private int _lastEmittedLineIndex = -1;
    private int? _activeLineIndex;
    private TimeSpan? _activeLineTimestamp;
    private int _totalLines;
    private long _documentLoadedTicks;
    private TimeSpan? _lastSearchDuration;
    private TimeSpan? _currentTrackEndEstimate;

    // 偏移读写必须使用同一次采样的曲目和歌词源，不能只按显示标题判断换歌。
    public (TrackInfo Track, string Source)? CurrentOffsetTarget { get; private set; }
    public event Action? OffsetTargetChanged;

    public string? CurrentLyricSourceApp => _currentLyricSourceApp;
    public LyricAcquisitionKind CurrentLyricAcquisition => _currentLyricAcquisition;
    public LyricPlaybackDiagnostics GetDiagnostics() => new(
        _currentLyricSourceApp, _currentLyricAcquisition, _matchPath, _officialFallbackReason, _currentTrack?.Duration,
        _firstMatchDuration, _lookupTrigger, _resolutionElapsed, _currentLyricResolvedAtUtc,
        _lookupCount, _networkRetryCount, _requestId, _officialIdentity, _contentDiagnostics)
    {
        ActiveLineIndex = _activeLineIndex,
        TotalLines = _totalLines,
        ActiveLineTimestamp = _activeLineTimestamp
    };

    private void ResetLookupDetails()
    {
        _contentDiagnostics = null;
        _officialIdentity = null;
        _requestId = null;
        _networkRetryCount = 0;
    }

    private void RecordContent(ResolvedLyrics resolved)
    {
        resolved.Diagnostics.TryGetValue("queryVariant", out var variant);
        resolved.Diagnostics.TryGetValue("identityScore", out var score);
        _contentDiagnostics = new(resolved.CandidateId, resolved.Content.Format, resolved.Content.TimingKind,
            _currentDocumentHasTranslation, variant, _matchPath == LyricMatchPath.KeywordSearch ? score : null,
            resolved.Content.TimingProvenance, resolved.Content.IsPureMusic);
    }

    /// <summary>
    /// 当前歌词对应的曲目总长估计，供时间轴层判断「一遍唱完了」。
    ///
    /// <para>
    /// 优先用歌词源声明的真实时长（<see cref="ResolvedLyrics.SourceTrackDuration"/>）；
    /// 拿不到时退化为「最后一句的时间 + 尾奏余量」，再拿不到就是 <c>null</c>
    /// ——此时时间轴层退回无上限行为，即修复前的样子。
    /// </para>
    ///
    /// <para>
    /// 换歌或换会话时会被清成 <c>null</c>。装配层必须在这之后主动把新值推给
    /// 时间轴注册表；否则上一首的时长会继续生效，本地时钟会在错误的位置归零。
    /// </para>
    /// </summary>
    public TimeSpan? CurrentTrackEndEstimate => _currentTrackEndEstimate;

    /// <summary>
    /// 当前曲目已解析出的整份歌词。没有曲目、还没解析出来、或纯音乐时为 <c>null</c>。
    ///
    /// <para>
    /// 给渲染层算「整首歌的固定宽度」用：按当前行量宽度会让小组件随每句胀缩，
    /// 长句还会先开始滚动、等一秒后宽度变大时才停下，那次滚动白跑一趟。
    /// 整份文档在解析完成的那一刻就定了，歌内不再变，正好用来定宽度。
    /// </para>
    ///
    /// <para>
    /// 返回的是不可变快照（<see cref="LyricDocument.Lines"/> 构造后只读），
    /// 调用方随便遍历，不需要加锁。换歌会换成新实例，引用比较即可判断变没变。
    /// </para>
    /// </summary>
    public LyricDocument? CurrentDocument => _currentDocument;

    internal bool HasTrack => _currentTrack is not null;

    public LyricSyncService(
        ILyricResolutionCoordinator coordinator,
        Func<string?, TimeSpan>? getPlayerLeadTime = null,
        Func<TrackInfo?, string?, TimeSpan>? getTrackLeadTime = null,
        TimeSpan? metadataStabilizationDelay = null,
        TimeProvider? timeProvider = null,
        Action<TimeSpan?>? onTrackEndEstimateChanged = null)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _getPlayerLeadTime = getPlayerLeadTime ?? (_ => TimeSpan.Zero);
        _getTrackLeadTime = getTrackLeadTime ?? ((_, _) => TimeSpan.Zero);
        _metadataStabilizationDelay = metadataStabilizationDelay ?? DefaultMetadataStabilizationDelay;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _onTrackEndEstimateChanged = onTrackEndEstimateChanged;
        if (_metadataStabilizationDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(metadataStabilizationDelay),
                "Metadata stabilization delay cannot be negative.");
        }
    }

    public void Reset()
    {
        CancelPendingSearch();
        _currentTrack = null;
        _currentTrackId = null;
        _currentDocument = null;
        _currentDocumentHasTranslation = false;
        _currentLyricSourceApp = null;
        _currentLyricAcquisition = LyricAcquisitionKind.Unknown;
        _resolutionElapsed = null;
        _currentLyricResolvedAtUtc = null;
        _matchPath = LyricMatchPath.None;
        _officialFallbackReason = OfficialLyricFallbackReason.None;
        ResetLookupDetails();
        _lookupCount = 0;
        _lookupTrigger = LyricLookupTrigger.None;
        _firstMatchDuration = null;
        _lastSearchDuration = null;
        _durationCorrectionConsumed = false;
        _lastEmittedLineIndex = -1;
        _activeLineIndex = null;
        _activeLineTimestamp = null;
        _totalLines = 0;
        PublishTrackEndEstimate(null);
        ClearOffsetTarget();
    }

    public Task<LyricDisplayFrame> GetDisplayFrameAsync(PlaybackSnapshot snapshot)
    {
        if (snapshot.Track == null)
        {
            Reset();
            return Task.FromResult(new LyricDisplayFrame("", "", "", 0, -1));
        }

        var trackId = BuildStableTrackIdentity(snapshot.Track);
        if (trackId != _currentTrackId)
        {
            _currentTrack = snapshot.Track;
            _currentTrackId = trackId;
            _currentDocument = null;
            _currentDocumentHasTranslation = false;
            _currentLyricSourceApp = null;
            _currentLyricAcquisition = LyricAcquisitionKind.Searching;
            _lookupCount = 0;
            _firstMatchDuration = null;
            _lastSearchDuration = null;
            _durationCorrectionConsumed = false;
            _lastEmittedLineIndex = -1;
            PublishTrackEndEstimate(null);
            _activeLineIndex = null;
            _activeLineTimestamp = null;
            _totalLines = 0;
            StartLyricsUpdate(trackId, LyricLookupTrigger.TrackChanged);
        }
        else
        {
            _currentTrack = snapshot.Track;
            if (ShouldCorrectDuration(snapshot.Track.Duration))
            {
                _durationCorrectionConsumed = true;
                _currentDocument = null;
                _currentDocumentHasTranslation = false;
                _currentLyricSourceApp = null;
                _currentLyricAcquisition = LyricAcquisitionKind.Searching;
                _lastEmittedLineIndex = -1;
                PublishTrackEndEstimate(null);
                _activeLineIndex = null;
                _activeLineTimestamp = null;
                _totalLines = 0;
                var trigger = _lastSearchDuration == TimeSpan.Zero
                    ? LyricLookupTrigger.DurationReported : LyricLookupTrigger.DurationCorrected;
                StartLyricsUpdate(trackId, trigger);
            }
        }

        // 在帧去重之前同步。检索完成、切源、曲长更新都可能不改变显示文本。
        UpdateOffsetTarget(snapshot.Track);

        if (_currentDocument == null || _currentDocument.Lines.Count == 0)
        {
            return Task.FromResult(new LyricDisplayFrame(
                _isUpdating ? SearchingText : NoLyricsText,
                "",
                _currentTrack?.Title ?? "",
                0, -1));
        }

        // Both offsets shift the playback position; lyric timestamps stay immutable.
        var sourceLead = _getPlayerLeadTime(_currentTrack?.SourceApp);
        var trackLead = _getTrackLeadTime(_currentTrack, _currentLyricSourceApp);
        var position = snapshot.Position + sourceLead + trackLead;

        var lines = _currentDocument.Lines;
        var currentIdx = FindCurrentLineIndex(lines, position);

        // Grace period: for the first 300ms after lyrics load, SMTC position
        // is often stale or over-extrapolated (residual from the previous track).
        // Force lineIndex to 0 to avoid showing the wrong starting line.
        var msSinceLoad = Environment.TickCount64 - _documentLoadedTicks;
        if (msSinceLoad < 300 &&
            _lastEmittedLineIndex < 0 &&
            position <= StartupLineGuardPositionThreshold)
        {
            currentIdx = currentIdx < 0 ? -1 : 0;
        }

        if (currentIdx >= 0)
        {
            _lastEmittedLineIndex = currentIdx;
            _activeLineIndex = currentIdx;
            _activeLineTimestamp = lines[currentIdx].Timestamp;
        }
        else
        {
            _activeLineIndex = null;
            _activeLineTimestamp = null;
        }
        _totalLines = lines.Count;

        var displayIdx = currentIdx < 0 ? 0 : currentIdx;

        if (displayIdx == 0 && currentIdx == -1)
        {
            // If before first line, show the first line as prepared current
            var firstLine = lines[0];
            var firstText = firstLine.Text;
            var nextTxt = lines.Count > 1 ? lines[1].Text : "";

            return Task.FromResult(new LyricDisplayFrame(
                firstText,
                nextTxt,
                _currentTrack?.Title ?? "",
                0,
                0,
                _currentDocument.IsPureMusic,
                CalculateWordScanProgress(firstLine, position, firstLine.Text.Length),
                firstLine.Translation,
                lines.Count > 1 ? lines[1].Translation : null,
                _currentDocumentHasTranslation));
        }

        var currentLine = lines[displayIdx];
        var nextLine = (displayIdx + 1 < lines.Count) ? lines[displayIdx + 1] : null;

        var currentText = currentLine.Text;
        var nextText = nextLine?.Text ?? "";

        // 普通行仍按下一句起点滚动。末句没有下一句，优先使用歌词时间，
        // 其次使用播放器曲长。两者都缺失时只给滚动一个固定时长。
        var end = nextLine?.Timestamp ?? _currentDocument.FinalLineEnd ?? snapshot.Track.Duration;
        var duration = end > currentLine.Timestamp ? end - currentLine.Timestamp : TimeSpan.Zero;
        if (nextLine is null && duration <= TimeSpan.Zero)
        {
            duration = DefaultFinalLineDuration;
        }

        var progress = duration > TimeSpan.Zero && (nextLine is not null || !_currentDocument.IsPureMusic)
            ? Math.Clamp((position - currentLine.Timestamp).TotalMilliseconds / duration.TotalMilliseconds, 0, 1)
            : 0;

        return Task.FromResult(new LyricDisplayFrame(
            currentText,
            nextText,
            _currentTrack?.Title ?? "",
            progress,
            displayIdx,
            _currentDocument.IsPureMusic,
            CalculateWordScanProgress(currentLine, position, currentLine.Text.Length),
            currentLine.Translation,
            nextLine?.Translation,
            _currentDocumentHasTranslation
        ));
    }

    internal void ClearOffsetTarget()
    {
        if (CurrentOffsetTarget is null) return;

        CurrentOffsetTarget = null;
        OffsetTargetChanged?.Invoke();
    }

    private void UpdateOffsetTarget(TrackInfo track)
    {
        if (_currentLyricSourceApp is not { Length: > 0 } source)
        {
            ClearOffsetTarget();
            return;
        }

        if (CurrentOffsetTarget is { } previous &&
            previous.Track.Title == track.Title && previous.Track.Artist == track.Artist &&
            previous.Track.SourceApp == track.SourceApp && previous.Source == source &&
            TrackLyricOffsetStore.CreateDurationBucket(previous.Track.Duration) ==
            TrackLyricOffsetStore.CreateDurationBucket(track.Duration))
        {
            return;
        }

        if (!TrackLyricOffsetStore.TryCreateIdentity(track, source, out _))
        {
            ClearOffsetTarget();
            return;
        }

        CurrentOffsetTarget = (track, source);
        OffsetTargetChanged?.Invoke();
    }

    public bool TryApplyResolvedLyrics(TrackInfo track, ResolvedLyrics resolved)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(resolved);
        if (_isDisposed ||
            _currentTrackId is null ||
            !string.Equals(
                _currentTrackId,
                BuildStableTrackIdentity(track),
                StringComparison.Ordinal) ||
            resolved.Content.Lines.Count == 0)
        {
            return false;
        }

        var document = ResolvedLyricsCompatibilityProjector.ToLyricDocument(
            resolved,
            track,
            includeInformationLines: false);
        if (document.Lines.Count == 0)
        {
            return false;
        }

        CancelPendingSearch();
        _currentTrack = track;
        _currentDocument = document;
        PublishTrackEndEstimate(ResolveTrackEndEstimate(resolved));
        _currentDocumentHasTranslation = document.Lines.Any(
            line => !string.IsNullOrWhiteSpace(line.Translation));
        _currentLyricSourceApp = resolved.ProviderId.Value;
        _currentLyricAcquisition = resolved.Acquisition;
        _resolutionElapsed = null;
        _currentLyricResolvedAtUtc = _timeProvider.GetUtcNow();
        _matchPath = LyricMatchPath.ManualSelection;
        _officialFallbackReason = OfficialLyricFallbackReason.None;
        _lookupTrigger = LyricLookupTrigger.ManualSelection;
        ResetLookupDetails();
        RecordContent(resolved);
        _documentLoadedTicks = Environment.TickCount64;
        _lastEmittedLineIndex = -1;
        _lastSearchDuration = NormalizeDuration(track.Duration);
        _durationCorrectionConsumed = true;
        UpdateOffsetTarget(track);
        return true;
    }

    /// <summary>
    /// 更新曲终估计并通知订阅方。值没变时不重复通知——这个方法会被每首歌的
    /// 解析结果触发，而订阅方（时间轴注册表）在 UI 线程与帧线程之间共享。
    /// </summary>
    private void PublishTrackEndEstimate(TimeSpan? estimate)
    {
        if (_currentTrackEndEstimate == estimate)
        {
            return;
        }

        _currentTrackEndEstimate = estimate;
        _onTrackEndEstimateChanged?.Invoke(estimate);
    }

    /// <summary>
    /// 算出这份歌词对应的曲终时刻。真实时长优先，其次末行时间加尾奏余量。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 末行时间只是「最后一句开口的时刻」，真实曲终至少还要加上这一句唱完的时长
    /// 和尾奏，所以退化值必然偏短。偏短的后果是「归位偏早」：第二遍开头的
    /// 几句歌词会领先于声音。这与「永远停在最后一行」相比仍然是更好的失败模式，
    /// 而且用户可以用单曲偏移把它校回来（偏移按曲目存储，调一次永久生效）。
    /// </para>
    /// <para>
    /// 这里刻意用<b>未过滤</b>的原始行算末行：片尾制作名单常常一直排到曲终前几秒，
    /// 拿过滤后的文档会把估计提前十几秒，单曲循环第二遍就会提早归位。
    /// </para>
    /// </remarks>
    private static TimeSpan? ResolveTrackEndEstimate(ResolvedLyrics resolved)
    {
        if (resolved.SourceTrackDuration is { } duration)
        {
            return duration;
        }

        if (resolved.Content.Lines.Count > 0 &&
            resolved.Content.Lines[^1].StartTime > TimeSpan.Zero)
        {
            return resolved.Content.Lines[^1].StartTime + EstimatedTailMargin;
        }

        return null;
    }

    private void StartLyricsUpdate(string trackId, LyricLookupTrigger trigger)
    {
        CancelPendingSearch();
        _resolutionElapsed = null;
        _currentLyricResolvedAtUtc = null;
        _matchPath = LyricMatchPath.None;
        _officialFallbackReason = OfficialLyricFallbackReason.None;
        ResetLookupDetails();
        _lookupTrigger = trigger;
        _searchCts = new CancellationTokenSource();
        var cts = _searchCts;
        _isUpdating = true;
        _searchTask = UpdateLyricsAsync(trackId, cts);
    }

    private async Task UpdateLyricsAsync(string trackId, CancellationTokenSource cts)
    {
        TrackInfo? searchTrack = null;
        long? startedAt = null;
        try
        {
            await Task.Delay(_metadataStabilizationDelay, cts.Token);
            if (!ReferenceEquals(_searchCts, cts) ||
                _currentTrackId != trackId ||
                _currentTrack is not { } track)
            {
                return;
            }

            searchTrack = track;
            _lastSearchDuration = NormalizeDuration(track.Duration);
            _firstMatchDuration ??= _lastSearchDuration;
            _lookupCount++;
            startedAt = _timeProvider.GetTimestamp();
            var result = await _coordinator.ResolveWithResultAsync(track, cts.Token);
            for (var retry = 0; result.Lyrics is null &&
                result.Status == LyricResolutionStatus.TransientFailure && retry < NetworkRetryDelays.Length; retry++)
            {
                if (cts.IsCancellationRequested || !ReferenceEquals(_searchCts, cts) || _currentTrackId != trackId) return;
                var delay = NetworkRetryDelays[retry];
                Log.Diagnostic("LYRIC_RETRY", $"Track='{trackId}' Attempt='{retry + 1}' DelayMs='{delay.TotalMilliseconds}' Reason='{result.Status}'.");
                await Task.Delay(delay, _timeProvider, cts.Token);
                if (cts.IsCancellationRequested || !ReferenceEquals(_searchCts, cts) || _currentTrackId != trackId) return;
                // Use current metadata, including any duration that stabilized while waiting.
                if (_currentTrack is not { } retryTrack) return;
                _networkRetryCount++;
                track = retryTrack;
                _lastSearchDuration = NormalizeDuration(track.Duration);
                result = await _coordinator.ResolveWithResultAsync(track, cts.Token);
            }
            var resolved = result.Lyrics;
            if (resolved is null)
                Log.Diagnostic("LYRIC_RETRY", $"Track='{trackId}' State='Completed' Outcome='{result.Status}'.");

            if (cts.IsCancellationRequested || !ReferenceEquals(_searchCts, cts)) return;
            _requestId = result.RequestId;
            _officialIdentity = result.OfficialIdentity;
            _matchPath = result.Path;
            _officialFallbackReason = result.OfficialFallbackReason;
            var document = resolved is null
                ? null
                : ResolvedLyricsCompatibilityProjector.ToLyricDocument(
                    resolved,
                    track,
                    includeInformationLines: false);
            if (resolved is not null &&
                document is { Lines.Count: > 0 } &&
                ReferenceEquals(_searchCts, cts) &&
                _currentTrackId == trackId)
            {
                // A confirmed identifier or an explicit user choice takes precedence over timeline corrections.
                _durationCorrectionConsumed |= result.Path is LyricMatchPath.OfficialDirect or LyricMatchPath.RememberedSelection;
                _currentDocument = document;
                PublishTrackEndEstimate(ResolveTrackEndEstimate(resolved));
                _currentDocumentHasTranslation = document.Lines.Any(
                    line => !string.IsNullOrWhiteSpace(line.Translation));
                _currentLyricSourceApp = resolved.ProviderId.Value;
                _currentLyricAcquisition = resolved.Acquisition;
                RecordContent(resolved);
                _documentLoadedTicks = Environment.TickCount64;
                _lastEmittedLineIndex = -1;
            }
            else if (ReferenceEquals(_searchCts, cts) && _currentTrackId == trackId)
            {
                _currentLyricAcquisition = LyricAcquisitionKind.NotFound;
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // A newer track replaced this request.
        }
        catch (Exception exception)
        {
            Log.Warn($"Lyrics update failed for '{searchTrack?.Title}' - '{searchTrack?.Artist}': {exception}");
            if (!cts.IsCancellationRequested && ReferenceEquals(_searchCts, cts) && _currentTrackId == trackId)
            {
                _currentLyricAcquisition = LyricAcquisitionKind.NotFound;
            }
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts))
            {
                if (startedAt is { } timestamp)
                {
                    _resolutionElapsed = _timeProvider.GetElapsedTime(timestamp);
                    _currentLyricResolvedAtUtc = _timeProvider.GetUtcNow();
                }
                _searchCts = null;
                _isUpdating = false;
            }

            cts.Dispose();
        }
    }

    private bool ShouldCorrectDuration(TimeSpan latestDuration)
    {
        if (_durationCorrectionConsumed || _lastSearchDuration is not { } searchedDuration)
        {
            return false;
        }

        var normalizedLatestDuration = NormalizeDuration(latestDuration);
        if (normalizedLatestDuration <= TimeSpan.Zero)
        {
            return false;
        }

        return searchedDuration <= TimeSpan.Zero ||
               (normalizedLatestDuration - searchedDuration).Duration() >=
               LyricMatchingPolicy.DurationConflictThreshold;
    }

    private static TimeSpan NormalizeDuration(TimeSpan duration)
    {
        return duration < TimeSpan.Zero ? TimeSpan.Zero : duration;
    }

    public static string BuildStableTrackIdentity(TrackInfo track)
    {
        // Keep the visible-song identity stable while SMTC fills SongId and Duration.
        // A material Duration correction is handled separately and at most once.
        var app = NormalizeIdentityPart(track.SourceApp);
        var title = NormalizeIdentityPart(track.Title);
        var artist = NormalizeIdentityPart(track.Artist);
        // A literal '|' in metadata must not move the boundary between two fields.
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{app.Length}:{app}{title.Length}:{title}{artist}");
    }

    private static string NormalizeIdentityPart(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : value.Trim().ToUpperInvariant();
    }

    private static double? CalculateWordScanProgress(
        LyricLine line,
        TimeSpan position,
        int displayTextLength)
    {
        if (line.Syllables is not { Count: > 0 } syllables)
        {
            return null;
        }

        var elapsed = position - line.Timestamp;
        double scannedTextLength = 0;
        var textSearchIndex = 0;
        var hasUsableSyllable = false;
        var lastUsableSyllableEnd = TimeSpan.Zero;
        foreach (var syllable in syllables)
        {
            var syllableText = syllable.Text;
            if (string.IsNullOrEmpty(syllableText))
            {
                continue;
            }

            var syllableTextLength = syllableText.Length;

            var syllableTextIndex = line.Text.IndexOf(
                syllableText,
                textSearchIndex,
                StringComparison.Ordinal);
            if (syllableTextIndex < 0)
            {
                syllableTextIndex = Math.Min(textSearchIndex, line.Text.Length);
            }

            syllableTextLength = Math.Min(
                syllableTextLength,
                line.Text.Length - syllableTextIndex);
            if (syllableTextLength <= 0)
            {
                continue;
            }

            hasUsableSyllable = true;
            lastUsableSyllableEnd = syllable.RelativeOffset +
                (syllable.Duration > TimeSpan.Zero ? syllable.Duration : TimeSpan.Zero);

            if (elapsed <= syllable.RelativeOffset)
            {
                break;
            }

            if (syllable.Duration <= TimeSpan.Zero)
            {
                scannedTextLength = syllableTextIndex + syllableTextLength;
                textSearchIndex = syllableTextIndex + syllableTextLength;
                continue;
            }

            var syllableProgress = Math.Clamp(
                (elapsed - syllable.RelativeOffset).TotalMilliseconds /
                syllable.Duration.TotalMilliseconds,
                0,
                1);
            scannedTextLength = syllableTextIndex + (syllableTextLength * syllableProgress);
            if (syllableProgress < 1)
            {
                break;
            }

            textSearchIndex = syllableTextIndex + syllableTextLength;
        }

        if (!hasUsableSyllable)
        {
            return null;
        }

        if (scannedTextLength >= textSearchIndex &&
            textSearchIndex > 0 &&
            elapsed >= lastUsableSyllableEnd)
        {
            return 1;
        }

        return Math.Clamp(scannedTextLength / Math.Max(1, displayTextLength), 0, 1);
    }

    private static int FindCurrentLineIndex(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        var currentIdx = -1;
        TimeSpan? currentTimestamp = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var timestamp = lines[i].Timestamp;
            if (timestamp > position)
            {
                break;
            }

            if (currentTimestamp != timestamp)
            {
                currentTimestamp = timestamp;
                currentIdx = i;
            }
        }

        return currentIdx;
    }

    private void CancelPendingSearch()
    {
        var cts = _searchCts;
        _searchCts = null;
        _isUpdating = false;
        cts?.Cancel();
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        CancelPendingSearch();
        _coordinator.Dispose();
    }

}
