// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyoutWPF.ViewModels;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;

namespace FluentFlyoutWPF.Classes.Services;

internal sealed class SettingsWindowLifetime
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    private readonly CancellationTokenSource _closed = new();
    private readonly Dispatcher _dispatcher;
    private readonly UserSettings _settings;
    private readonly Func<string, CancellationToken, Task> _refresh;
    private bool _subscribed;

    public CancellationToken Token { get; }

    public SettingsWindowLifetime(Window owner, UserSettings settings, Func<string, CancellationToken, Task> refresh)
    {
        _dispatcher = owner.Dispatcher;
        _settings = settings;
        _refresh = refresh;
        Token = _closed.Token;
        owner.Closed += OnClosed;
    }

    // Initialization can finish after a quick close. Never reattach a closed window.
    public void Subscribe()
    {
        _dispatcher.VerifyAccess();
        if (_subscribed || Token.IsCancellationRequested)
            return;

        _settings.PropertyChanged += OnSettingsChanged;
        _subscribed = true;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        // Importing settings can replace SettingsManager.Current while the window is open.
        _settings.PropertyChanged -= OnSettingsChanged;
        _closed.Cancel();
        _closed.Dispose();
    }

    private async void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        var property = e.PropertyName;
        if (Token.IsCancellationRequested || property is not (nameof(UserSettings.AppTheme) or nameof(UserSettings.AppLanguage)))
            return;

        try
        {
            await _dispatcher.InvokeAsync(() => _refresh(property, Token), DispatcherPriority.Loaded, Token).Task.Unwrap();
        }
        catch (OperationCanceledException) when (Token.IsCancellationRequested)
        {
            // The window closed while the dispatcher operation or a pane update was pending.
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error refreshing settings window after {Property} changed", property);
        }
    }
}