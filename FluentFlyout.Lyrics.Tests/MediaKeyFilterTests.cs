// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyoutWPF.Classes;
using static FluentFlyout.Classes.NativeMethods;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class MediaKeyFilterTests
{
    [Theory]
    [InlineData(APPCOMMAND_MEDIA_PLAY, APPCOMMAND_MEDIA_PAUSE)]
    [InlineData(APPCOMMAND_MEDIA_PAUSE, APPCOMMAND_MEDIA_PLAY)]
    public void ExplicitHeadsetCommandsRecognizeTheKeyboardEchoButKeepTheOppositeAction(int command, int opposite)
    {
        var filter = new MediaKeyFilter();
        Assert.True(filter.Accept(MediaKeySource.Shell, command, 100));
        Assert.False(filter.Accept(MediaKeySource.Keyboard, APPCOMMAND_MEDIA_PLAY_PAUSE, 110));
        Assert.True(filter.Accept(MediaKeySource.Shell, opposite, 120));
        Assert.True(filter.Accept(MediaKeySource.Keyboard, APPCOMMAND_MEDIA_PLAY_PAUSE, 400));
        Assert.False(filter.Accept(MediaKeySource.Shell, command, 410));
        Assert.True(filter.Accept(MediaKeySource.Shell, opposite, 420));
        Assert.True(filter.Accept(MediaKeySource.Shell, command, 560));
        Assert.False(filter.Accept(MediaKeySource.Shell, 48, 570)); // Record
    }

    [Theory]
    [InlineData(VK_VOLUME_MUTE, APPCOMMAND_VOLUME_MUTE)]
    [InlineData(VK_VOLUME_DOWN, APPCOMMAND_VOLUME_DOWN)]
    [InlineData(VK_VOLUME_UP, APPCOMMAND_VOLUME_UP)]
    [InlineData(VK_MEDIA_NEXT_TRACK, APPCOMMAND_MEDIA_NEXTTRACK)]
    [InlineData(VK_MEDIA_PREV_TRACK, APPCOMMAND_MEDIA_PREVIOUSTRACK)]
    [InlineData(VK_MEDIA_STOP, APPCOMMAND_MEDIA_STOP)]
    [InlineData(VK_MEDIA_PLAY_PAUSE, APPCOMMAND_MEDIA_PLAY_PAUSE)]
    public void AKeystrokeAndItsShellEchoShowOnceAndKeyRepeatStillWorks(int key, int command)
    {
        var filter = new MediaKeyFilter();
        Assert.Equal(command, MediaKeyFilter.KeyboardCommand(key, true));
        Assert.Equal(0, MediaKeyFilter.KeyboardCommand(key, false));
        Assert.True(filter.Accept(MediaKeySource.Keyboard, command, 1));
        Assert.False(filter.Accept(MediaKeySource.Shell, command, 15));
        Assert.True(filter.Accept(MediaKeySource.Keyboard, command, 50));
        Assert.False(filter.Accept(MediaKeySource.Shell, command, 55));
        Assert.True(filter.Accept(MediaKeySource.Shell, command, 250));
    }

    [Fact]
    public void EndpointAndHeadsetEventsAreDeduplicatedInEitherOrderWithoutHidingOtherCommands()
    {
        var filter = new MediaKeyFilter();
        Assert.False(filter.Accept(MediaKeySource.Shell, 999, 0));
        Assert.True(filter.Accept(MediaKeySource.ExternalVolume, 0, 1));
        Assert.False(filter.Accept(MediaKeySource.Shell, APPCOMMAND_VOLUME_UP, 5));
        Assert.True(filter.Accept(MediaKeySource.Shell, APPCOMMAND_MEDIA_NEXTTRACK, 10));
        Assert.True(filter.Accept(MediaKeySource.Shell, APPCOMMAND_VOLUME_DOWN, 20));
        Assert.False(filter.Accept(MediaKeySource.ExternalVolume, 0, 25));
        Assert.True(filter.Accept(MediaKeySource.Keyboard, APPCOMMAND_VOLUME_UP, 28));
        Assert.True(filter.Accept(MediaKeySource.ExternalVolume, 0, 500));
    }
}