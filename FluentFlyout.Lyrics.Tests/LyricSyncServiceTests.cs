// Copyright (c) 2026 anync
// SPDX-License-Identifier: MIT
//
// 本文件源自 TaskbarLyrics (https://github.com/ANYNC/TaskbarLyrics)
// 的 TaskbarLyrics.Core.Tests，原始许可为 MIT（见仓库根目录 LICENSE-TaskbarLyrics）。
// 本仓库整体按 GPL-3.0-or-later 分发。

using FluentFlyout.Lyrics.Abstractions;
using FluentFlyout.Lyrics.Database;
using FluentFlyout.Lyrics.Frames;
using FluentFlyout.Lyrics.Layout;
using FluentFlyout.Lyrics.Models;
using FluentFlyout.Lyrics.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class LyricSyncServiceTests
{
    /// <summary>
    /// 等待后台信号（稳定化窗口、协调器往返、重试定时器）的上限。
    /// 这些等待只负责「等后台任务起步」，不参与任何断言；信号始终不来时测试仍然会失败。
    /// 原先用 1 秒，在共享 CI runner 上会被文件扫描与杀软拖爆：master 上
    /// LocalMediaIndexTests 与本文件的用例先后在 1 秒预算内超时，因此统一放宽到 10 秒。
    /// </summary>
    private static readonly TimeSpan SignalTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task SameTitleSwitchWritesOnlyTheNewArtistEvenWhenDisplayFrameIsSuppressed()
    {
        var alice = CreateTrack("Home") with { Artist = "Alice" };
        var bob = alice with { Artist = "Bob" };
        var clock = new ManualTimeProvider();
        var current = alice;
        using var service = new LyricSyncService(
            new ImmediateCoordinator(CreateResolved("same", "Identical lyric")),
            metadataStabilizationDelay: TimeSpan.Zero);
        using var pump = new LyricFramePumpCore(
            () => new PlaybackSnapshot(true, TimeSpan.Zero, current), service, timeProvider: clock);
        using var database = new OffsetDatabase();
        using var store = database.Open();
        Assert.True((await store.SetOffsetAsync(alice, "Test", 200)).IsSaved);
        var displayed = new List<int?>();
        service.OffsetTargetChanged += () => displayed.Add(service.CurrentOffsetTarget is { } target
            ? store.GetOffsetMilliseconds(target.Track, target.Source)
            : null);

        pump.Start();
        Assert.NotNull(await pump.TickAsync());
        current = bob;
        clock.AdvanceMilliseconds(40);
        Assert.Null(await pump.TickAsync());
        Assert.Equal(new int?[] { 200, 0 }, displayed);
        var (track, source) = service.CurrentOffsetTarget!.Value;
        Assert.True((await store.SetOffsetAsync(track, source, 800)).IsSaved);

        using var reopened = database.Open();
        Assert.Equal(200, reopened.GetOffsetMilliseconds(alice, "Test"));
        Assert.Equal(800, reopened.GetOffsetMilliseconds(bob, "Test"));
        pump.Stop();
        Assert.Null(service.CurrentOffsetTarget);
        Assert.Null(displayed[^1]);
    }

    [Fact]
    public async Task AsyncResolutionRefreshesSavedOffsetOnceAndFollowsSourceAndDuration()
    {
        var coordinator = new LateFailureCoordinator();
        using var service = new LyricSyncService(coordinator, metadataStabilizationDelay: TimeSpan.Zero);
        var track = CreateTrack();
        var snapshot = new PlaybackSnapshot(true, TimeSpan.Zero, track);
        using var database = new OffsetDatabase();
        using var store = database.Open();
        Assert.True((await store.SetOffsetAsync(track, "Test", 600)).IsSaved);
        Assert.True((await store.SetOffsetAsync(track, "Other", 300)).IsSaved);
        var displayed = new List<int?>();
        service.OffsetTargetChanged += () => displayed.Add(service.CurrentOffsetTarget is { } target
            ? store.GetOffsetMilliseconds(target.Track, target.Source)
            : null);

        await service.GetDisplayFrameAsync(snapshot);
        Assert.Null(service.CurrentOffsetTarget);
        var resolved = CreateResolved("first", "Same text");
        coordinator.Result.SetResult(LyricResolutionResult.FromLyrics(resolved));
        await WaitForAcquisitionAsync(service, LyricAcquisitionKind.Remote);
        await service.GetDisplayFrameAsync(snapshot);
        await service.GetDisplayFrameAsync(snapshot);
        Assert.Equal(new int?[] { 600 }, displayed);

        var other = new ResolvedLyrics(resolved.Content, new LyricProviderId("Other"), "second",
            resolved.Acquisition, resolved.Diagnostics);
        Assert.True(service.TryApplyResolvedLyrics(track, other));
        await service.GetDisplayFrameAsync(snapshot);
        var longer = track with { Duration = track.Duration + TimeSpan.FromSeconds(8) };
        await service.GetDisplayFrameAsync(snapshot with { Track = longer });
        await service.GetDisplayFrameAsync(snapshot with { Track = null });
        Assert.Equal(new int?[] { 600, 300, 0, null }, displayed);
    }

    private sealed class OffsetDatabase : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
        private string FilePath => Path.Combine(_directory.FullName, "offsets.db");

        public TrackLyricOffsetStore Open() => new(() => new UserDataDbContext(FilePath));

        public void Dispose()
        {
            using var connection = new SqliteConnection($"Data Source={FilePath}");
            SqliteConnection.ClearPool(connection);
            _directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SessionLossCancelsAnInFlightSearch()
    {
        var coordinator = new BlockingCoordinator();
        using var service = new LyricSyncService(coordinator, metadataStabilizationDelay: TimeSpan.Zero);
        var clock = new ManualTimeProvider();
        var snapshot = new PlaybackSnapshot(true, TimeSpan.Zero, CreateTrack());
        using var pump = new LyricFramePumpCore(() => snapshot, service, timeProvider: clock);
        pump.Start();
        await pump.TickAsync();
        await coordinator.SearchStarted.Task.WaitAsync(SignalTimeout);

        snapshot = snapshot with { Track = null };
        clock.AdvanceMilliseconds(40);
        await pump.TickAsync();
        await coordinator.SearchCancelled.Task.WaitAsync(SignalTimeout);
        Assert.Equal(LyricAcquisitionKind.Unknown, service.CurrentLyricAcquisition);
    }

    [Fact]
    public async Task RetriesTransientFailureAfterTwoSecondsAndPublishesRecoveredLyrics()
    {
        var clock = new RetryTimeProvider();
        var coordinator = new SequenceCoordinator(
            new(null, LyricResolutionStatus.TransientFailure),
            LyricResolutionResult.FromLyrics(CreateResolved("recovered", "Recovered lyric")));
        using var service = new LyricSyncService(coordinator, metadataStabilizationDelay: TimeSpan.Zero, timeProvider: clock);
        var snapshot = new PlaybackSnapshot(true, TimeSpan.Zero, CreateTrack());
        Assert.Equal(LyricSyncService.SearchingText, (await service.GetDisplayFrameAsync(snapshot)).CurrentLine);
        var retry = await clock.NextTimerAsync();
        Assert.Equal(TimeSpan.FromSeconds(2), retry.Delay);
        Assert.Equal(1, coordinator.ResolveCallCount);
        retry.Fire();
        await WaitForAcquisitionAsync(service, LyricAcquisitionKind.Remote);
        Assert.Equal("Recovered lyric", (await service.GetDisplayFrameAsync(snapshot)).CurrentLine);
        Assert.Equal(2, coordinator.ResolveCallCount);
        Assert.Equal(1, service.GetDiagnostics().NetworkRetryCount);
        Assert.Equal(1, service.GetDiagnostics().LookupCount);
        Assert.False(clock.HasPendingTimer);
    }

    [Fact]
    public async Task ExhaustsTwoRetriesWithBackoffAndDoesNotRestartOnEveryTick()
    {
        var clock = new RetryTimeProvider();
        var coordinator = new SequenceCoordinator(new LyricResolutionResult(null, LyricResolutionStatus.TransientFailure));
        using var service = new LyricSyncService(coordinator, metadataStabilizationDelay: TimeSpan.Zero, timeProvider: clock);
        var snapshot = new PlaybackSnapshot(true, TimeSpan.Zero, CreateTrack());
        await service.GetDisplayFrameAsync(snapshot);
        var first = await clock.NextTimerAsync();
        Assert.Equal(TimeSpan.FromSeconds(2), first.Delay);
        first.Fire();
        var second = await clock.NextTimerAsync();
        Assert.Equal(TimeSpan.FromSeconds(5), second.Delay);
        second.Fire();
        await WaitForAcquisitionAsync(service, LyricAcquisitionKind.NotFound);
        for (var tick = 0; tick < 10; tick++)
            Assert.Equal(LyricSyncService.NoLyricsText, (await service.GetDisplayFrameAsync(snapshot)).CurrentLine);
        Assert.Equal(3, coordinator.ResolveCallCount);
        Assert.False(clock.HasPendingTimer);
    }

    [Theory]
    [InlineData(LyricResolutionStatus.NotFound)]
    [InlineData(LyricResolutionStatus.Failed)]
    [InlineData(LyricResolutionStatus.Unavailable)]
    public async Task DoesNotRetryNonTransientOutcomes(LyricResolutionStatus status)
    {
        var clock = new RetryTimeProvider();
        var coordinator = new SequenceCoordinator(new LyricResolutionResult(null, status));
        using var service = new LyricSyncService(coordinator, metadataStabilizationDelay: TimeSpan.Zero, timeProvider: clock);
        var snapshot = new PlaybackSnapshot(true, TimeSpan.Zero, CreateTrack());
        Assert.Equal(LyricSyncService.NoLyricsText, (await service.GetDisplayFrameAsync(snapshot)).CurrentLine);
        await service.GetDisplayFrameAsync(snapshot);
        Assert.Equal(1, coordinator.ResolveCallCount);
        Assert.False(clock.HasPendingTimer);
    }

    [Fact]
    public async Task StopsRetryingWhenTheNextAttemptFindsNoCandidates()
    {
        var clock = new RetryTimeProvider();
        var coordinator = new SequenceCoordinator(new(null, LyricResolutionStatus.TransientFailure), new(null, LyricResolutionStatus.NotFound));
        using var service = new LyricSyncService(coordinator, metadataStabilizationDelay: TimeSpan.Zero, timeProvider: clock);
        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, CreateTrack()));
        (await clock.NextTimerAsync()).Fire();
        await WaitForAcquisitionAsync(service, LyricAcquisitionKind.NotFound);
        Assert.Equal(2, coordinator.ResolveCallCount);
        Assert.False(clock.HasPendingTimer);
    }

    [Theory]
    [InlineData("track-change")]
    [InlineData("no-track")]
    [InlineData("reset")]
    [InlineData("manual-selection")]
    [InlineData("dispose")]
    public async Task PendingRetryIsCanceledWhenItNoLongerOwnsTheTrack(string action)
    {
        var clock = new RetryTimeProvider();
        var coordinator = new SequenceCoordinator(
            new(null, LyricResolutionStatus.TransientFailure),
            LyricResolutionResult.FromLyrics(CreateResolved("new", "New lyric")));
        using var service = new LyricSyncService(coordinator, metadataStabilizationDelay: TimeSpan.Zero, timeProvider: clock);
        var track = CreateTrack();
        var snapshot = new PlaybackSnapshot(true, TimeSpan.Zero, track);
        await service.GetDisplayFrameAsync(snapshot);
        var retry = await clock.NextTimerAsync();
        switch (action)
        {
            case "track-change":
                Assert.Equal("New lyric", (await service.GetDisplayFrameAsync(snapshot with { Track = CreateTrack("Next song") })).CurrentLine);
                break;
            case "no-track":
                await service.GetDisplayFrameAsync(snapshot with { Track = null });
                break;
            case "reset":
                service.Reset();
                Assert.Equal(default, service.GetDiagnostics());
                break;
            case "manual-selection":
                Assert.True(service.TryApplyResolvedLyrics(track, CreateResolved("manual", "Manual lyric")));
                break;
            default:
                service.Dispose();
                break;
        }
        Assert.True(retry.IsDisposed);
        retry.Fire();
        await Task.Yield();
        Assert.Equal(action == "track-change" ? 2 : 1, coordinator.ResolveCallCount);
        if (action == "manual-selection")
            Assert.Equal("Manual lyric", (await service.GetDisplayFrameAsync(snapshot)).CurrentLine);
        if (action == "reset")
        {
            Assert.Equal("New lyric", (await service.GetDisplayFrameAsync(snapshot)).CurrentLine);
            Assert.Equal(2, coordinator.ResolveCallCount);
        }
    }

    private static async Task WaitForAcquisitionAsync(LyricSyncService service, LyricAcquisitionKind acquisition)
    {
        for (var attempt = 0; attempt < 100 && service.CurrentLyricAcquisition != acquisition; attempt++)
            await Task.Delay(5);
        Assert.Equal(acquisition, service.CurrentLyricAcquisition);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateNetworkFailureCannotReplaceManuallySelectedLyricsOrScheduleARetry(bool throws)
    {
        var clock = new RetryTimeProvider();
        var coordinator = new LateFailureCoordinator();
        using var service = new LyricSyncService(coordinator, metadataStabilizationDelay: TimeSpan.Zero, timeProvider: clock);
        var track = CreateTrack();
        var snapshot = new PlaybackSnapshot(true, TimeSpan.Zero, track);
        await service.GetDisplayFrameAsync(snapshot);
        Assert.True(service.TryApplyResolvedLyrics(track, CreateResolved("manual", "Manual lyric")));
        if (throws) coordinator.Result.SetException(new System.Net.Http.HttpRequestException("late failure"));
        else coordinator.Result.SetResult(new(null, LyricResolutionStatus.TransientFailure));
        await Task.Delay(20);
        Assert.Equal(LyricAcquisitionKind.Remote, service.CurrentLyricAcquisition);
        Assert.Equal("Manual lyric", (await service.GetDisplayFrameAsync(snapshot)).CurrentLine);
        Assert.False(clock.HasPendingTimer);
    }

    // ── 曲终估计：给「不报时间轴」的播放器提供归位依据 ────────────────────

    /// <summary>
    /// 歌词源声明了曲长时，必须原样推给时间轴层。
    ///
    /// 网易云的 SMTC <c>EndTime</c> 恒为 0，QQ 音乐搜索结果的 <c>interval</c>
    /// 是整条链路上唯一可信的曲长来源；丢了它，本地时钟就没有上限，
    /// 单曲循环第二遍起歌词永久卡在最后一行。
    /// </summary>
    [Fact]
    public async Task TryApplyResolvedLyrics_PublishesSourceTrackDuration()
    {
        var published = new List<TimeSpan?>();
        using var service = new LyricSyncService(
            new LateFailureCoordinator(),
            metadataStabilizationDelay: TimeSpan.Zero,
            onTrackEndEstimateChanged: published.Add);
        var track = CreateTrack();
        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, track));

        Assert.True(service.TryApplyResolvedLyrics(
            track,
            CreateResolvedWithEnd(TimeSpan.FromSeconds(243))));

        Assert.Equal(TimeSpan.FromSeconds(243), service.CurrentTrackEndEstimate);
        Assert.Equal(TimeSpan.FromSeconds(243), Assert.Single(published));
    }

    /// <summary>
    /// 歌词源没给曲长（本地 .lrc）时退化为「末行 + 尾奏余量」。
    ///
    /// 退化值必然偏短，所以余量取 30 秒：归位晚了只是第二遍开头几秒仍卡在末行，
    /// 归位早了会让歌词在歌还没唱完时跳回第一句，后者更像故障。
    /// </summary>
    [Fact]
    public async Task TryApplyResolvedLyrics_FallsBackToLastLinePlusTailMargin()
    {
        using var service = new LyricSyncService(
            new LateFailureCoordinator(),
            metadataStabilizationDelay: TimeSpan.Zero);
        var track = CreateTrack();
        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, track));

        // 末行 220 秒，无源时长。
        Assert.True(service.TryApplyResolvedLyrics(
            track,
            CreateResolvedWithEnd(sourceTrackDuration: null, lastLineSeconds: 220)));

        Assert.Equal(TimeSpan.FromSeconds(250), service.CurrentTrackEndEstimate);
    }

    /// <summary>
    /// 曲终估计必须用**未过滤**的原始行来算。
    ///
    /// 片尾制作名单常常一直排到曲终前几秒，而它在显示前会被剔除。若拿过滤后的文档
    /// 取末行，估计会从 4:02.9 退到 3:49.9——单曲循环第二遍就会提前归位，
    /// 表现为「歌还没放完，歌词已经跳回第一句」。
    /// </summary>
    [Fact]
    public async Task TryApplyResolvedLyrics_EstimatesTrackEndFromUnfilteredLines()
    {
        using var service = new LyricSyncService(
            new LateFailureCoordinator(),
            metadataStabilizationDelay: TimeSpan.Zero);
        var track = CreateTrack(title: "烧");
        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, track));

        var resolved = new ResolvedLyrics(
            new ParsedLyrics(
                [
                    new ParsedLyricLine(TimeSpan.Zero, null, "烧 - 林忆莲"),
                    new ParsedLyricLine(TimeSpan.FromSeconds(220), null, "怨也要烧"),
                    new ParsedLyricLine(
                        TimeSpan.FromSeconds(242),
                        null,
                        "母带后期工作室 Mastering Studio：全区通行录音室 All Access Studio")
                ],
                LyricTimingKind.LineTimed,
                LyricTimingProvenance.ProviderSupplied,
                LyricPayloadFormat.Lrc),
            new LyricProviderId("Test"),
            "timed-candidate",
            LyricAcquisitionKind.Remote,
            new Dictionary<string, string>(),
            sourceTrackDuration: null);

        Assert.True(service.TryApplyResolvedLyrics(track, resolved));

        // 220 秒是最后一句真歌词，但曲终要按 242 秒那行元信息推。
        Assert.Equal(TimeSpan.FromSeconds(272), service.CurrentTrackEndEstimate);
    }

    /// <summary>
    /// 换歌必须把旧曲长清掉并通知出去。否则新歌会沿用上一首的长度，
    /// 在错误的位置归零——表现为「歌词突然跳回第一句」。
    /// </summary>
    [Fact]
    public async Task GetDisplayFrameAsync_ClearsTrackEndEstimateOnTrackChange()
    {
        var published = new List<TimeSpan?>();
        using var service = new LyricSyncService(
            new LateFailureCoordinator(),
            metadataStabilizationDelay: TimeSpan.Zero,
            onTrackEndEstimateChanged: published.Add);
        var track = CreateTrack();
        var snapshot = new PlaybackSnapshot(true, TimeSpan.Zero, track);
        await service.GetDisplayFrameAsync(snapshot);
        Assert.True(service.TryApplyResolvedLyrics(
            track,
            CreateResolvedWithEnd(TimeSpan.FromSeconds(243))));

        await service.GetDisplayFrameAsync(snapshot with { Track = CreateTrack("Next song") });

        Assert.Null(service.CurrentTrackEndEstimate);
        Assert.False(published[^1].HasValue);
    }

    private static ResolvedLyrics CreateResolvedWithEnd(
        TimeSpan? sourceTrackDuration,
        double lastLineSeconds = 220) =>
        new(
            new ParsedLyrics(
                [
                    new ParsedLyricLine(TimeSpan.FromSeconds(10), null, "first"),
                    new ParsedLyricLine(TimeSpan.FromSeconds(lastLineSeconds), null, "last")
                ],
                LyricTimingKind.LineTimed,
                LyricTimingProvenance.ProviderSupplied,
                LyricPayloadFormat.Lrc),
            new LyricProviderId("Test"),
            "timed-candidate",
            LyricAcquisitionKind.Remote,
            new Dictionary<string, string>(),
            sourceTrackDuration);

    private sealed class LateFailureCoordinator : ILyricResolutionCoordinator
    {
        public TaskCompletionSource<LyricResolutionResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<LyricResolutionResult> ResolveWithResultAsync(TrackInfo track, CancellationToken cancellationToken = default) => Result.Task;
        public async Task<ResolvedLyrics?> ResolveAsync(TrackInfo track, CancellationToken cancellationToken = default) =>
            (await ResolveWithResultAsync(track, cancellationToken)).Lyrics;
        public void Dispose() { }
    }

    private sealed class SequenceCoordinator(params LyricResolutionResult[] results) : ILyricResolutionCoordinator
    {
        public int ResolveCallCount { get; private set; }
        public Task<LyricResolutionResult> ResolveWithResultAsync(TrackInfo track, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = Math.Min(ResolveCallCount++, results.Length - 1);
            return Task.FromResult(results[index]);
        }
        public async Task<ResolvedLyrics?> ResolveAsync(TrackInfo track, CancellationToken cancellationToken = default) =>
            (await ResolveWithResultAsync(track, cancellationToken)).Lyrics;
        public void Dispose() { }
    }

    private sealed class RetryTimeProvider : TimeProvider
    {
        private readonly System.Threading.Channels.Channel<RetryTimer> _timers =
            global::System.Threading.Channels.Channel.CreateUnbounded<RetryTimer>();
        public bool HasPendingTimer => _timers.Reader.TryPeek(out _);
        public async Task<RetryTimer> NextTimerAsync() =>
            await _timers.Reader.ReadAsync().AsTask().WaitAsync(SignalTimeout);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new RetryTimer(callback, state, dueTime);
            _timers.Writer.TryWrite(timer);
            return timer;
        }
    }

    private sealed class RetryTimer(TimerCallback callback, object? state, TimeSpan delay) : ITimer
    {
        public TimeSpan Delay { get; } = delay;
        public bool IsDisposed { get; private set; }
        public void Fire() { if (!IsDisposed) callback(state); }
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
        public void Dispose() => IsDisposed = true;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    [Fact]
    public async Task FinalLineScrollUsesSourceDurationAndFollowsPauseAndSeek()
    {
        var resolved = CreateResolvedWithEnd(TimeSpan.FromSeconds(180), lastLineSeconds: 170);
        using var service = new LyricSyncService(new ImmediateCoordinator(resolved),
            metadataStabilizationDelay: TimeSpan.Zero);
        var snapshot = new PlaybackSnapshot(true, TimeSpan.FromSeconds(175), CreateTrack());

        var frame = await service.GetDisplayFrameAsync(snapshot);
        Assert.Equal(1, frame.CurrentLineIndex);
        Assert.Equal(0.5, frame.LineProgress);
        var scroll = ScrollGeometry.Create(frame.LineProgress, 400, 150, 0);
        Assert.True(scroll.NeedsScroll);
        Assert.Equal(-scroll.ScrollDistance / 2, scroll.OffsetX);
        Assert.False(ScrollGeometry.Create(frame.LineProgress, 100, 150, 0).NeedsScroll);
        Assert.Equal(frame, await service.GetDisplayFrameAsync(snapshot with { IsPlaying = false }));
        Assert.Equal(0, (await service.GetDisplayFrameAsync(snapshot with { Position = TimeSpan.FromSeconds(170) })).LineProgress);
        Assert.Equal(1, (await service.GetDisplayFrameAsync(snapshot with { Position = TimeSpan.FromSeconds(181) })).LineProgress);
    }

    [Theory]
    [InlineData(14, 12, 30, 0.25)] // 行结束时间优先
    [InlineData(0, 12, 30, 0.5)]  // 末音节
    [InlineData(0, 0, 20, 0.1)]   // 播放器曲长
    [InlineData(0, 0, 0, 0.2)]    // 未知曲长
    [InlineData(10, 0, 8, 0.2)]   // 零长度行与无效曲长
    public async Task SingleLineScrollUsesBestAvailableTiming(int end, int wordEnd, int duration, double expected)
    {
        var start = TimeSpan.FromSeconds(10);
        var line = new ParsedLyricLine(start, end > 0 ? TimeSpan.FromSeconds(end) : null, "Only line",
            segments: wordEnd > 0 ? [new ParsedLyricSegment(start, TimeSpan.FromSeconds(wordEnd), "Only line")] : null);
        using var service = new LyricSyncService(new ImmediateCoordinator(CreateResolved("one", line)),
            metadataStabilizationDelay: TimeSpan.Zero);
        var track = CreateTrack(duration: TimeSpan.FromSeconds(duration));
        var frame = await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.FromSeconds(11), track));
        Assert.Equal(expected, frame.LineProgress, 6);
    }

    [Fact]
    public async Task GetDisplayFrameAsyncAppliesPlayerAndTrackOffsetsBeforeSelectingTheLine()
    {
        var coordinator = new ImmediateCoordinator(CreateResolved(
            "offsets",
            new ParsedLyricLine(TimeSpan.Zero, null, "Intro"),
            new ParsedLyricLine(TimeSpan.FromSeconds(10), null, "Verse", "主歌"),
            new ParsedLyricLine(TimeSpan.FromSeconds(20), null, "Outro")));
        using var service = new LyricSyncService(
            coordinator,
            getPlayerLeadTime: _ => TimeSpan.FromMilliseconds(500),
            getTrackLeadTime: (_, _) => TimeSpan.FromMilliseconds(500),
            metadataStabilizationDelay: TimeSpan.Zero);
        var snapshot = new PlaybackSnapshot(
            IsPlaying: true,
            Position: TimeSpan.FromSeconds(9),
            Track: CreateTrack());

        var frame = await service.GetDisplayFrameAsync(snapshot);

        Assert.Equal("Verse", frame.CurrentLine);
        Assert.Equal("主歌", frame.CurrentTranslation);
        Assert.Equal("Outro", frame.NextLine);
        Assert.Null(frame.NextTranslation);
        Assert.True(frame.HasTrackTranslation);
        Assert.Equal(1, frame.CurrentLineIndex);
        Assert.Equal(0, frame.LineProgress);
        Assert.Equal(1, coordinator.ResolveCallCount);
    }

    [Fact]
    public async Task GetDisplayFrameAsyncUsesOneResolvedResultAndExcludesInformationLines()
    {
        // 第三行刻意用普通歌词：像 "Composer: The Band" 这种带制作标签的写法
        // 现在会被信息行判据一起剔掉，用它当「普通歌词」会掩盖真正要验的东西。
        var coordinator = new ImmediateCoordinator(CreateResolved(
            "information-filter",
            new ParsedLyricLine(TimeSpan.Zero, null, "Opening"),
            new ParsedLyricLine(
                TimeSpan.FromSeconds(5),
                null,
                "Lyrics provided by Example",
                isInformationLine: true),
            new ParsedLyricLine(TimeSpan.FromSeconds(10), null, "Second verse")));
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.Zero);
        var snapshot = new PlaybackSnapshot(true, TimeSpan.FromSeconds(10), CreateTrack());

        var frame = await service.GetDisplayFrameAsync(snapshot);

        Assert.Equal("Second verse", frame.CurrentLine);
        Assert.Equal(1, frame.CurrentLineIndex);
        Assert.NotEqual("Lyrics provided by Example", frame.CurrentLine);
        Assert.NotEqual("Lyrics provided by Example", frame.NextLine);
        Assert.Equal(1, coordinator.ResolveCallCount);
    }

    [Fact]
    public async Task GetDisplayFrameAsyncCalculatesContinuousWordScanProgressAndRecalculatesAfterSeek()
    {
        var coordinator = new ImmediateCoordinator(CreateResolved(
            "word-scan",
            new ParsedLyricLine(
                TimeSpan.Zero,
                TimeSpan.FromSeconds(3),
                "Hi there",
                segments:
                [
                    new ParsedLyricSegment(TimeSpan.Zero, TimeSpan.FromSeconds(1), "Hi"),
                    new ParsedLyricSegment(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), "there")
                ])));
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.Zero);
        var track = CreateTrack();

        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, track));
        await coordinator.SearchStarted.Task.WaitAsync(SignalTimeout);
        await WaitForAcquisitionAsync(service, LyricAcquisitionKind.Remote);

        var firstSegmentHalf = await service.GetDisplayFrameAsync(
            new PlaybackSnapshot(true, TimeSpan.FromMilliseconds(500), track));
        var secondSegmentHalf = await service.GetDisplayFrameAsync(
            new PlaybackSnapshot(true, TimeSpan.FromSeconds(2), track));
        var seekBack = await service.GetDisplayFrameAsync(
            new PlaybackSnapshot(false, TimeSpan.FromMilliseconds(250), track));
        var completed = await service.GetDisplayFrameAsync(
            new PlaybackSnapshot(true, TimeSpan.FromSeconds(3), track));

        Assert.Equal(1d / 8d, firstSegmentHalf.WordScanProgress!.Value, precision: 6);
        Assert.Equal(5.5d / 8d, secondSegmentHalf.WordScanProgress!.Value, precision: 6);
        Assert.Equal(0.5d / 8d, seekBack.WordScanProgress!.Value, precision: 6);
        Assert.Equal(1d, completed.WordScanProgress!.Value);
    }

    [Fact]
    public async Task GetDisplayFrameAsyncLimitsWordScanProgressToOriginalTextWhenTranslationIsShown()
    {
        var coordinator = new ImmediateCoordinator(CreateResolved(
            "word-scan-translation",
            new ParsedLyricLine(
                TimeSpan.Zero,
                TimeSpan.FromSeconds(1),
                "Hi",
                translation: "TR",
                segments: [new ParsedLyricSegment(TimeSpan.Zero, TimeSpan.FromSeconds(1), "Hi")])));
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.Zero);
        var track = CreateTrack();

        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, track));
        await coordinator.SearchStarted.Task.WaitAsync(SignalTimeout);
        await WaitForAcquisitionAsync(service, LyricAcquisitionKind.Remote);

        var half = await service.GetDisplayFrameAsync(
            new PlaybackSnapshot(true, TimeSpan.FromMilliseconds(500), track));
        var completed = await service.GetDisplayFrameAsync(
            new PlaybackSnapshot(true, TimeSpan.FromSeconds(1), track));

        Assert.Equal("Hi", half.CurrentLine);
        Assert.Equal("TR", half.CurrentTranslation);
        Assert.Equal(1d / 2d, half.WordScanProgress!.Value, precision: 6);
        Assert.True(half.HasTrackTranslation);
        Assert.Equal("TR", completed.CurrentTranslation);
        Assert.Equal(1d, completed.WordScanProgress!.Value);
    }

    [Fact]
    public async Task GetDisplayFrameAsyncReturnsStructuredTranslationsAndStableTrackMarker()
    {
        var coordinator = new ImmediateCoordinator(CreateResolved(
            "translation-structure",
            new ParsedLyricLine(TimeSpan.Zero, null, "One", translation: "一"),
            new ParsedLyricLine(TimeSpan.FromSeconds(10), null, "Two"),
            new ParsedLyricLine(TimeSpan.FromSeconds(20), null, "Three", translation: "三")));
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.Zero);
        var track = CreateTrack();

        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, track));
        await coordinator.SearchStarted.Task.WaitAsync(SignalTimeout);
        await WaitForAcquisitionAsync(service, LyricAcquisitionKind.Remote);

        var first = await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, track));
        var middle = await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.FromSeconds(10), track));
        var last = await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.FromSeconds(20), track));

        Assert.Equal("一", first.CurrentTranslation);
        Assert.Null(first.NextTranslation);
        Assert.True(first.HasTrackTranslation);
        Assert.Null(middle.CurrentTranslation);
        Assert.Equal("三", middle.NextTranslation);
        Assert.True(middle.HasTrackTranslation);
        Assert.Equal("三", last.CurrentTranslation);
        Assert.Null(last.NextTranslation);
        Assert.True(last.HasTrackTranslation);
    }

    [Fact]
    public async Task GetDisplayFrameAsyncLeavesWordScanProgressNullWithoutSyllableData()
    {
        var coordinator = new ImmediateCoordinator(CreateResolved(
            "word-scan-empty",
            new ParsedLyricLine(TimeSpan.Zero, TimeSpan.FromSeconds(1), "Line without segments")));
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.Zero);
        var track = CreateTrack();

        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, track));
        await coordinator.SearchStarted.Task.WaitAsync(SignalTimeout);
        await WaitForAcquisitionAsync(service, LyricAcquisitionKind.Remote);

        var frame = await service.GetDisplayFrameAsync(
            new PlaybackSnapshot(true, TimeSpan.FromMilliseconds(500), track));

        Assert.Null(frame.WordScanProgress);
    }

    [Fact]
    public async Task GetDisplayFrameAsyncUsesCorrectedDurationAfterMetadataStabilizationWindow()
    {
        var coordinator = new ImmediateCoordinator(CreateResolved("stabilized", "Stabilized lyric"));
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.FromMilliseconds(50));
        var inheritedTrack = CreateTrack(duration: TimeSpan.FromSeconds(242));
        var correctedTrack = inheritedTrack with { Duration = TimeSpan.FromSeconds(389) };

        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, inheritedTrack));
        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, correctedTrack));
        await coordinator.SearchStarted.Task.WaitAsync(SignalTimeout);
        await WaitForAcquisitionAsync(service, LyricAcquisitionKind.Remote);

        Assert.Equal(1, coordinator.ResolveCallCount);
        Assert.Equal(TimeSpan.FromSeconds(389), Assert.Single(coordinator.SearchDurations));
    }

    [Fact]
    public async Task GetDisplayFrameAsyncCorrectsMaterialDurationChangeOnceAndIgnoresCanceledLateResult()
    {
        var coordinator = new DurationCorrectionCoordinator();
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.Zero);
        var inheritedTrack = CreateTrack(duration: TimeSpan.FromSeconds(242));
        var correctedTrack = inheritedTrack with { Duration = TimeSpan.FromSeconds(389) };
        var inheritedSnapshot = new PlaybackSnapshot(true, TimeSpan.Zero, inheritedTrack);
        var correctedSnapshot = new PlaybackSnapshot(true, TimeSpan.Zero, correctedTrack);

        await service.GetDisplayFrameAsync(inheritedSnapshot);
        await coordinator.FirstSearchStarted.Task.WaitAsync(SignalTimeout);

        await service.GetDisplayFrameAsync(correctedSnapshot);
        await coordinator.FirstSearchCanceled.Task.WaitAsync(SignalTimeout);
        await coordinator.SecondSearchStarted.Task.WaitAsync(SignalTimeout);

        coordinator.CompleteSecond(CreateResolved("corrected", "Corrected lyric"));
        await coordinator.SecondSearchReturned.Task.WaitAsync(SignalTimeout);
        await WaitForAcquisitionAsync(service, LyricAcquisitionKind.Remote);
        var correctedFrame = await service.GetDisplayFrameAsync(correctedSnapshot);

        Assert.Equal("Corrected lyric", correctedFrame.CurrentLine);
        Assert.Equal(2, coordinator.ResolveCallCount);
        Assert.Equal(
            [TimeSpan.FromSeconds(242), TimeSpan.FromSeconds(389)],
            coordinator.SearchDurations);

        coordinator.CompleteFirst(CreateResolved("stale", "Stale lyric"));
        await coordinator.FirstSearchReturned.Task.WaitAsync(SignalTimeout);
        await Task.Delay(20);
        var latestFrame = await service.GetDisplayFrameAsync(correctedSnapshot);

        Assert.Equal("Corrected lyric", latestFrame.CurrentLine);
        Assert.Equal(2, coordinator.ResolveCallCount);
    }

    [Fact]
    public async Task GetDisplayFrameAsyncDoesNotRepeatSearchForMinorDurationChanges()
    {
        var coordinator = new ImmediateCoordinator(CreateResolved("duration-stable", "Stable lyric"));
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.Zero);
        var initialTrack = CreateTrack(duration: TimeSpan.FromSeconds(242));

        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, initialTrack));
        await service.GetDisplayFrameAsync(new PlaybackSnapshot(
            true,
            TimeSpan.Zero,
            initialTrack with { Duration = TimeSpan.FromSeconds(250) }));
        Assert.Equal(1, coordinator.ResolveCallCount);

        await service.GetDisplayFrameAsync(new PlaybackSnapshot(
            true,
            TimeSpan.Zero,
            initialTrack with { Duration = TimeSpan.FromSeconds(389) }));
        Assert.Equal(2, coordinator.ResolveCallCount);

        await service.GetDisplayFrameAsync(new PlaybackSnapshot(
            true,
            TimeSpan.Zero,
            initialTrack with { Duration = TimeSpan.FromSeconds(420) }));
        Assert.Equal(2, coordinator.ResolveCallCount);
    }

    [Fact]
    public async Task LateDurationDoesNotReplaceRememberedSelection()
    {
        var coordinator = new SequenceCoordinator(
            LyricResolutionResult.FromLyrics(CreateResolved("saved", "Saved lyric")) with { Path = LyricMatchPath.RememberedSelection },
            LyricResolutionResult.FromLyrics(CreateResolved("automatic", "Automatic lyric")));
        using var service = new LyricSyncService(coordinator, metadataStabilizationDelay: TimeSpan.Zero);
        var track = CreateTrack(duration: TimeSpan.Zero);
        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, track));

        var corrected = await service.GetDisplayFrameAsync(
            new PlaybackSnapshot(true, TimeSpan.Zero, track with { Duration = TimeSpan.FromSeconds(389) }));

        Assert.Equal("Saved lyric", corrected.CurrentLine);
        Assert.Equal(LyricMatchPath.RememberedSelection, service.GetDiagnostics().MatchPath);
        Assert.Equal(1, coordinator.ResolveCallCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(242)]
    public async Task GetDisplayFrameAsyncKeepsOfficialLyricsWhenDurationIsCorrected(int initialSeconds)
    {
        var coordinator = new SequenceCoordinator(
            LyricResolutionResult.FromLyrics(CreateResolved("official", "Official lyric")) with { Path = LyricMatchPath.OfficialDirect },
            LyricResolutionResult.FromLyrics(CreateResolved("keyword", "Keyword lyric")) with
            {
                Path = LyricMatchPath.KeywordSearch,
                OfficialFallbackReason = OfficialLyricFallbackReason.IdentifierUnavailable
            });
        using var service = new LyricSyncService(coordinator, metadataStabilizationDelay: TimeSpan.Zero);
        var initialTrack = CreateTrack(duration: TimeSpan.FromSeconds(initialSeconds)) with { SourceApp = "QQMusic" };

        var first = await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, initialTrack));
        var corrected = await service.GetDisplayFrameAsync(new PlaybackSnapshot(
            true, TimeSpan.Zero, initialTrack with { Duration = TimeSpan.FromSeconds(389) }));

        Assert.Equal("Official lyric", first.CurrentLine);
        Assert.Equal(first, corrected);
        Assert.Equal(1, coordinator.ResolveCallCount);
        Assert.Equal(LyricAcquisitionKind.Remote, service.CurrentLyricAcquisition);
        var official = service.GetDiagnostics();
        Assert.Equal(LyricMatchPath.OfficialDirect, official.MatchPath);
        Assert.Equal(1, official.LookupCount);
        Assert.Equal("official", official.Content?.CandidateId);
        Assert.Equal(LyricTimingKind.LineTimed, official.Content?.Timing);
        Assert.Equal(LyricTimingProvenance.ProviderSupplied, official.Content?.TimingProvenance);
        Assert.False(official.Content?.IsPureMusic);
        Assert.Null(official.Content?.IdentityScore);
        Assert.Equal(0, official.ActiveLineIndex);
        Assert.Equal(1, official.TotalLines);
        Assert.Equal(TimeSpan.Zero, official.ActiveLineTimestamp);
        Assert.Equal(LyricLookupTrigger.TrackChanged, official.Trigger);
        Assert.Equal(TimeSpan.FromSeconds(initialSeconds), official.FirstMatchDuration);
        Assert.Equal(TimeSpan.FromSeconds(389), official.CurrentDuration);

        var nextTrack = initialTrack with { Title = "Next song" };
        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, nextTrack));
        await service.GetDisplayFrameAsync(new PlaybackSnapshot(
            true, TimeSpan.Zero, nextTrack with { Duration = TimeSpan.FromSeconds(389) }));
        Assert.Equal(3, coordinator.ResolveCallCount);
        var keyword = service.GetDiagnostics();
        Assert.Equal(LyricMatchPath.KeywordSearch, keyword.MatchPath);
        Assert.Equal(2, keyword.LookupCount);
        Assert.Equal(OfficialLyricFallbackReason.IdentifierUnavailable, keyword.OfficialFallbackReason);
        Assert.Equal(initialSeconds == 0 ? LyricLookupTrigger.DurationReported : LyricLookupTrigger.DurationCorrected, keyword.Trigger);
        Assert.Equal(TimeSpan.FromSeconds(initialSeconds), keyword.FirstMatchDuration);
        Assert.NotNull(keyword.ResolutionElapsed);

        service.Reset();
        Assert.Equal(default, service.GetDiagnostics());
    }

    [Fact]
    public async Task GetDisplayFrameAsyncWhenPreviousSearchCompletesLateKeepsNewerTrackLyrics()
    {
        var coordinator = new OutOfOrderCoordinator();
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.Zero);
        var firstSnapshot = new PlaybackSnapshot(true, TimeSpan.Zero, CreateTrack("First track"));
        var secondSnapshot = new PlaybackSnapshot(true, TimeSpan.Zero, CreateTrack("Second track"));

        await service.GetDisplayFrameAsync(firstSnapshot);
        await coordinator.FirstSearchStarted.Task.WaitAsync(SignalTimeout);

        var secondFrame = await service.GetDisplayFrameAsync(secondSnapshot);
        Assert.Equal("Second lyric", secondFrame.CurrentLine);

        coordinator.CompleteFirstSearch();
        await coordinator.FirstSearchReturned.Task.WaitAsync(SignalTimeout);
        await Task.Delay(20);

        var latestFrame = await service.GetDisplayFrameAsync(secondSnapshot);
        Assert.True(coordinator.FirstRequestWasCanceled);
        Assert.Equal("Second lyric", latestFrame.CurrentLine);
    }

    [Fact]
    public async Task TryApplyResolvedLyricsForSameTrackCancelsSearchAndPublishesCandidate()
    {
        var coordinator = new BlockingCoordinator();
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.Zero);
        var track = CreateTrack();

        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, track));
        await coordinator.SearchStarted.Task.WaitAsync(SignalTimeout);

        var applied = service.TryApplyResolvedLyrics(track, CreateResolved("manual", "Manual lyric"));

        Assert.True(applied);
        await coordinator.SearchCancelled.Task.WaitAsync(SignalTimeout);
        var frame = await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, track));
        Assert.Equal("Manual lyric", frame.CurrentLine);
    }

    [Fact]
    public async Task TryApplyResolvedLyricsRejectsDifferentTrack()
    {
        var coordinator = new BlockingCoordinator();
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.Zero);
        var track = CreateTrack();

        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, track));
        await coordinator.SearchStarted.Task.WaitAsync(SignalTimeout);

        var applied = service.TryApplyResolvedLyrics(
            track with { Title = "A different song" },
            CreateResolved("manual", "Manual lyric"));

        Assert.False(applied);
        Assert.False(coordinator.SearchCancelled.Task.IsCompleted);
    }

    [Fact]
    public async Task TryApplyResolvedLyricsIgnoresLaterDurationCorrectionForTheSameTrack()
    {
        var coordinator = new ImmediateCoordinator(CreateResolved("automatic", "Automatic lyric"));
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.Zero);
        var initialTrack = CreateTrack(duration: TimeSpan.FromSeconds(242));

        await service.GetDisplayFrameAsync(new PlaybackSnapshot(true, TimeSpan.Zero, initialTrack));
        await coordinator.SearchStarted.Task.WaitAsync(SignalTimeout);
        await WaitForAcquisitionAsync(service, LyricAcquisitionKind.Remote);
        Assert.True(service.TryApplyResolvedLyrics(initialTrack, CreateResolved("manual", "Manual lyric")));

        var correctedTrack = initialTrack with { Duration = TimeSpan.FromSeconds(389) };
        var frame = await service.GetDisplayFrameAsync(
            new PlaybackSnapshot(true, TimeSpan.Zero, correctedTrack));

        Assert.Equal("Manual lyric", frame.CurrentLine);
        Assert.Equal(1, coordinator.ResolveCallCount);
    }

    [Fact]
    public async Task DisposeCancelsActiveSearchAndDisposesCoordinator()
    {
        var coordinator = new BlockingCoordinator();
        using var service = new LyricSyncService(
            coordinator,
            metadataStabilizationDelay: TimeSpan.Zero);
        var snapshot = new PlaybackSnapshot(
            IsPlaying: true,
            Position: TimeSpan.Zero,
            Track: CreateTrack());

        await service.GetDisplayFrameAsync(snapshot);
        await coordinator.SearchStarted.Task.WaitAsync(SignalTimeout);

        service.Dispose();

        await coordinator.SearchCancelled.Task.WaitAsync(SignalTimeout);
        Assert.True(coordinator.IsDisposed);
    }

    private static ResolvedLyrics CreateResolved(string candidateId, params ParsedLyricLine[] lines) =>
        new(
            new ParsedLyrics(
                lines,
                LyricTimingKind.LineTimed,
                LyricTimingProvenance.ProviderSupplied,
                LyricPayloadFormat.Lrc),
            new LyricProviderId("Test"),
            candidateId,
            LyricAcquisitionKind.Remote,
            new Dictionary<string, string>());

    private static ResolvedLyrics CreateResolved(string candidateId, string line) =>
        CreateResolved(candidateId, new ParsedLyricLine(TimeSpan.Zero, null, line));

    private static TrackInfo CreateTrack(
        string title = "Midnight City",
        TimeSpan? duration = null) => new(
        "track-id",
        title,
        "M83",
        "Hurry Up, We're Dreaming",
        "Spotify",
        duration ?? TimeSpan.FromSeconds(244));

    private sealed class BlockingCoordinator : ILyricResolutionCoordinator
    {
        public TaskCompletionSource SearchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SearchCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsDisposed { get; private set; }

        public async Task<ResolvedLyrics?> ResolveAsync(
            TrackInfo track,
            CancellationToken cancellationToken = default)
        {
            SearchStarted.TrySetResult();

            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                SearchCancelled.TrySetResult();
                throw;
            }

            return null;
        }

        public void Dispose()
        {
            IsDisposed = true;
        }
    }

    private sealed class ImmediateCoordinator(ResolvedLyrics resolved) : ILyricResolutionCoordinator
    {
        public TaskCompletionSource SearchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<TimeSpan> SearchDurations { get; } = [];
        public int ResolveCallCount { get; private set; }

        public Task<ResolvedLyrics?> ResolveAsync(
            TrackInfo track,
            CancellationToken cancellationToken = default)
        {
            ResolveCallCount++;
            SearchDurations.Add(track.Duration);
            SearchStarted.TrySetResult();
            return Task.FromResult<ResolvedLyrics?>(resolved);
        }

        public void Dispose()
        {
        }
    }

    private sealed class DurationCorrectionCoordinator : ILyricResolutionCoordinator
    {
        private readonly TaskCompletionSource<ResolvedLyrics?> _firstResult = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<ResolvedLyrics?> _secondResult = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource FirstSearchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstSearchCanceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstSearchReturned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondSearchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondSearchReturned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<TimeSpan> SearchDurations { get; } = [];
        public int ResolveCallCount { get; private set; }

        public Task<ResolvedLyrics?> ResolveAsync(
            TrackInfo track,
            CancellationToken cancellationToken = default)
        {
            ResolveCallCount++;
            SearchDurations.Add(track.Duration);
            return ResolveCallCount switch
            {
                1 => WaitForResultAsync(
                    _firstResult,
                    FirstSearchStarted,
                    FirstSearchCanceled,
                    FirstSearchReturned,
                    cancellationToken),
                2 => WaitForResultAsync(
                    _secondResult,
                    SecondSearchStarted,
                    canceled: null,
                    returned: SecondSearchReturned,
                    cancellationToken: cancellationToken),
                _ => Task.FromResult<ResolvedLyrics?>(null)
            };
        }

        public void CompleteFirst(ResolvedLyrics resolved) => _firstResult.TrySetResult(resolved);

        public void CompleteSecond(ResolvedLyrics resolved) => _secondResult.TrySetResult(resolved);

        public void Dispose()
        {
        }

        private static async Task<ResolvedLyrics?> WaitForResultAsync(
            TaskCompletionSource<ResolvedLyrics?> result,
            TaskCompletionSource started,
            TaskCompletionSource? canceled,
            TaskCompletionSource? returned,
            CancellationToken cancellationToken)
        {
            started.TrySetResult();
            using var registration = cancellationToken.Register(() => canceled?.TrySetResult());
            var resolved = await result.Task;
            returned?.TrySetResult();
            return resolved;
        }
    }

    private sealed class OutOfOrderCoordinator : ILyricResolutionCoordinator
    {
        private readonly TaskCompletionSource<ResolvedLyrics> _firstSearch = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource FirstSearchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstSearchReturned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool FirstRequestWasCanceled { get; private set; }

        public Task<ResolvedLyrics?> ResolveAsync(
            TrackInfo track,
            CancellationToken cancellationToken = default)
        {
            return track.Title == "First track"
                ? ResolveFirstAsync(cancellationToken)
                : Task.FromResult<ResolvedLyrics?>(CreateResolved("second", "Second lyric"));
        }

        public void CompleteFirstSearch()
        {
            _firstSearch.TrySetResult(CreateResolved("first", "First lyric"));
        }

        public void Dispose()
        {
        }

        private async Task<ResolvedLyrics?> ResolveFirstAsync(CancellationToken cancellationToken)
        {
            FirstSearchStarted.TrySetResult();
            var result = await _firstSearch.Task;
            FirstRequestWasCanceled = cancellationToken.IsCancellationRequested;
            FirstSearchReturned.TrySetResult();
            return result;
        }
    }
}
