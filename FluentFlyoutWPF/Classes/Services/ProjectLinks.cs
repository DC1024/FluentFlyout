// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using CommunityToolkit.Mvvm.Input;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;

namespace FluentFlyoutWPF.Classes.Services;

public static class ProjectLinks
{
    public const string RepositoryName = "DC1024/FluentFlyout";
    public const string Repository = "https://github.com/" + RepositoryName;
    public const string ReportBug = Repository + "/issues/new/choose";

    public static ICommand Open { get; } = new RelayCommand<string>(OpenLink, IsProjectLink);

    private static bool IsProjectLink(string? url) => url is Repository or ReportBug;

    private static void OpenLink(string? url)
    {
        if (url is null || !IsProjectLink(url)) return;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            NLog.LogManager.GetCurrentClassLogger().Error(ex, "Could not open the project link");
        }
    }
}