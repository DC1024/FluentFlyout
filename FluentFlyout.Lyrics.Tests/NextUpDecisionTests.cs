using FluentFlyoutWPF;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public class NextUpDecisionTests
{
    [Fact]
    public void NewTrackCanOpenWithoutCoverAndLateCoverOnlyUpdatesAnOpenWindow()
    {
        Assert.Equal(MainWindow.NextUpAction.Show, MainWindow.DecideNextUp(true, false, false, false, true));
        Assert.Equal(MainWindow.NextUpAction.UpdateCover, MainWindow.DecideNextUp(true, false, true, true, true));
        Assert.Equal(MainWindow.NextUpAction.None, MainWindow.DecideNextUp(true, false, false, true, true));
        Assert.Equal(MainWindow.NextUpAction.Show, MainWindow.DecideNextUp(true, false, true, false, true));
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void SuppressedTrackClosesExistingPrompt(bool playing, bool visible, bool title)
    {
        Assert.Equal(MainWindow.NextUpAction.Close, MainWindow.DecideNextUp(playing, visible, true, false, title));
        Assert.Equal(MainWindow.NextUpAction.None, MainWindow.DecideNextUp(playing, visible, false, false, title));
    }
}
