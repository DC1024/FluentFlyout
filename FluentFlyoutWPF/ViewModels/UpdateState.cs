// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using CommunityToolkit.Mvvm.ComponentModel;
using FluentFlyoutWPF.Classes.Services;

namespace FluentFlyoutWPF.ViewModels;

public enum UpdateStatus { Unchecked, Checking, Current, Available, Failed, NoRelease }

public partial class UpdateState : ObservableObject
{
    public static UpdateState Current { get; } = new();

    [ObservableProperty]
    public partial UpdateStatus Status { get; private set; }

    public string UpdateUrl { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial DateTime? LastUpdateCheck { get; private set; }

    // Both callers enter on the WPF dispatcher. Share the request across page navigation.
    private Task<UpdateCheckerService.UpdateCheckResult>? pending;

    public Task<UpdateCheckerService.UpdateCheckResult> CheckAsync(Func<Task<UpdateCheckerService.UpdateCheckResult>> fetch)
    {
        if (pending is { IsCompleted: false }) return pending;
        return pending = RefreshAsync(fetch);
    }

    private async Task<UpdateCheckerService.UpdateCheckResult> RefreshAsync(Func<Task<UpdateCheckerService.UpdateCheckResult>> fetch)
    {
        Status = UpdateStatus.Checking;
        try
        {
            var result = await fetch();
            if (result.Success)
            {
                UpdateUrl = result.UpdateUrl;
                LastUpdateCheck = result.CheckedAt;
                Status = result.IsUpdateAvailable ? UpdateStatus.Available : UpdateStatus.Current;
            }
            else
            {
                Status = result.NoRelease ? UpdateStatus.NoRelease : UpdateStatus.Failed;
            }
            return result;
        }
        catch
        {
            Status = UpdateStatus.Failed;
            throw;
        }
    }
}
