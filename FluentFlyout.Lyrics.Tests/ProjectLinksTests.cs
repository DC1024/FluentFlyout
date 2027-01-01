// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyoutWPF.Classes.Services;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class ProjectLinksTests
{
    [Fact]
    public void FeedbackAndChangelogBelongToThisFork()
    {
        const string repo = "https://github.com/DC1024/FluentFlyout";
        Assert.Equal(repo, ProjectLinks.Repository);
        Assert.Equal(repo + "/issues/new/choose", ProjectLinks.ReportBug);
        Assert.Equal(repo + "/blob/master/CHANGELOG.md", PortableRelease.ChangelogUrl);
        Assert.Equal(repo + "/releases", PortableRelease.ReleasesUrl);
        Assert.True(ProjectLinks.Open.CanExecute(ProjectLinks.ReportBug));
        Assert.True(ProjectLinks.Open.CanExecute(ProjectLinks.Repository));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://github.com/unchihugo/FluentFlyout/issues/new/choose")]
    [InlineData("https://github.com/DC1024/FluentFlyout/issues/new/choose/other")]
    public void MenuCommandsOnlyAcceptTheTwoIntendedDestinations(string? url) =>
        Assert.False(ProjectLinks.Open.CanExecute(url));
}
