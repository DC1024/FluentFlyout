using FluentFlyoutWPF.Classes.Services;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class SeekbarTimelineTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PlaybackAdvancesAcrossTimeZonesAndPausingStopsExtrapolation()
    {
        var sample = new SeekbarTimeline(TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(4),
            TimeSpan.FromMinutes(4), Now.ToOffset(TimeSpan.FromHours(8)), true);
        Assert.Equal(TimeSpan.FromSeconds(22), sample.PositionAt(Now.AddSeconds(2)));
        Assert.Equal(TimeSpan.FromSeconds(20), (sample with { Playing = false }).PositionAt(Now.AddMinutes(1)));
        var resumed = sample with { LastUpdated = Now.AddMinutes(1) };
        Assert.Equal(TimeSpan.FromSeconds(21), resumed.PositionAt(Now.AddSeconds(61)));
    }

    [Theory]
    [InlineData(-2, 0, 0)]
    [InlineData(25, 1, 26)]
    [InlineData(59, 5, 60)]
    [InlineData(120, 2, 60)]
    [InlineData(4, -1, 4)]
    [InlineData(4, 3600, 4)]
    public void BoundsPositionAndIgnoresInvalidClockSamples(int raw, int age, int expected)
    {
        var sample = new SeekbarTimeline(TimeSpan.FromSeconds(raw), TimeSpan.FromSeconds(90),
            TimeSpan.FromSeconds(60), Now.AddSeconds(-age), true);
        Assert.Equal(TimeSpan.FromSeconds(expected), sample.PositionAt(Now));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 10)]
    public void RepeatedPollsKeepTheFirstObservationWhenTheSampleAgesPastItsDuration(bool widget, int start)
    {
        var end = TimeSpan.FromSeconds(start + 60);
        var sample = new SeekbarTimeline(TimeSpan.FromSeconds(start + 5), end, end, Now, true,
            TimeSpan.FromSeconds(start));
        SeekbarTimeline Read(DateTimeOffset observedAt)
        {
            var reading = sample with { ObservedAt = observedAt };
            return widget ? reading.ForWidget() : reading;
        }

        var boundary = Now.AddSeconds(60);
        var later = boundary.AddMilliseconds(300);
        var first = Read(boundary);
        var second = Read(later).WithFirstObservation(first);
        Assert.Equal(boundary, second.ObservedAt);
        Assert.Equal(TimeSpan.FromSeconds(60), first.PositionAt(boundary));
        Assert.Equal(first.PositionAt(boundary), second.PositionAt(later));
    }

    [Fact]
    public void SeekPauseAndNewTimestampEachStartAFreshObservation()
    {
        var duration = TimeSpan.FromMinutes(3);
        var sample = new SeekbarTimeline(TimeSpan.FromSeconds(30), duration, duration, Now, true)
        {
            ObservedAt = Now
        };
        var later = sample with { ObservedAt = Now.AddSeconds(1) };
        foreach (var changed in new[]
                 {
                     later with { Position = TimeSpan.FromSeconds(5) },
                     later with { Playing = false },
                     later with { LastUpdated = Now.AddSeconds(1) }
                 })
        {
            Assert.Equal(changed, changed.WithFirstObservation(sample));
        }
    }

    [Fact]
    public void MissingDurationUsesSeekLimitAndInvalidTimestampDoesNotJumpToEnd()
    {
        var sample = new SeekbarTimeline(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(13),
            TimeSpan.Zero, DateTimeOffset.FromFileTime(0), true);
        Assert.Equal(sample.Position, sample.PositionAt(Now));
        Assert.Equal(sample.Maximum, (sample with { LastUpdated = Now.AddSeconds(-2) }).PositionAt(Now));
        Assert.False((sample with { Maximum = TimeSpan.Zero }).CanSeek);
    }

    [Theory]
    [InlineData(20, 120, 200, 10, 100)]
    [InlineData(20, 0, 200, 10, 180)]
    [InlineData(20, 0, 0, 0, 0)]
    [InlineData(40, 80, 100, 0, 40)]
    public void WidgetProgressUsesRelativePositionAndFallsBackToEndTime(
        int start, int maximum, int end, int expectedPosition, int expectedDuration)
    {
        var sample = new SeekbarTimeline(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(maximum),
            TimeSpan.FromSeconds(end), Now, false, TimeSpan.FromSeconds(start));
        var progress = sample.ForWidget();
        Assert.Equal(TimeSpan.FromSeconds(expectedDuration), progress.Maximum);
        Assert.Equal(TimeSpan.FromSeconds(expectedPosition), progress.PositionAt(Now));
    }
}
