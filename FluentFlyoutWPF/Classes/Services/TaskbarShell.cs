// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Drawing;
using System.Windows.Automation;
using static FluentFlyout.Classes.NativeMethods;

namespace FluentFlyoutWPF.Classes.Services;

internal static class TaskbarShell
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    // Explorer can replace TrayNotifyWnd without replacing its parent or the
    // monitor. A fresh child lookup is cheap and also handles recycled HWNDs.
    internal static Rectangle? GetChildBounds(nint parent, string className)
    {
        if (parent == 0) return null;
        var child = FindWindowEx(parent, 0, className, null);
        if (child == 0 || !GetWindowRect(child, out var bounds) || GetParent(child) != parent ||
            bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top)
            return null;

        return Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }

    // An empty region is intentional when there is no room. Ownership of a
    // successful region transfers to Windows, all other GDI objects stay ours.
    internal static bool TryApplyRegion(nint window, params System.Windows.Rect[] visible)
    {
        var region = CreateRectRgn(0, 0, 0, 0);
        if (region == 0) return false;
        try
        {
            foreach (var rect in visible)
            {
                if (rect.IsEmpty) continue;
                var part = CreateRectRgn((int)Math.Round(rect.Left), (int)Math.Round(rect.Top),
                    (int)Math.Round(rect.Right), (int)Math.Round(rect.Bottom));
                if (part == 0) return false;
                int result = CombineRgn(region, region, part, 2 /* RGN_OR */);
                DeleteObject(part);
                if (result == 0) return false;
            }
            if (SetWindowRgn(window, region, true) == 0) return false;
            region = 0;
            return true;
        }
        finally
        {
            if (region != 0) DeleteObject(region);
        }
    }

    internal static Task<TaskbarSnapshot?> QueryAsync(nint handle) => Task.Run(() =>
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            return Query(handle);
        }
        catch (Exception ex)
        {
            // A disappearing shell element must not fault a later layout pass.
            Logger.Warn(ex, "Unable to read taskbar controls. Will retry on the next poll.");
            return null;
        }
        finally
        {
            if (Stopwatch.GetElapsedTime(start) >= TimeSpan.FromSeconds(1))
                Logger.Warn("Slow taskbar control query.");
        }
    });

    private static TaskbarSnapshot? Query(nint handle)
    {
        // Fetch rectangles together. Never synchronously walk Explorer's UIA
        // tree on the dispatcher or issue a separate RPC for each pinned app.
        var root = AutomationElement.FromHandle(handle);
        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        cache.Add(AutomationElement.ProcessIdProperty);

        static Condition Id(string id) => new PropertyCondition(AutomationElement.AutomationIdProperty, id);
        static Condition Role(ControlType role) => new PropertyCondition(AutomationElement.ControlTypeProperty, role);
        var controls = new OrCondition(
            Id("TaskbarFrame"), Id("WidgetsButton"), Id("SystemTrayIcon"),
            Id("StartButton"), Id("SearchButton"), Id("SearchBoxButton"), Id("SearchBox"), Id("TaskViewButton"),
            new PropertyCondition(AutomationElement.ClassNameProperty, "Taskbar.TaskListButton"),
            new PropertyCondition(AutomationElement.ClassNameProperty, "TaskListButton"),
            Role(ControlType.Button), Role(ControlType.SplitButton), Role(ControlType.Edit),
            Role(ControlType.ListItem), Role(ControlType.CheckBox), Role(ControlType.TabItem),
            Role(ControlType.MenuItem), Role(ControlType.RadioButton));

        var frame = Rectangle.Empty;
        var widgets = Rectangle.Empty;
        List<Rectangle> buttons = [];
        using (cache.Activate())
        {
            foreach (AutomationElement element in root.FindAll(TreeScope.Descendants, controls))
            {
                var info = element.Cached;
                // Our widget is itself a child of the taskbar. Including its
                // playback controls would move it away from itself every poll.
                if (info.ProcessId == Environment.ProcessId || info.IsOffscreen) continue;
                var rect = info.BoundingRectangle;
                if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0 ||
                    !double.IsFinite(rect.Left + rect.Top + rect.Right + rect.Bottom)) continue;
                var bounds = Rectangle.FromLTRB((int)Math.Floor(rect.Left), (int)Math.Floor(rect.Top),
                    (int)Math.Ceiling(rect.Right), (int)Math.Ceiling(rect.Bottom));
                switch (info.AutomationId)
                {
                    case "TaskbarFrame": frame = bounds; break;
                    case "WidgetsButton": widgets = bounds; break;
                    default: buttons.Add(bounds); break;
                }
            }
        }
        // Explorer can briefly publish an empty tree while rebuilding.
        // It does not prove that the entire taskbar is free.
        return buttons.Count == 0 ? null : new TaskbarSnapshot(frame, widgets, buttons.ToArray());
    }
}