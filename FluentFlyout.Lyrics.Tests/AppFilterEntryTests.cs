using FluentFlyoutWPF.Pages;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public class AppFilterEntryTests
{
    [Theory]
    [InlineData(" .EXE ", null)]
    [InlineData("   ", null)]
    [InlineData("player.exe", "Player")]
    [InlineData("play", "play")]
    [InlineData("bridge", "Player Bridge")]
    [InlineData("unknown.exe", "unknown")]
    public void ManualEntrySelectsExactOrUniqueAlias(string input, string? expected)
    {
        List<string> entries = [];
        string[] sessions = ["Player Bridge", "", "Player", "PLAYER BRIDGE"];
        Assert.Equal(expected != null, AppFilteringPage.TryAddManualEntry(entries, input, sessions));
        if (expected == null) Assert.Empty(entries);
        else Assert.Equal(expected, Assert.Single(entries));
        Assert.False(AppFilteringPage.TryAddManualEntry(entries, input.ToUpperInvariant(), sessions));
    }
}
