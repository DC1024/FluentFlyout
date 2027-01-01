// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Classes.Utils;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class PlayerProcessResolverTests
{
    private const string Music = "ru.yandex.desktop.music";
    private static readonly PlayerProcess Telegram = new(101, 1, @"C:\Apps\Telegram Desktop\Telegram.exe");
    private static readonly PlayerProcess Disk = new(102, 1, @"C:\Apps\Yandex Disk\Disk.exe");
    private static readonly PlayerProcess Player = new(202, 1, @"C:\Apps\Yandex Music\YandexMusic.exe");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyThePlayerMatchesRegardlessOfProcessOrder(bool reverse)
    {
        PlayerProcess[] running = [Telegram, Disk, Player];
        if (reverse) Array.Reverse(running);
        Assert.Equal(Player, PlayerProcessResolver.Select(Music, null, running));
        Assert.Null(PlayerProcessResolver.Select(Music, null, [Telegram, Disk]));
    }

    [Theory]
    [InlineData("desktop")]
    [InlineData("yan")]
    [InlineData("ru.example.desktop.music")]
    [InlineData("com.github.telegram.player")]
    [InlineData("")]
    [InlineData(" ")]
    public void PartialPathOrIdFragmentsNeverSelectAProcess(string id) =>
        Assert.Null(PlayerProcessResolver.Select(id, null, [Telegram, Disk, Player]));

    [Theory]
    [InlineData("Probe.Screenshot.exe", "Probe.Screenshot.exe")]
    [InlineData("PROBE.SCREENSHOT", "Probe.Screenshot.exe")]
    [InlineData("MSEdge", "msedge.exe")]
    [InlineData("Microsoft.MicrosoftEdge_8wekyb3d8bbwe!MicrosoftEdge", "msedge.exe")]
    [InlineData("QQMusic.exe", "QQMusic.exe")]
    public void KeepsTheEntireExecutableNameAndKnownAliases(string id, string exe)
    {
        var target = Player with { Path = @"C:\Apps\" + exe };
        Assert.Equal(target, PlayerProcessResolver.Select(id, null, [Telegram, target]));
    }

    [Fact]
    public void ExactApplicationIdentityOutranksTheShortcutAndFileName()
    {
        var packaged = Player with { ApplicationId = Music, Path = @"C:\Apps\Packaged.exe" };
        Assert.Equal(packaged, PlayerProcessResolver.Select(Music, Disk.Path, [Player, Disk, packaged]));
        Assert.Equal(Disk, PlayerProcessResolver.Select(Music, Disk.Path.ToUpperInvariant(), [Player, Disk]));
        Assert.Null(PlayerProcessResolver.Select(Music, Disk.Path, [Player]));
        Assert.Null(PlayerProcessResolver.Select(Music, null, [Player with { ApplicationId = "other!App" }]));
    }

    [Fact]
    public void AmbiguousProcessesDoNotReceivePlayerActions()
    {
        var other = Player with { Id = 203, Path = @"D:\Other\YandexMusic.exe" };
        Assert.Null(PlayerProcessResolver.Select(Music, null, [Player, other], id => id == other.Id));
        var window = other with { Path = Player.Path };
        Assert.Equal(window, PlayerProcessResolver.Select(Music, null, [window, Player], id => id == window.Id));
        Assert.Null(PlayerProcessResolver.Select(Music, null, [window, Player], _ => true));
        Assert.Null(PlayerProcessResolver.Select(Music, null, [Player, window]));
    }

    [Fact]
    public void RestartAndReusedPidCannotRetargetActionsToAnUnrelatedApplication()
    {
        var running = new List<PlayerProcess> { Player };
        var resolver = Create(running);
        Assert.Equal(Player, resolver.Resolve(Music, forAction: true).Process);
        running.Clear();
        Assert.Null(resolver.Resolve(Music, forAction: true).Process);
        var restarted = Player with { Id = 404, StartTime = 2 };
        running.Add(restarted);
        Assert.Equal(restarted, resolver.Resolve(Music, forAction: true).Process);
        running[0] = Telegram with { Id = restarted.Id, StartTime = 3 };
        Assert.Null(resolver.Resolve(Music, forAction: true).Process);
        running.Add(Player);
        Assert.Equal(Player, resolver.Resolve(Music, forAction: true).Process);
    }

    [Fact]
    public void SamePidAndPathWithNewStartTimeRequiresFreshResolution()
    {
        var running = new List<PlayerProcess> { Player };
        var resolver = Create(running);
        Assert.Equal(Player, resolver.Resolve(Music).Process);
        running[0] = Player with { StartTime = 2 };
        Assert.Equal(running[0], resolver.Resolve(Music, forAction: true).Process);
        running[0] = Telegram with { Id = Player.Id, StartTime = 2 };
        Assert.Null(resolver.Resolve(Music, forAction: true).Process);
    }

    [Fact]
    public void CachedDisplayNameNeverBecomesAProcessAlias()
    {
        var running = new List<PlayerProcess> { Player };
        int scans = 0;
        var resolver = new PlayerProcessResolver(_ => new("Shared title", null),
            () => { scans++; return running; }, id => running.Find(p => p.Id == id));
        Assert.Equal(Player, resolver.Resolve(Music).Process);
        Assert.Equal(Player, resolver.Resolve(Music.ToUpperInvariant()).Process);
        Assert.Equal(1, scans);
        Assert.Null(resolver.Resolve("Shared title", forAction: true).Process);
        resolver.Forget(Music);
        running.Clear();
        Assert.Null(resolver.Resolve(Music).Process);
        Assert.Equal(3, scans);
    }

    [Fact]
    public void ExitDuringDiscoveryCannotPublishAStaleVolumeTarget()
    {
        var resolver = new PlayerProcessResolver(_ => default, () => [Player], _ => null);
        Assert.Null(resolver.Resolve(Music, forAction: true).Process);
    }

    [Fact]
    public void ASecondInstallationOrBetterMatchCanAppearDuringTheDisplayCacheInterval()
    {
        var running = new List<PlayerProcess> { Player };
        var resolver = Create(running);
        Assert.Equal(Player, resolver.Resolve(Music).Process);
        running.Add(Player with { Id = 205, Path = @"D:\Other\YandexMusic.exe" });
        Assert.Null(resolver.Resolve(Music, forAction: true).Process);
        var native = Player with { Id = 206, Path = @"D:\App\Player.exe", ApplicationId = Music };
        running.Add(native);
        Assert.Equal(native, resolver.Resolve(Music, forAction: true).Process);
    }

    [Fact]
    public void CachedMissesExpireButAnActionAlwaysChecksForANewPlayer()
    {
        var clock = new ManualTimeProvider();
        var running = new List<PlayerProcess>();
        int scans = 0, registrations = 0;
        var resolver = new PlayerProcessResolver(_ => { registrations++; return default; },
            () => { scans++; return running; }, id => running.Find(p => p.Id == id), time: clock);

        Assert.Null(resolver.Resolve(Music).Process);
        clock.AdvanceMilliseconds(4999);
        Assert.Null(resolver.Resolve(Music).Process);
        Assert.Equal(1, scans);
        running.Add(Player);
        Assert.Equal(Player, resolver.Resolve(Music, forAction: true).Process);
        Assert.Equal(2, scans);
        Assert.Equal(1, registrations);
        clock.AdvanceMilliseconds(1);
        Assert.Equal(Player, resolver.Resolve(Music).Process);
        Assert.Equal(3, scans);
        Assert.Equal(2, registrations);

        running[0] = Telegram with { Id = Player.Id };
        Assert.Null(resolver.Resolve(Music).Process);
        running.Add(Player with { Id = 207 });
        clock.AdvanceSeconds(60);
        Assert.Equal(207, resolver.Resolve(Music).Process?.Id);
    }

    private static PlayerProcessResolver Create(List<PlayerProcess> running) =>
        new(_ => default, () => running, id => running.Find(p => p.Id == id));
}
