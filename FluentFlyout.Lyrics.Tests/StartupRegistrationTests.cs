// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyoutWPF.Classes.Utils;
using Microsoft.Win32;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class StartupRegistrationTests : IDisposable
{
    // No test writes to the actual Run key.
    private readonly string _key = @"Software\FluentFlyout-startup-test-" + Guid.NewGuid().ToString("N");
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("FluentFlyout tests ");
    private string Executable => Path.Combine(_folder.FullName, "Fluent Flyout.exe");

    private StartupRegistration CreateRegistration()
    {
        File.WriteAllBytes(Executable, []);
        return new StartupRegistration(_key, Executable, packaged: false);
    }

    private object? ReadCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_key);
        return key?.GetValue("FluentFlyout");
    }

    [Fact]
    public async Task SuccessfulFirstStartRegistersOneQuotedMinimizedCommandAndDisableIsIdempotent()
    {
        var registration = CreateRegistration();
        Assert.Null(registration.UpdateRunEntry(false));
        Assert.Null(Registry.CurrentUser.OpenSubKey(_key));
        var startup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = registration.RefreshAfterStartupAsync(startup.Task, () => true);
        Assert.Null(ReadCommand());
        startup.SetResult();
        Assert.Null(await refresh);
        Assert.Equal($"\"{Executable}\" --minimized", ReadCommand());
        Assert.Null(registration.UpdateRunEntry(true));
        using (var key = Registry.CurrentUser.OpenSubKey(_key, writable: true))
        {
            Assert.Single(key!.GetValueNames());
            key.SetValue("Unrelated", "untouched");
        }
        Assert.Null(registration.UpdateRunEntry(false));
        Assert.Null(registration.UpdateRunEntry(false));
        Assert.Null(ReadCommand());
        using var after = Registry.CurrentUser.OpenSubKey(_key);
        Assert.Equal("untouched", after!.GetValue("Unrelated"));
    }

    [Fact]
    public async Task FailedOrCancelledInitializationAndALateOptOutDoNotRegister()
    {
        var registration = CreateRegistration();
        await Assert.ThrowsAsync<InvalidOperationException>(() => registration.RefreshAfterStartupAsync(
            Task.FromException(new InvalidOperationException("Media startup failed")), () => true));
        Assert.Null(ReadCommand());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => registration.RefreshAfterStartupAsync(
            Task.FromCanceled(new CancellationToken(true)), () => true));
        Assert.Null(ReadCommand());
        var enabled = true;
        var startup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = registration.RefreshAfterStartupAsync(startup.Task, () => enabled);
        enabled = false;
        startup.SetResult();
        Assert.Null(await refresh);
        Assert.Null(ReadCommand());
    }

    [Fact]
    public async Task ImportedOptOutClearsAnExistingEntryOnlyAfterSuccessfulInitialization()
    {
        var registration = CreateRegistration();
        Assert.Null(registration.UpdateRunEntry(true));
        var previous = ReadCommand();
        Assert.NotNull(previous);
        await Assert.ThrowsAsync<InvalidOperationException>(() => registration.RefreshAfterStartupAsync(
            Task.FromException(new InvalidOperationException("Initialization failed")), () => false));
        Assert.Equal(previous, ReadCommand());
        Assert.Null(await registration.RefreshAfterStartupAsync(Task.CompletedTask, () => null));
        Assert.Equal(previous, ReadCommand());
        Assert.Null(await registration.RefreshAfterStartupAsync(Task.CompletedTask, () => false));
        Assert.Null(ReadCommand());
    }

    [Fact]
    public void PackagedLaunchCleansOnlyTheRedundantEntryAndInvalidPathsCannotReplaceIt()
    {
        Assert.Null(CreateRegistration().UpdateRunEntry(true));
        var previous = ReadCommand();
        foreach (var file in new[] { "dotnet.exe", "FluentFlyout.dll", "missing.exe" })
        {
            var path = Path.Combine(_folder.FullName, file);
            if (file != "missing.exe") File.WriteAllBytes(path, []);
            Assert.NotNull(new StartupRegistration(_key, path, packaged: false).UpdateRunEntry(true));
            Assert.Equal(previous, ReadCommand());
        }
        Assert.Null(new StartupRegistration(_key, Executable, packaged: true).UpdateRunEntry(true));
        Assert.Null(ReadCommand());
    }

    [Theory]
    [InlineData(" --MINIMIZED ", true)]
    [InlineData("\"--minimized\"", true)]
    [InlineData("--minimized=false", false)]
    [InlineData("run--minimized", false)]
    public void OnlyAStandaloneFlagRequestsASilentLaunch(string argument, bool expected) =>
        Assert.Equal(expected, StartupOptions.HasFlag([Executable, argument]));

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
        _folder.Delete(recursive: true);
    }
}