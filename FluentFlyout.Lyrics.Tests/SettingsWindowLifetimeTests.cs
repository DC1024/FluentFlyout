// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using FluentFlyoutWPF.Classes.Services;
using FluentFlyoutWPF.ViewModels;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

// The collection test forces process-wide GC. Keep it out of other tests' timed operations.
[CollectionDefinition(nameof(SettingsWindowLifetimeTests), DisableParallelization = true)]
public sealed class SettingsWindowCollection { }

[Collection(nameof(SettingsWindowLifetimeTests))]
public sealed class SettingsWindowLifetimeTests
{
    [Fact]
    public async Task TwentyClosedWindowsAreCollectibleAndOnlyTheCurrentOneRefreshesOncePerChange()
    {
        var calls = new List<string>();
        var (settings, retired, current) = WpfStaHost.Invoke(() =>
        {
            var source = new UserSettings();
            var closed = Enumerable.Range(1, 20).Select(_ => OpenAndClose(source, calls)).ToArray();
            var owner = new Window();
            var lifetime = new SettingsWindowLifetime(owner, source, (property, _) =>
            {
                calls.Add(property);
                return Task.CompletedTask;
            });
            lifetime.Subscribe();
            lifetime.Subscribe();
            source.SettingsWindowWidth++;
            source.AppTheme = 1;
            source.AppLanguage = "en-US";
            return (source, closed, owner);
        });

        try
        {
            await current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal([nameof(UserSettings.AppTheme), nameof(UserSettings.AppLanguage)], calls);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.All(retired, window => Assert.False(window.IsAlive));
            GC.KeepAlive(settings);
        }
        finally
        {
            await current.Dispatcher.InvokeAsync(current.Close);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndClose(UserSettings source, List<string> calls)
    {
        var owner = new Window();
        var lifetime = new SettingsWindowLifetime(owner, source, (property, _) =>
        {
            calls.Add($"{owner.Title}/{property}");
            return Task.CompletedTask;
        });
        lifetime.Subscribe();
        owner.Close();
        return new WeakReference(owner);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosingBeforeInitializationOrBeforeDispatchPreventsLateRefresh(bool subscribeBeforeClose)
    {
        int calls = 0;
        var dispatcher = WpfStaHost.Invoke(() =>
        {
            var source = new UserSettings();
            var owner = new Window();
            var lifetime = new SettingsWindowLifetime(owner, source, (_, _) =>
            {
                calls++;
                return Task.CompletedTask;
            });
            if (subscribeBeforeClose)
                lifetime.Subscribe();
            source.AppTheme = 1;
            owner.Close();
            lifetime.Subscribe();
            source.AppLanguage = "en-US";
            Assert.True(lifetime.Token.IsCancellationRequested);
            return owner.Dispatcher;
        });

        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task CancelledCloseKeepsTheSubscriptionAndActualCloseCancelsAnInFlightRefresh()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (owner, source) = WpfStaHost.Invoke(() =>
        {
            var window = new Window();
            var settings = new UserSettings();
            var lifetime = new SettingsWindowLifetime(window, settings, async (_, token) =>
            {
                started.TrySetResult(window.Dispatcher.CheckAccess());
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                finally
                {
                    finished.TrySetResult(token.IsCancellationRequested);
                }
            });
            lifetime.Subscribe();
            bool cancel = true;
            window.Closing += (_, e) => e.Cancel = cancel;
            window.Close();
            cancel = false;
            Assert.False(lifetime.Token.IsCancellationRequested);
            return (window, settings);
        });

        try
        {
            await Task.Run(() => source.AppTheme = 1);
            Assert.True(await started.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            await owner.Dispatcher.InvokeAsync(owner.Close);
        }
        Assert.True(await finished.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
