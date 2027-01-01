// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Win32;
using System.IO;
using Windows.ApplicationModel;

namespace FluentFlyoutWPF.Classes.Utils;

/// <summary>
/// 「开机自启」登记项的读写。
///
/// <para>
/// 全仓只有这里碰 <c>HKCU\...\Run</c>。原先 <c>MainWindow</c> 与 <c>SystemPage</c>
/// 各写一份、写法还不一致（一个只写不清、一个写前查路径），是同一个缺陷的两个入口。
/// </para>
/// </summary>
internal sealed class StartupRegistration(string runKeyPath, string? executablePath, bool packaged)
{
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "FluentFlyout";
    internal const string TaskId = "FluentFlyoutStartup";

    internal static bool IsPackaged { get; } = DetectPackaged();
    internal static StartupRegistration Current { get; } = new(RunKeyPath, Environment.ProcessPath, IsPackaged);

    // A failed launch must not register a broken executable for the next logon.
    // Re-read the switch after asynchronous startup in case the user disabled it.
    // A null preference means the window is shutting down or media is unavailable.
    internal async Task<string?> RefreshAfterStartupAsync(Task initialization, Func<bool?> readPreference)
    {
        await initialization;
        return readPreference() is bool enabled ? UpdateRunEntry(enabled) : null;
    }

    // MSIX already has a startupTask. Never enable it automatically or duplicate
    // it in Run. Remove only the old FluentFlyout value left by earlier versions.
    internal string? UpdateRunEntry(bool enable)
    {
        try
        {
            if (packaged || !enable)
            {
                using var existing = Registry.CurrentUser.OpenSubKey(runKeyPath, writable: true);
                existing?.DeleteValue(ValueName, throwOnMissingValue: false);
                return null;
            }

            if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath) ||
                !string.Equals(Path.GetExtension(executablePath), ".exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(executablePath), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
                return "Application executable not found or running via the .NET host";

            string command = StartupOptions.BuildAutostartCommandLine(executablePath);
            using var key = Registry.CurrentUser.CreateSubKey(runKeyPath, writable: true);
            if (key.GetValue(ValueName) as string != command)
                key.SetValue(ValueName, command, RegistryValueKind.String);
            return null;
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
    }

    private static bool DetectPackaged()
    {
        try
        {
            // 注意别写成 Windows.ApplicationModel.Package：本文件的命名空间在
            // FluentFlyoutWPF 之下，`Windows` 会先命中 FluentFlyoutWPF.Windows
            // 这个自身命名空间（CS0234）。走 using 指令解析才不会被截胡。
            _ = Package.Current.Id;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}