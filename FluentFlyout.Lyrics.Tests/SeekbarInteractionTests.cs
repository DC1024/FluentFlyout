using System.Runtime.InteropServices;
using FluentFlyoutWPF.Classes.Services;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class SeekbarInteractionTests
{
    private readonly SeekTarget _original = new(new object(), "Home", "Alice", "Album", 1);
    private readonly SeekbarInteraction _interaction = new();

    private Task<SeekTarget?> Current(CancellationToken token) => Task.FromResult<SeekTarget?>(_original);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(42, 42)]
    public async Task SeeksOnceAndPreservesZeroWorkaround(int seconds, int expected)
    {
        Assert.True(_interaction.Begin(_original));
        var positions = new List<TimeSpan>();
        Task<bool> Seek(TimeSpan position, CancellationToken token)
        {
            positions.Add(position);
            return Task.FromResult(true);
        }

        Assert.Equal(SeekOutcome.Accepted, await _interaction.SubmitAsync(TimeSpan.FromSeconds(seconds), Current, Seek));
        Assert.Equal(SeekOutcome.Ignored, await _interaction.SubmitAsync(TimeSpan.Zero, Current, Seek));
        Assert.Equal(TimeSpan.FromSeconds(expected), Assert.Single(positions));
        Assert.False(_interaction.IsBusy);
    }

    [Fact]
    public async Task DoesNotSendSeekToMissingReopenedOrChangedPlayback()
    {
        SeekTarget?[] changed =
        [
            null,
            _original with { Session = new object() },
            _original with { Artist = "Bob" },
            _original with { Title = "Away" },
            _original with { TrackNumber = 2 }
        ];
        foreach (var target in changed)
        {
            Assert.True(_interaction.Begin(_original));
            var result = await _interaction.SubmitAsync(TimeSpan.Zero, _ => Task.FromResult(target),
                (_, _) => throw new InvalidOperationException("An obsolete request reached the player."));
            Assert.Equal(SeekOutcome.Rejected, result);
            Assert.False(_interaction.IsBusy);
        }
    }

    [Fact]
    public async Task CaptureLossDiscardsReleaseAndAllowsNewDrag()
    {
        _interaction.Begin(_original);
        _interaction.Cancel();
        var result = await _interaction.SubmitAsync(TimeSpan.Zero, Current, (_, _) => throw new InvalidOperationException());
        Assert.Equal(SeekOutcome.Ignored, result);
        Assert.True(_interaction.Begin(_original));
    }

    [Fact]
    public async Task PlayerRejectionAndExceptionBothReleaseDrag()
    {
        _interaction.Begin(_original);
        Assert.Equal(SeekOutcome.Rejected,
            await _interaction.SubmitAsync(TimeSpan.Zero, Current, (_, _) => Task.FromResult(false)));
        Assert.True(_interaction.Begin(_original));
        await Assert.ThrowsAsync<COMException>(() =>
            _interaction.SubmitAsync(TimeSpan.Zero, Current, (_, _) => Task.FromException<bool>(new COMException())));
        Assert.False(_interaction.IsBusy);
    }

    [Fact]
    public async Task TimeoutReleasesEvenWhenPlayerIgnoresCancellation()
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _interaction.Begin(_original);
        var result = await _interaction.SubmitAsync(TimeSpan.Zero, Current, (_, _) => pending.Task,
            TimeSpan.FromMilliseconds(30)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(SeekOutcome.TimedOut, result);
        Assert.True(_interaction.Begin(_original));
        pending.SetResult(true);
        Assert.True(_interaction.IsDragging);
    }

    [Fact]
    public async Task ClosingDuringSeekCannotClearANewerDrag()
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _interaction.Begin(_original);
        var first = _interaction.SubmitAsync(TimeSpan.Zero, Current, (_, _) => pending.Task);
        Assert.False(_interaction.Begin(_original));
        Assert.False(_interaction.IsDragging);
        _interaction.Cancel();
        Assert.True(_interaction.Begin(_original with { Title = "Next" }));
        pending.SetResult(true);
        Assert.Equal(SeekOutcome.Ignored, await first);
        Assert.True(_interaction.IsDragging);
    }
}
