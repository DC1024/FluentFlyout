// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static FluentFlyout.Classes.NativeMethods;

namespace FluentFlyout.Classes.Utils;

public static class MediaPlayerData
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    internal static readonly PlayerProcessResolver Resolver = new(ResolveViaAppsFolder, EnumeratePlayers, ReadProcess, HasMainWindow);
    private static readonly ConcurrentDictionary<string, (string Title, ImageSource? Icon)> FileData = new(StringComparer.OrdinalIgnoreCase);

    public static (string, ImageSource?) GetAndCacheMediaPlayerData(string mediaPlayerId)
    {
        var player = Resolver.Resolve(mediaPlayerId);
        var path = player.Process?.Path ?? player.Registration.TargetPath;
        if (path == null) return (player.Registration.Title ?? mediaPlayerId, null);

        var file = GetFileData(path);
        return (player.Registration.Title ?? file.Title, file.Icon);
    }

    public static int? GetAndCacheProcessId(string mediaPlayerId) =>
        Resolver.Resolve(mediaPlayerId, forAction: true).Process?.Id;

    internal static void Forget(string mediaPlayerId) => Resolver.Forget(mediaPlayerId);

    private static IEnumerable<PlayerProcess> EnumeratePlayers()
    {
        using var current = Process.GetCurrentProcess();
        int session = current.SessionId;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != session) continue;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    continue; // The process exited or cannot be inspected.
                }
                if (ReadProcess(process.Id) is { } player) yield return player;
            }
        }
    }

    private static PlayerProcess? ReadProcess(int id)
    {
        // Read the path, application ID and creation time from one handle. A PID
        // alone may already refer to a different process when a player restarts.
        using var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, id);
        if (process.IsInvalid) return null;
        Span<char> path = stackalloc char[1024];
        uint length = (uint)path.Length;
        if (!QueryFullProcessImageName(process, 0, path, ref length)) return null;
        Span<char> appId = stackalloc char[256];
        uint size = (uint)appId.Length;
        string? applicationId = GetApplicationUserModelId(process, ref size, appId) == 0 && size > 1
            ? new string(appId[..((int)size - 1)]) : null;
        if (!GetProcessTimes(process, out var started, out var exited, out _, out _) || exited != 0) return null;
        return new PlayerProcess(id, started, new string(path[..(int)length]), applicationId);
    }

    private static bool HasMainWindow(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.MainWindowHandle != IntPtr.Zero;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    public static bool TryActivateMediaPlayer(string mediaPlayerId, string? mediaTitle = null)
    {
        try
        {
            var target = Resolver.Resolve(mediaPlayerId, forAction: true).Process;
            if (target == null) return false;
            using var process = Process.GetProcessById(target.Id);
            if (process.StartTime.ToFileTimeUtc() != target.StartTime) return false;

            if (IsBrowser(process.ProcessName))
                return TryActivateBrowserTab(target.Id, mediaTitle);
            IntPtr handle = process.MainWindowHandle;
            if (handle != IntPtr.Zero)
            {
                if (IsIconic(handle)) ShowWindow(handle, SW_RESTORE);
                return SetForegroundWindow(handle);
            }

            // Some tray players bring their existing window forward on a second launch.
            if (!target.IsSameInstance(ReadProcess(target.Id))) return false;
            using var launched = Process.Start(new ProcessStartInfo(target.Path) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to activate media player");
            return false;
        }
    }

    private static bool TryActivateBrowserTab(int processId, string? mediaTitle)
    {
        if (string.IsNullOrWhiteSpace(mediaTitle)) return false;
        var windows = AutomationElement.RootElement.FindAll(TreeScope.Children,
            new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, processId),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window)));

        foreach (AutomationElement window in windows)
        {
            IntPtr handle = new(window.Current.NativeWindowHandle);
            if (handle == IntPtr.Zero) continue;
            var tabs = window.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));

            foreach (AutomationElement tab in tabs)
            {
                if (!tab.Current.Name.Contains(mediaTitle, StringComparison.OrdinalIgnoreCase)) continue;
                if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern))
                    ((SelectionItemPattern)pattern).Select();
                else if (tab.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
                    ((InvokePattern)pattern).Invoke();
                else continue;

                if (IsIconic(handle)) ShowWindow(handle, SW_RESTORE);
                return SetForegroundWindow(handle);
            }
        }
        return false;
    }

    private static bool IsBrowser(string processName) =>
        processName.Equals("chrome", StringComparison.OrdinalIgnoreCase)
        || processName.Equals("msedge", StringComparison.OrdinalIgnoreCase);

    // Mixer display names are neither unique nor stable. Cache only the file
    // assets by path and never use mixer icons to infer a player PID.
    public static ImageSource? GetAndCacheProcessIcon(int processId) =>
        processId > 0 && ReadProcess(processId) is { } process ? GetFileData(process.Path).Icon : null;

    private static (string Title, ImageSource? Icon) GetFileData(string path) => FileData.GetOrAdd(path, static exe =>
    {
        string? name = null;
        try { name = FileVersionInfo.GetVersionInfo(exe).FileDescription; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            Logger.Debug(ex, "Player description unavailable");
        }
        return (string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(exe) : name, GetIconFromPath(exe));
    });

    private static ImageSource? GetIconFromPath(string exePath)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
            if (icon == null) return null;

            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());

            source.Freeze();

            return source;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves an AppUserModelId through the shell Apps folder ("shell:AppsFolder"),
    /// the same way the native media flyout does. Handles apps whose session id
    /// doesn't match their process path, e.g. Firefox-based browsers (#949).
    /// </summary>
    private static PlayerRegistration ResolveViaAppsFolder(string appUserModelId)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return default;

            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic? item = shell.NameSpace("shell:AppsFolder")?.ParseName(appUserModelId);
            if (item == null) return default;

            string name = item.Name;
            if (string.IsNullOrWhiteSpace(name)) return default;

            // desktop apps expose their start menu shortcut target, so the icon can
            // be extracted the same way as everywhere else; packaged apps don't
            // have one and keep a null icon
            var targetPath = item.ExtendedProperty("System.Link.TargetParsingPath") as string;
            if (targetPath == null || !Path.IsPathFullyQualified(targetPath)
                || !targetPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                targetPath = null;
            return new PlayerRegistration(name, targetPath);
        }
        catch
        {
            // id is not registered in the apps folder, nothing we can do
            return default;
        }
    }
}