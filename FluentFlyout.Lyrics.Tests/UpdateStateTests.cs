using FluentFlyoutWPF.Classes.Services;
using FluentFlyoutWPF.ViewModels;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public class UpdateStateTests
{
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
