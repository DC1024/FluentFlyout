// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyoutWPF.Classes.Services;
using FluentFlyoutWPF.ViewModels;
using System.Net;
using System.Net.Http;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class PortableChangelogTests
{
    [Fact]
    public async Task NoPublishedVersionIsAnEmptyFeedWithAPermanentChangelogLink()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.NotFound);
        var release = await PortableRelease.ReadResponseAsync(response);
        var feed = ChangelogService.PortableFeed(release, "v1.0.0");
        Assert.Empty(feed.Releases);
        Assert.Equal("https://github.com/DC1024/FluentFlyout/blob/master/CHANGELOG.md", feed.ViewAllUrl);

        var state = new UpdateState();
        await state.CheckAsync(() => Task.FromResult(new UpdateCheckerService.UpdateCheckResult { NoRelease = true }));
        Assert.Equal(UpdateStatus.NoRelease, state.Status);
        Assert.True(ChangelogService.HasUnseenUpdate("v1.0.1", "v1.0.0"));
        Assert.False(ChangelogService.HasUnseenUpdate("v1.0.1", "v1.0.1"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ServerAndRateLimitErrorsAreNotEmptyReleases(HttpStatusCode code)
    {
        using var response = new HttpResponseMessage(code);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => PortableRelease.ReadResponseAsync(response));
        Assert.Equal(code, error.StatusCode);
    }

    [Fact]
    public async Task PublishedNotesStillUseTheRealVersionAndEscapeMarkup()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {"draft":false,"prerelease":false,"tag_name":"v1.1.0","name":"Example",
                 "published_at":"2026-12-30T00:00:00Z","body":"<test>\nline"}
                """)
        };
        var feed = ChangelogService.PortableFeed(await PortableRelease.ReadResponseAsync(response), "v1.0.0");
        var item = Assert.Single(feed.Releases);
        Assert.True(item.IsNew);
        Assert.Equal("v1.1.0", item.Version);
        Assert.Equal("&lt;test&gt;<br>line", item.ContentHtml);
    }
}
