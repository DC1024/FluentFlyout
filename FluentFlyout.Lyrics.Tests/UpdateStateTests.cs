using FluentFlyoutWPF.Classes.Services;
using FluentFlyoutWPF.ViewModels;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public class UpdateStateTests
{
    [Theory]
    [InlineData("v1.0.0", "1.0.0.0", 0)]
    [InlineData("v1.0.1", "v1.0.0", 1)]
    [InlineData("1.0.0", "1.0.1", -1)]
    public void ReleaseComparisonUsesNormalizedVersions(string latest, string local, int expected)
    {
        Assert.Equal(expected, Math.Sign(PortableRelease.ParseVersion(latest).CompareTo(PortableRelease.ParseVersion(local))));
    }

    [Fact]
    public void InvalidReleaseCannotMeanUpToDate()
    {
        Assert.ThrowsAny<Exception>(() => PortableRelease.ParseVersion("v1.0.1-preview"));
        Assert.Equal("https://github.com/DC1024/FluentFlyout/releases/tag/v1.0.0", new PortableRelease("v1.0.0", "", "", default).Url);
    }

    [Fact]
    public async Task DuplicateChecksShareRequestAndFailureCanBeRetried()
    {
        var state = new UpdateState();
        var request = new TaskCompletionSource<UpdateCheckerService.UpdateCheckResult>();
        Assert.Equal(UpdateStatus.Unchecked, state.Status);
        var first = state.CheckAsync(() => request.Task);
        Assert.Equal(UpdateStatus.Checking, state.Status);
        Assert.Same(first, state.CheckAsync(() => throw new InvalidOperationException()));
        request.SetResult(new());
        await first;
        Assert.Equal(UpdateStatus.Failed, state.Status);
        Assert.Null(state.LastUpdateCheck);

        var checkedAt = DateTime.Now;
        await state.CheckAsync(() => Task.FromResult(new UpdateCheckerService.UpdateCheckResult { Success = true, CheckedAt = checkedAt }));
        Assert.Equal(UpdateStatus.Current, state.Status);
        await state.CheckAsync(() => Task.FromResult(new UpdateCheckerService.UpdateCheckResult()));
        Assert.Equal(UpdateStatus.Failed, state.Status);
        Assert.Equal(checkedAt, state.LastUpdateCheck);
    }
}
