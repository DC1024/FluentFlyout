// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Classes.Settings;
using FluentFlyout.Controls;
using FluentFlyout.Lyrics.Diagnostics;
using FluentFlyout.Lyrics.Layout;
using FluentFlyoutWPF;
using FluentFlyoutWPF.Classes;
using FluentFlyoutWPF.Classes.Utils;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using static FluentFlyout.Classes.NativeMethods;

namespace FluentFlyout.Windows;

/// <summary>
/// Interaction logic for TaskbarWindow.xaml
/// </summary>
public partial class TaskbarWindow : Window
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    private const double SmallTaskbarDetectionThreshold = 40;

    private readonly DispatcherTimer _timer;
    private readonly int _nativeWidgetsPadding = 216;
    private readonly double _scale = 0.9;

    /// <summary>
    /// 歌词小组件的上限（DIP 视觉长度）——**横向专用**，也用作竖向的兜底值。
    ///
    /// 横向时是宽度上限；竖向时只是「拿不到任务栏长度时」的退路，正常路径
    /// 走 <see cref="ResolveMaxLengthDip"/> 按主轴实际长度现算。
    /// 实际定义在 <see cref="TaskbarWidgetControl.MaxLyricsWidgetLength"/>，
    /// 与 <c>MeasureDesiredWidth</c> 的默认参数共用一份。
    /// </summary>
    private const double MaxLyricsWidgetWidth = TaskbarWidgetControl.MaxLyricsWidgetLength;

    /// <summary>
    /// 任务栏占用区间的缓存有效期。
    ///
    /// <c>GetTaskbarXamlElementRect</c> 走的是跨进程 UIA 查询，单次最多等
    /// 1000ms（找元素）+ 500ms（取矩形）。<c>UpdatePosition</c> 由 1.5s 定时器
    /// 和每次换歌触发，再叠加歌词换行就是高频路径——必须缓存。
    /// 500ms 与 TaskbarLyrics 的 <c>RefreshInterval</c> 一致。
    /// </summary>
    private static readonly TimeSpan OccupiedCacheLifetime = TimeSpan.FromMilliseconds(500);

    private TaskbarOccupancySnapshot? _occupiedSnapshot;

    /// <summary>
    /// 一次任务栏占用区间的快照（物理像素，主轴坐标）。
    /// </summary>
    /// <remarks>
    /// 带 <see cref="TaskbarHandle"/> 与 <see cref="TaskbarRect"/> 是为了在
    /// 换屏、任务栏尺寸变化、Explorer 重启后**自动失效**——
    /// 这三种情况下旧的物理坐标毫无意义，而调用方不需要记得主动清缓存。
    /// </remarks>
    private readonly record struct TaskbarOccupancySnapshot(
        IntPtr TaskbarHandle,
        RECT TaskbarRect,
        bool IsVertical,
        IReadOnlyList<TaskbarInterval> Occupied,
        long Timestamp);

    private IntPtr _trayHandle;
    private AutomationElement? _widgetElement;
    private AutomationElement? _trayElement;
    private AutomationElement? _taskbarFrameElement;
    // reference to main window for flyout functions
    private MainWindow? _mainWindow;

    /// <summary>
    /// 本窗口这次要显示在哪块屏上。每次 <see cref="UpdatePosition"/> 都重新解析——
    /// 显示器随时可能被拔掉或接回来，缓存一分钟就会显示在错的屏上。
    /// </summary>
    private MonitorRef? _target;

    /// <summary>
    /// 上一次解析结果的指纹（状态 + 目标路径），只用来「变了才打日志」。
    ///
    /// 不能只比状态：<c>TargetMissing</c> 下面目标会从「2 号屏」换成主屏，
    /// 状态一样但实际落点变了，这种也必须记一条。
    /// </summary>
    private string _lastResolutionLogKey = string.Empty;

    /// <summary>上一次「目标屏没有任务栏」告警对应的设备路径，用于判重（该路径每 1.5s 会被重查一次）。</summary>
    private string? _lastMissingTaskbarWarning;

    /// <summary>当前显示器数量，供「只有一条任务栏时不用找第二块」的短路判断。</summary>
    private int _monitorCount;

    /// <summary>
    /// 待写回设置的目标（迁移 / 签名恢复的产物）。
    ///
    /// **不能在解析过程中直接写**：写设置会触发 OnChanged → 立即重排 → 又回到解析，
    /// 一圈下来多跑一整轮布局。统一在定位结束后 flush 一次。
    /// </summary>
    private MonitorRef? _targetToPersist;

    /// <summary>
    /// 上一次**排完版**时的目标设备路径，用于让 UIA/托盘句柄这类缓存跟着换屏失效。
    /// </summary>
    /// <remarks>
    /// 原来存的是设置里的序号（<c>_lastSelectedMonitor</c>），序号在插拔后可能「看起来没变
    /// 但指向了另一块屏」，缓存就不会失效。改成设备路径后语义才对齐。
    /// </remarks>
    private string? _lastPositionedTargetKey;

    private IntPtr _lastTaskbarHandle;
    private string? _lastAutomationMonitor;
    private bool _positionUpdateInProgress;

    /// <summary>
    /// 本窗口实例还没成功定位过。
    /// </summary>
    /// <remarks>
    /// 只用来放行一条 Info —— 开机失败时最需要知道的就是「到底有没有排上过版」，
    /// 而正常路径以前一个字都不写。每个窗口实例只写一次，不会刷日志。
    /// </remarks>
    private bool _logFirstPosition = true;

    /// <summary>
    /// 有一次重排请求在「正在排」的时候到达，等这一轮结束补跑一次。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 早先这里是<b>直接丢弃</b>（<c>if (_positionUpdateInProgress) return;</c>）。
    /// 丢弃在轮询时代没问题——反正 1.5s 后还会再来一次。但歌词路径是事件驱动的：
    /// 换歌/换字号那一次请求恰好落在一次 UIA 慢查询里，就会被丢掉，用户看到的是
    /// 「新宽度要等 1.5s 才生效」，而日志里一次错误都没有。
    /// </para>
    /// <para>
    /// 只补一次（标记随即清掉），所以最坏情况是「每完成一轮多跑一轮」，
    /// 不会因为上游每帧都请求而在这里堆成队列。
    /// </para>
    /// </remarks>
    private RepositionReason? _pendingRepositionReason;

    /// <summary>
    /// 整窗重排的预算计数器（R1 护栏）。
    /// </summary>
    /// <remarks>
    /// 只用于诊断：超支时打一条 Warn，带上分来源次数。它<b>不拦</b>任何一次重排——
    /// 拦下来会让小组件停在错误的尺寸上，比慢一点更糟。要减少次数得从调用方下手
    /// （见 <c>LyricsPanel.ReportDesiredWidth</c> 的竖向分支）。
    /// </remarks>
    private readonly RepositionBudget _repositionBudget = new();

    /// <summary>
    /// 预算计数器的时间基准。<see cref="RepositionBudget"/> 只收单调时间戳，
    /// 自己不看表，这样它的窗口逻辑能被单测跑到。
    /// </summary>
    private readonly long _repositionClockStart = Stopwatch.GetTimestamp();

    private bool _isClosing;

    /// <summary>
    /// 在途的 XAML 探测。每个元素最多一个，**调用方绝不等它**。
    /// </summary>
    /// <remarks>
    /// 原来是 <c>Dictionary&lt;string, Task&gt;</c>，配合 <c>Task.Wait(1000)</c> 使用。
    /// 等待发生在 UI 线程上，而本窗口是 explorer 任务栏的跨进程子窗口——
    /// 线程一堵，explorer 对我们的同步消息与 UIA 查询也只能跟着等，
    /// 表现为整条任务栏点不动、小组件也不再更新。现在改成「完成即用」。
    /// </remarks>
    private readonly Dictionary<string, Task<XamlProbeResult>> _pendingAutomationTasks = [];

    /// <summary>
    /// 上一次真正据以排版过的元素矩形，按元素名分。
    /// </summary>
    /// <remarks>
    /// 只用于判断「新拿到的矩形有没有变」。没变就不叫醒重排——
    /// 探测是 1.5s 心跳发起的，每次都重排会把重排预算吃光，小组件也会每 1.5s 抖一下。
    /// </remarks>
    private readonly Dictionary<string, Rect> _lastAppliedElementRects = [];

    /// <summary>一次 XAML 探测超过这个时长就记一条 Warn（改动前超过 1000ms 直接算超时）。</summary>
    private const int SlowAutomationQueryMs = 1000;

    /// <summary>
    /// 同一个元素两次探测之间的最小间隔。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 必须有这条：<c>UpdateUi</c> 结尾会按帧请求重排，歌词播放时一秒几十次。
    /// 改动前每次调用都在 UI 线程上等到结果，等于被动限流；改成非阻塞之后，
    /// 不去重就会变成**每帧发一轮 UIA 查询**——比原来更狠地压 explorer，
    /// 与这次修复的目的正好相反。
    /// </para>
    /// <para>
    /// 500ms 比 1.5s 的心跳更密，冷却不是瓶颈；它只是把帧驱动的洪峰削平。
    /// </para>
    /// </remarks>
    private static readonly TimeSpan ProbeCooldown = TimeSpan.FromMilliseconds(500);

    /// <summary>一次探测超过这个时长还没回来就记一条 Warn，替代原来那条 "Timeout querying…"。</summary>
    private static readonly TimeSpan StuckProbeWarnThreshold = TimeSpan.FromSeconds(5);

    /// <summary>每个元素最近一次探测的发起时刻（单调时间戳）。</summary>
    private readonly Dictionary<string, long> _lastProbeStarted = [];

    /// <summary>
    /// 一次探测的结果。<see cref="ElapsedMs"/> 用来保留「查询变慢」这条信号——
    /// 以前它是 <c>Timeout querying…</c> 告警，改成非阻塞之后这条信息不能丢。
    /// </summary>
    private readonly record struct XamlProbeResult(bool Found, Rect Rect, AutomationElement? Element, long ElapsedMs);

    private static readonly TimeSpan NormalUpdateInterval = TimeSpan.FromMilliseconds(1500); // slow auto-update for display changes
    private static readonly TimeSpan RetryUpdateInterval = TimeSpan.FromMilliseconds(400);

    private GlobalSystemMediaTransportControlsSessionPlaybackStatus? _lastPlaybackStatus;
    private DispatcherTimer? _autoHideTimer;

    public TaskbarWindow()
    {
        // Initialize WPF text services before the widget is parented to Explorer's taskbar.
        // Otherwise opening its first context menu can enter TSF while the taskbar is handling input.
        try
        {
            _ = InputMethod.Current.HandwritingState;
        }
        catch (COMException ex)
        {
            Logger.Warn(ex, "Failed to initialize text services before creating the taskbar widget");
        }

        WindowHelper.SetNoActivate(this);
        InitializeComponent();
        WindowHelper.SetTopmost(this);

        // Set DataContext for bindings
        DataContext = SettingsManager.Current;

        _timer = new DispatcherTimer();
        _timer.Interval = NormalUpdateInterval;
        _timer.Tick += (s, e) => UpdatePosition(RepositionReason.Timer);
        _timer.Start();

        Show();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource source = (HwndSource)PresentationSource.FromDependencyObject(this);
        source.AddHook(WindowProc);

        // Don't wait for Loaded (it may be delayed after display changes): parent the widget to the taskbar right away.
        EnsureTaskbarChildStyle(source.Handle);
    }

    private static bool ParentToTaskbar(IntPtr windowHandle, IntPtr taskbarHandle)
    {
        IntPtr previous = SetParent(windowHandle, taskbarHandle);
        return previous != IntPtr.Zero || GetParent(windowHandle) == taskbarHandle;
    }

    private static void EnsureTaskbarChildStyle(IntPtr handle)
    {
        int style = GetWindowLong(handle, GWL_STYLE);
        if ((style & WS_CHILD) == 0)
            SetWindowLong(handle, GWL_STYLE, (style & ~WS_POPUP) | WS_CHILD);
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg is WM_DPICHANGED or WM_DPICHANGED_AFTERPARENT)
        {
            // WPF processes WM_DPICHANGED itself. Refresh placement after that layout
            // pass; PMv2 child windows receive the AFTERPARENT variant instead.
            Dispatcher.BeginInvoke(() =>
            {
                InvalidateMeasure();
                InvalidateArrange();
                InvalidateVisual();
                UpdateLayout();
                UpdatePosition(RepositionReason.Dpi);
            }, DispatcherPriority.Loaded);
        }

        // Some interface mods may collect information from all windows associated with the taskbar,
        // causing the widget and the entire taskbar to freeze.
        // For example, Nilesoft Shell and "Click on empty taskbar space" from Windhawk.
        // Therefore, we are preventing the propagation of this message.
        // Also prevents the widget from blocking taskbar's message processing, which is another source of freezes.
        switch (msg)
        {
            case 0x003D: // WM_GETOBJECT (Sent by Microsoft UI Automation to obtain information about an accessible object contained in a server application)
            case 0x0018: // WM_SHOWWINDOW
            case 0x0046: // WM_WINDOWPOSCHANGING - Triggers during alt-tabs, window changes
            case 0x0083: // WM_NCCALCSIZE - Can trigger layout storms
            case 0x0281: // WM_IME_SETCONTEXT - IME conflicts
            case 0x0282: // WM_IME_NOTIFY
                handled = true;
                return IntPtr.Zero;

                // Handle other known harmless messages that are sent when FluentFlyout starts, Windows locks, etc.
                // Needs testing
                //case 0x0047:
                //case 0x02B1:
                //case 0x001E:
                //case 0x0164:
                //case 0xC25F:
                //    handled = true;
                //    return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_isClosing && !MainWindow.DisplayChanging && !MainWindow.ExplorerRestarting)
            SetupWindow();
        _mainWindow = (MainWindow)Application.Current.MainWindow;
        Widget.SetMainWindow(_mainWindow);

        // 窗口重建（Explorer 重启 / 换屏 / 改设置）后必须重新把歌词态推回去：
        // 新建的 Widget 是全新实例，IsLyricsMode 默认 false，
        // 不推的话用户会看到「歌词设置是开的，但任务栏只剩标题」。
        //
        // **不能走 _mainWindow.ApplyLyricsSettings()**：本窗口的 Show() 在
        // 构造函数最后一行，Loaded 会在构造函数返回**之前**同步触发，
        // 那一刻 MainWindow.taskbarWindow 还是旧值（或被置成了 null），
        // 于是 ApplyLyricsSettings 里的 `taskbarWindow?.Widget` 拿到 null 直接返回。
        // 这里直接对**自己**的 Widget 操作，不依赖那个字段的赋值时机。
        var active = _mainWindow.ApplyLyricsSettingsTo(Widget);
        _mainWindow.UpdateLyricsTrayMenu(active);

        // 对齐方式切换会改变歌词的宽度策略（非左对齐时撑满可用预算），
        // 必须无条件重排一次。不能靠 1.5s 的定时器兜底：那期间用户
        // 已经把「居中」点下去了，看到的却还是左对齐，会以为设置没生效。
        Widget.WidgetWidthStrategyChanged += (_, _) =>
            Dispatcher.BeginInvoke(() => UpdatePosition(RepositionReason.WidthStrategy), DispatcherPriority.Background);
    }

    /// <summary>
    /// 解析「这次该显示在哪块屏」，顺便把迁移/重连的产物排进待写队列。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 每次定位都重新解析，不做缓存：显示器可能在两次 tick 之间被拔掉或接回来，
    /// 缓存住「上一次的结论」就等于把 bug 换个地方藏。
    /// </para>
    /// <para>
    /// **不在这里写设置**。写 <c>TaskbarWidgetTargetMonitorId</c> 会触发
    /// <c>OnChanged → 立即重排</c>，而此刻我们正在定位流程中间，会重入整套布局。
    /// 需要落盘的结论先放进 <see cref="_targetToPersist"/>，等这一轮排完再 flush。
    /// </para>
    /// </remarks>
    private MonitorRef? ResolveTarget()
    {
        var monitors = MonitorUtil.GetMonitorRefs();
        _monitorCount = monitors.Count;

        var settings = SettingsManager.Current;
        var resolution = MonitorTargetResolver.Resolve(
            monitors,
            settings.TaskbarWidgetTargetMonitorId,
            settings.TaskbarWidgetTargetMonitorSignature,
            settings.TaskbarWidgetSelectedMonitor);

        LogResolution(resolution);
        QueueTargetPersistIfNeeded(resolution);

        _target = resolution.Target;
        return _target;
    }

    /// <summary>
    /// 只有「解析出来的目标」和「设置里存的」不一致时才排队写回。
    /// </summary>
    /// <remarks>
    /// <see cref="MonitorResolution.ShouldPersistTarget"/> 说「这次结论值得记住」，
    /// 但值没变就没必要写——写同样的值虽然不会触发通知（<c>SetProperty</c> 会挡），
    /// 但每个 tick 都走一遍字符串比较比走一遍设置写入便宜得多。
    /// </remarks>
    private void QueueTargetPersistIfNeeded(MonitorResolution resolution)
    {
        if (!resolution.ShouldPersistTarget || resolution.Target is not { } target)
            return;

        var settings = SettingsManager.Current;
        bool changed =
            !string.Equals(settings.TaskbarWidgetTargetMonitorId, target.DevicePath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(settings.TaskbarWidgetTargetMonitorSignature, target.Signature, StringComparison.OrdinalIgnoreCase);

        if (changed)
            _targetToPersist = target;
    }

    /// <summary>
    /// 把 <see cref="_targetToPersist"/> 落到设置里。只在「这一轮已经排完版」之后调用。
    /// </summary>
    private void FlushPendingTargetPersist()
    {
        if (_targetToPersist is not { } target)
            return;

        _targetToPersist = null;

        var settings = SettingsManager.Current;
        if (string.Equals(settings.TaskbarWidgetTargetMonitorId, target.DevicePath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(settings.TaskbarWidgetTargetMonitorSignature, target.Signature, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Logger.Info($"Persisting taskbar widget target display: '{target.FriendlyName}' ({target.DevicePath})");

        // 先写签名再写主键：主键的 OnChanged 会立刻触发一次重排，
        // 那一刻签名必须已经就位，否则模糊重连会读到上一条记录。
        settings.TaskbarWidgetTargetMonitorSignature = target.Signature;
        settings.TaskbarWidgetTargetMonitorId = target.DevicePath;
    }

    /// <summary>解析结果变化时才打日志，避免 1.5s 一条把日志刷满。</summary>
    private void LogResolution(MonitorResolution resolution)
    {
        string path = resolution.Target?.DevicePath ?? string.Empty;
        string key = $"{resolution.Status}|{path}";

        if (string.Equals(_lastResolutionLogKey, key, StringComparison.Ordinal))
            return;

        _lastResolutionLogKey = key;

        string name = resolution.Target?.FriendlyName ?? "none";

        switch (resolution.Status)
        {
            case MonitorResolutionStatus.TargetMissing:
                // 这是「不再静默换屏」的关键：用户选的那块屏不在了，控件临时回主屏，
                // 但设置里的选择**保留着**（ShouldPersistTarget 为 false），插回来自动恢复。
                Logger.Warn($"Saved taskbar widget display is not connected; showing on '{name}' until it returns.");
                break;

            case MonitorResolutionStatus.RecoveredBySignature:
                Logger.Info($"Taskbar widget display re-identified by signature: '{name}' ({path}).");
                break;

            case MonitorResolutionStatus.MigratedFromIndex:
                Logger.Info($"Taskbar widget display migrated from legacy index to '{name}' ({path}).");
                break;

            case MonitorResolutionStatus.NoMonitors:
                Logger.Warn("No monitors reported yet; taskbar widget keeps the main taskbar.");
                break;

            default:
                Logger.Debug($"Taskbar widget display resolved to '{name}' ({resolution.Status}).");
                break;
        }
    }

    /// <summary>这条任务栏是不是在目标显示器上。</summary>
    /// <remarks>
    /// 比 <c>devicePath</c> 而不是 <c>deviceId</c>（<c>\\.\DISPLAY1</c>）：后者只是 GDI 名字，
    /// 两块同型号屏在换线/换口后可能互换，而设备接口路径带着接口实例，不会。
    /// </remarks>
    private static bool IsTaskbarOnMonitor(IntPtr taskbarHandle, MonitorRef target)
    {
        if (taskbarHandle == IntPtr.Zero)
            return false;

        var monitor = MonitorUtil.GetMonitor(taskbarHandle);
        return !string.IsNullOrEmpty(monitor.devicePath) &&
               string.Equals(monitor.devicePath, target.DevicePath, StringComparison.OrdinalIgnoreCase);
    }

    private IntPtr GetSelectedTaskbarHandle(out bool isMainTaskbarSelected)
    {
        var selectedMonitor = ResolveTarget();
        isMainTaskbarSelected = true;

        // Get the main taskbar and check if it is on the selected monitor.
        var mainHwnd = FindWindow("Shell_TrayWnd", null);
        if (selectedMonitor is null || IsTaskbarOnMonitor(mainHwnd, selectedMonitor))
            return mainHwnd;

        if (_monitorCount == 1)
            return mainHwnd;

        isMainTaskbarSelected = false;
        if (_monitorCount == 2)
        {
            var hwnd = FindWindow("Shell_SecondaryTrayWnd", null);
            if (IsTaskbarOnMonitor(hwnd, selectedMonitor))
            {
                return hwnd;
            }
            else
            {
                // 「在所有显示器上显示任务栏」被关掉时本来就没有副栏，
                // 这是系统设置而不是缺陷——但目标屏上确实没有可挂的栏，得留痕。
                WarnMissingTaskbarOnTarget(selectedMonitor);
                isMainTaskbarSelected = true;
                return mainHwnd;
            }
        }

        // If there are more than two monitors, we will need to enumerate all existing windows
        // to find all Shell_SecondaryTrayWnd among them.

        IntPtr secondHwnd = IntPtr.Zero;
        StringBuilder className = new(256); // 256 is the maximum class name length
        IntPtr checkWindowClass(IntPtr wnd)
        {
            // 必须 ToString() 比较：StringBuilder.Equals(string) 走的是 object.Equals，
            // 永远返回 false —— 旧写法在 3 块屏以上时一次都匹配不到，直接退回主屏。
            if (GetClassName(wnd, className, className.Capacity) > 0 &&
                className.ToString() == "Shell_SecondaryTrayWnd" &&
                IsTaskbarOnMonitor(wnd, selectedMonitor))
            {
                return wnd;
            }
            return IntPtr.Zero;
        }

        // Get the threadId of the main taskbar and check all windows created in the same thread.
        // This is very fast, but in some cases Shell_TrayWnd and other Shell_SecondaryTrayWnd's may be created in different threads.
        // Actually, I couldn't achieve that kind of behavior.
        if (mainHwnd != IntPtr.Zero)
        {
            uint threadId = GetWindowThreadProcessId(mainHwnd, IntPtr.Zero);
            EnumThreadWindows(threadId, (wnd, param) =>
            {
                secondHwnd = checkWindowClass(wnd);
                if (secondHwnd != IntPtr.Zero)
                    return false; // stop

                return true;
            }, IntPtr.Zero);

            if (secondHwnd != IntPtr.Zero)
                return secondHwnd;
        }

        // If for some reason the taskbars were created in different threads or simply could not be found,
        // we try to find them among all existing windows.
        EnumWindows((wnd, param) =>
        {
            secondHwnd = checkWindowClass(wnd);
            if (secondHwnd != IntPtr.Zero)
                return false; // stop

            return true;
        }, IntPtr.Zero);

        if (secondHwnd != IntPtr.Zero)
            return secondHwnd;

        WarnMissingTaskbarOnTarget(selectedMonitor);
        isMainTaskbarSelected = true;
        return mainHwnd;
    }

    /// <summary>
    /// 目标屏上没有可挂的任务栏时留一条日志，**同一块屏只留一次**。
    /// </summary>
    /// <remarks>
    /// 这条路径由 1.5s 定时器反复走到，不判重的话日志会被刷满，
    /// 真正有用的信息反而被埋掉。
    /// </remarks>
    private void WarnMissingTaskbarOnTarget(MonitorRef target)
    {
        if (string.Equals(_lastMissingTaskbarWarning, target.DevicePath, StringComparison.OrdinalIgnoreCase))
            return;

        _lastMissingTaskbarWarning = target.DevicePath;
        Logger.Warn($"No taskbar found on target display '{target.FriendlyName}'; falling back to the main taskbar.");
    }

    private void SetupWindow()
    {
        try
        {
            var interop = new WindowInteropHelper(this);
            IntPtr taskbarWindowHandle = interop.Handle;

            //Background = _hitTestTransparent; // ensures that non-content areas also trigger MouseEnter event

            IntPtr taskbarHandle = GetSelectedTaskbarHandle(out bool isMainTaskbarSelected);
            ResetTaskbarCachesIfTaskbarChanged(taskbarHandle);

            // This prevents the window from trying to float above the taskbar as a separate entity
            EnsureTaskbarChildStyle(taskbarWindowHandle);
            if (!IsWindow(taskbarHandle) || !ParentToTaskbar(taskbarWindowHandle, taskbarHandle))
            {
                _timer.Interval = RetryUpdateInterval;
                ShowWindow(taskbarWindowHandle, 0 /*SW_HIDE*/);
                return;
            }

            // 开机早期 taskbarHandle 很可能是 0（窗口比任务栏先创建），
            // 这一行是唯一能在事后区分「挂上了 / 挂空了」的记录。
            Logger.Info(
                $"Taskbar widget attached: taskbar=0x{taskbarHandle.ToInt64():X}, " +
                $"main={isMainTaskbarSelected}");

            CalculateAndSetPosition(
                taskbarHandle, taskbarWindowHandle, isMainTaskbarSelected, RepositionReason.Startup);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Taskbar Widget error during setup");
        }
    }

    /// <summary>
    /// Hides the widget and detaches it from the Explorer taskbar so closing it never
    /// runs against a taskbar window that is being destroyed or rebuilt.
    /// </summary>
    internal void DetachFromTaskbar()
    {
        _isClosing = true;
        _timer.Stop();
        Widget.StopPlaybackProgress();

        try
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero || !IsWindow(handle))
                return;

            ShowWindow(handle, 0 /*SW_HIDE*/);
            Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to hide Taskbar Widget before display change");
        }
    }

    private void UpdateWindowRegion(IntPtr windowHandle, params Rect[] rects)
    {
        if (!IsWindow(windowHandle))
            return;

        IntPtr rgn = CreateRectRgn(0, 0, 0, 0);
        foreach (var r in rects)
        {
            // make sure rect is not empty - happens when setting elements to collapsed
            if (r == Rect.Empty)
                continue;

            IntPtr newRgn = CreateRectRgn((int)r.Left, (int)r.Top, (int)r.Right, (int)r.Bottom);
            if (newRgn == IntPtr.Zero)
            {
                Logger.Error($"Taskbar Widget error during CreateRectRgn({(int)r.Left}, {(int)r.Top}, {(int)r.Right}, {(int)r.Bottom}).");
                goto on_error;
            }

            if (CombineRgn(rgn, rgn, newRgn, 2 /*RGN_OR*/) == 0)
            {
                Logger.Error($"Taskbar Widget error during CombineRgn. Combined regions: {string.Join(", ", rects.Select(i => $"RECT({(int)i.Left}, {(int)i.Top}, {(int)i.Right}, {(int)i.Bottom})"))}");
                DeleteObject(newRgn);
                goto on_error;
            }

            DeleteObject(newRgn);
        }

        if (SetWindowRgn(windowHandle, rgn, true) == 0)
        {
            Logger.Error($"Taskbar Widget error during SetWindowRgn.");
            goto on_error;
        }

        // Simple debugging to display the window region:
#if false
        var whiteRect = WidgetCanvas.Children.Cast<FrameworkElement>().FirstOrDefault(e => e.Name == "test_border");
        if (whiteRect == null)
        {
            whiteRect = new System.Windows.Shapes.Rectangle() { Name = "test_border", Width = 20000, Height = 20000, Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Black) };
            WidgetCanvas.Children.Add(whiteRect);
            Canvas.SetLeft(whiteRect, -10000);
            Canvas.SetTop(whiteRect, -10000);
        }
#endif

        return;

on_error:

// All regions that were not sent without errors to SetWindowRgn must be destroyed manually
        DeleteObject(rgn);
        if (SetWindowRgn(windowHandle, IntPtr.Zero, true) == 0)
            Logger.Error("Taskbar Widget error during window region reset.");
    }

    /// <summary>
    /// 这一轮重排是被谁叫起来的。只用于诊断统计（见 <see cref="RepositionBudget"/>）。
    /// </summary>
    /// <remarks>
    /// 分来源而不是只数总数，是因为「超了」这个事实本身不足以定位问题：
    /// 定时器心跳是既有的固定开销（1.5s → 40 次/分），真正会失控的是事件驱动的
    /// 那几路。日志里带上来源次数，才看得出该去改谁。
    /// </remarks>
    private enum RepositionReason
    {
        /// <summary>1.5s 定时器心跳。属于基线，不计入预算。</summary>
        Timer,

        /// <summary>歌词/对齐等宽度策略变化（<c>WidgetWidthStrategyChanged</c>）。</summary>
        WidthStrategy,

        /// <summary>DPI 变化（<c>WM_DPICHANGED</c>）。</summary>
        Dpi,

        /// <summary>用户换了目标显示器。</summary>
        Target,

        /// <summary>媒体信息更新（<c>UpdateUi</c> 结尾）。</summary>
        MediaUi,

        /// <summary>窗口初次装配（<c>SetupWindow</c>）。</summary>
        Startup,

        /// <summary>
        /// XAML 探测拿到的元素矩形变了，补一次重排（见 <c>ScheduleRepositionAfterProbe</c>）。
        /// </summary>
        /// <remarks>
        /// 单列一项是为了让预算告警能区分「谁在频繁请求」：这条来源本应极其罕见，
        /// 一旦它出现在 <c>Summarize()</c> 的前排，说明元素矩形在反复抖动。
        /// </remarks>
        WidgetProbe,
    }

    private void UpdatePosition(RepositionReason reason = RepositionReason.Timer)
    {
        RecordReposition(reason);

        if (_isClosing || MainWindow.ExplorerRestarting || MainWindow.DisplayChanging)
            return;

        // Check premium status before allowing widget to be displayed
        if (!SettingsManager.Current.TaskbarWidgetEnabled || !SettingsManager.Current.IsPremiumUnlocked)
            return;

        try
        {
            var interop = new WindowInteropHelper(this);
            IntPtr taskbarHandle = GetSelectedTaskbarHandle(out bool isMainTaskbarSelected);

            // The taskbar is being rebuilt after a display change; touching it now can freeze Explorer.
            if (taskbarHandle == IntPtr.Zero || !IsWindow(taskbarHandle))
                return;

            ResetTaskbarCachesIfTaskbarChanged(taskbarHandle);

            if (interop.Handle == IntPtr.Zero)
            {
                if (MainWindow.ExplorerRestarting)
                {
                    Logger.Info("Skipping TaskbarWindow recovery during Explorer restart");
                    return;
                }

                _timer.Stop();

                Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        _mainWindow?.RecreateTaskbarWindow();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex, "Failed to signal MainWindow to recover Taskbar Widget window");
                    }
                }, DispatcherPriority.Background);

                return;
            }

            // If the Taskbar was not found during initialization or another taskbar was selected,
            // then we need to set the Taskbar as the Parent here.
            if (GetParent(interop.Handle) != taskbarHandle)
            {
                EnsureTaskbarChildStyle(interop.Handle);
                if (ParentToTaskbar(interop.Handle, taskbarHandle))
                {
                    _timer.Interval = NormalUpdateInterval;
                }
                else
                {
                    // Explorer rejects the re-parenting (error 87) for several seconds after a display change.
                    // Recreating the window doesn't help and only restarts the wait, so retry quickly with this one.
                    _timer.Interval = RetryUpdateInterval;
                    // don't leave an unparented widget visible at the screen's top-left
                    ShowWindow(interop.Handle, 0);
                    return;
                }
            }

            if (taskbarHandle != IntPtr.Zero && interop.Handle != IntPtr.Zero)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosing || MainWindow.DisplayChanging || MainWindow.ExplorerRestarting ||
                        !IsWindow(taskbarHandle) || !IsWindow(interop.Handle) || _lastTaskbarHandle != taskbarHandle)
                        return;

                    CalculateAndSetPosition(taskbarHandle, interop.Handle, isMainTaskbarSelected, reason);
                }, DispatcherPriority.Background);
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Taskbar Widget error during position update");
        }
    }

    /// <summary>
    /// 记一次重排；超预算时打一条带分来源次数的 Warn。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 只报不拦（见 <see cref="_repositionBudget"/> 的说明）。每分钟一条的上限
    /// 由 <see cref="RepositionBudget.TryBeginViolationReport"/> 保证——超支之后
    /// 每一帧都可能继续超支，不节流会把日志刷满，真正的第一条反而找不到。
    /// </para>
    /// <para>
    /// 计数点在<b>入口</b>而不是 <c>SetWindowPos</c> 处：早退的那些调用
    /// （窗口关闭中、Explorer 重启中、设置里没开）同样代表「有人在不停请求」，
    /// 而那正是要抓的东西。代价是这条计数比真实落地次数略高，可接受——
    /// 它的用途是发现回归，不是计费。
    /// </para>
    /// </remarks>
    private void RecordReposition(RepositionReason reason)
    {
        var now = Stopwatch.GetElapsedTime(_repositionClockStart);
        var overBudget = _repositionBudget.Hit(
            now,
            reason.ToString(),
            baseline: reason == RepositionReason.Timer);

        if (!overBudget || !_repositionBudget.TryBeginViolationReport(now))
        {
            return;
        }

        Logger.Warn(
            $"Taskbar widget repositioned {_repositionBudget.Summarize()}. " +
            "Frequent repositioning includes UIA queries and SetWindowPos, which can stall the taskbar " +
            "on machines running UI mods (Nilesoft Shell / Windhawk). Check the lyric frame path first.");
    }

    private void ResetTaskbarCachesIfTaskbarChanged(IntPtr taskbarHandle)
    {
        var selectedMonitor = _target?.DevicePath;
        if (_lastTaskbarHandle == taskbarHandle && string.Equals(_lastAutomationMonitor, selectedMonitor, StringComparison.OrdinalIgnoreCase))
            return;

        _lastTaskbarHandle = taskbarHandle;
        _lastAutomationMonitor = selectedMonitor;
        _trayHandle = IntPtr.Zero;
        _widgetElement = null;
        _trayElement = null;
        _taskbarFrameElement = null;
        _pendingAutomationTasks.Clear();
        // 换了任务栏，上一次据以排版的矩形就不再可比——
        // 不清掉的话新任务栏第一次探测出的矩形会被当成「没变」，重排被白白抑制。
        _lastAppliedElementRects.Clear();
        _lastProbeStarted.Clear();
    }

    /// <summary>
    /// 缓存（托盘句柄 / UIA 元素）是不是还属于「当前这个目标屏」。
    /// </summary>
    /// <remarks>
    /// 换屏后这些句柄全部失效：<c>TrayNotifyWnd</c> 是任务栏的子窗口，
    /// UIA 元素挂在 `taskbarHandle` 下面，父窗口变了旧引用就指向另一条栏。
    /// 用设备路径比较而不是设置里的序号——序号插拔后可能「看起来没变但指向了另一块屏」。
    /// </remarks>
    private bool IsPositionedForCurrentTarget()
    {
        return string.Equals(_lastPositionedTargetKey, _target?.DevicePath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 设置里的目标显示器变了：立刻按新目标重排，不等 1.5s 定时器。
    /// </summary>
    /// <remarks>
    /// 刻意**不走** <c>MainWindow.UpdateTaskbar</c>：那条路会顺手重刷一遍媒体 UI
    /// （标题/封面/按钮），切换屏幕时完全没必要，还会在没在播放时把文字刷成 <c>-</c>。
    /// </remarks>
    public void ApplyTargetChange()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(ApplyTargetChange, DispatcherPriority.Send);
            return;
        }

        UpdatePosition(RepositionReason.Target);
    }

    /// <summary>
    /// Explorer 恢复之后叫醒一次重排，别干等下一个 1.5s 心跳。
    /// </summary>
    /// <remarks>
    /// 由 <c>MainWindow</c> 在放开 <c>ExplorerRestarting</c> 闸门时调用。
    /// 闸门关闭期间 <see cref="UpdatePosition"/> 全部早退，这里补的就是那一段空窗——
    /// 不补的话小组件要等到下一次心跳才回来，用户看到的是「explorer 好了但它还不在」。
    /// </remarks>
    internal void ResumeAfterExplorerRecovery()
    {
        if (_isClosing)
            return;

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(ResumeAfterExplorerRecovery, DispatcherPriority.Send);
            return;
        }

        UpdatePosition(RepositionReason.Startup);
    }

    private void CalculateAndSetPosition(
        IntPtr taskbarHandle,
        IntPtr taskbarWindowHandle,
        bool isMainTaskbarSelected,
        RepositionReason reason)
    {
        // Prevent overlapping updates - if a previous update is still running
        // (e.g. waiting for an automation query timeout), remember the request
        // and replay it once after this pass instead of dropping it.
        if (_positionUpdateInProgress)
        {
            _pendingRepositionReason = reason;
            return;
        }

        _positionUpdateInProgress = true;

        try
        {
            // get DPI scaling
            double dpiScale = GetDpiForWindow(taskbarHandle) / 96.0;

            // Guard against invalid DPI (e.g. during explorer restart when handle is stale)
            if (dpiScale <= 0 || !IsWindow(taskbarHandle) || !IsWindow(taskbarWindowHandle))
            {
                // 以前这里是静默 return。代价是：开机时若任务栏还没出现
                // （GetDpiForWindow(0) 恒为 0），窗口既不定位也不留痕，
                // 用户报「偶尔开机不启动」时日志里一片空白，无从复盘。
                // 消息刻意保持一致，好让 NLog 的 whenRepeated 把它压成一条 + 重复计数。
                Logger.Warn($"Taskbar widget skipped positioning: taskbar handle not ready (taskbar=0x{taskbarHandle.ToInt64():X}).");
                return;
            }

            // Get Taskbar dimensions
            RECT taskbarRect;

            if (!SettingsManager.Current.LegacyTaskbarWidthEnabled)
            {
                // first, try to find the Taskbar.TaskbarFrame element in the XAML
                // this should give us the actual bounds of the taskbar, excluding invisible margins on some Windows configurations
                (bool success, Rect result) = GetTaskbarFrameRect(taskbarHandle);
                if (success)
                {
                    taskbarRect = new RECT
                    {
                        Left = (int)result.Left,
                        Top = (int)result.Top,
                        Right = (int)result.Right,
                        Bottom = (int)result.Bottom
                    };
                }
                else
                {
                    // fallback to GetWindowRect if we fail to get the frame bounds for some reason
                    GetWindowRect(taskbarHandle, out taskbarRect);
                }
            }
            else
            {
                // legacy method - GetWindowRect on the entire taskbar, which includes invisible margins on some Windows configurations
                GetWindowRect(taskbarHandle, out taskbarRect);
            }

            int taskbarHeight = taskbarRect.Bottom - taskbarRect.Top;
            int taskbarWidth = taskbarRect.Right - taskbarRect.Left;

            // Vertical taskbar support: rotate and reposition widget when taskbar is taller than wide
            bool isVertical = taskbarHeight > taskbarWidth;
            double taskbarCrossSize = (isVertical ? taskbarWidth : taskbarHeight) / dpiScale;
            bool isSmallTaskbar = taskbarCrossSize < SmallTaskbarDetectionThreshold;
            int containerWidth = taskbarWidth;
            int containerHeight = taskbarHeight;

            Widget.SetSmallTaskbarMode(isSmallTaskbar);
            TaskbarVisualizer.SetSmallTaskbarMode(isSmallTaskbar);

            // Following SetWindowPos will set the position relative to the parent window,
            // so those coordinates need to be converted.
            POINT containerPos = new() { X = taskbarRect.Left, Y = taskbarRect.Top };
            ScreenToClient(taskbarHandle, ref containerPos);

            // Apply using SetWindowPos (Bypassing WPF layout engine).
            // HWND_TOP keeps this child window at the top of the taskbar's child z-order:
            // Explorer's taskbar XAML content bridge (Windows.UI.Composition.DesktopWindowContentBridge)
            // spans the whole taskbar and otherwise ends up above this window, hiding the widget.
            // Do NOT pass SWP_NOZORDER here, it would turn hWndInsertAfter into a no-op.
            SetWindowPos(taskbarWindowHandle, HWND_TOP,
                     containerPos.X, containerPos.Y,
                     containerWidth, containerHeight,
                     SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS | SWP_SHOWWINDOW);
            var wRect = PositionWidget(taskbarHandle, taskbarRect, dpiScale, isMainTaskbarSelected, isVertical);
            var vRect = PositionVisualizer(taskbarHandle, taskbarRect, dpiScale, isMainTaskbarSelected, isVertical);

            UpdateWindowRegion(taskbarWindowHandle, wRect, vRect);

            if (_logFirstPosition)
            {
                _logFirstPosition = false;
                Logger.Info(
                    $"Taskbar widget positioned (first time for this window): reason={reason}, " +
                    $"origin=({containerPos.X},{containerPos.Y}), size={containerWidth}x{containerHeight}, " +
                    $"widget={wRect}, visualizer={vRect}");
            }

            // 这一轮已经排完版，目标才算「真正生效」——UIA/托盘句柄缓存以它为失效依据。
            _lastPositionedTargetKey = _target?.DevicePath;

            // 迁移/签名重连的产物在这里落地（不能放在解析里，会重入布局）。
            FlushPendingTargetPersist();
        }
        finally
        {
            _positionUpdateInProgress = false;

            // 这一轮期间到达的请求在这里补跑一次。放在 finally 里而不是 try 尾部：
            // 中途 return（DPI 无效、句柄失效）时同样有「新状态没落地」的问题。
            if (_pendingRepositionReason is { } pending)
            {
                _pendingRepositionReason = null;

                Dispatcher.BeginInvoke(
                    () => ReplayPendingReposition(pending),
                    DispatcherPriority.Background);
            }
        }
    }

    /// <summary>
    /// 补跑上一轮期间被挡下的那次重排。
    /// </summary>
    /// <remarks>
    /// 走 <see cref="UpdatePosition"/> 的常规入口而不是直接调
    /// <see cref="CalculateAndSetPosition"/>：中间可能隔着一次换屏，句柄与目标
    /// 都得重新解析。补跑本身也会被计入预算计数——它确实又排了一次。
    /// </remarks>
    private void ReplayPendingReposition(RepositionReason reason)
    {
        if (_isClosing)
        {
            return;
        }

        UpdatePosition(reason);
    }

    /// <summary>
    /// 竖向任务栏是否贴在屏幕**左**边缘。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 判据是「任务栏离显示器哪条竖边更近」：贴着屏幕边的任务栏与那一边的
    /// 间距恒为 0，与对侧的距离则是屏幕宽度。不拿窗口坐标直接和 0 比，
    /// 是因为副屏可以处在负坐标区（左侧的副屏 <c>Left</c> 是负数）。
    /// </para>
    /// <para>
    /// 拿不到显示器信息时返回 false，也就是保持改动前的行为（按右侧处理）。
    /// 这条回退是刻意的：镜像只影响排版朝向，判断不出来时宁可不翻，
    /// 也不要让一整块歌词在边界情况下每隔 1.5 秒来回翻一次。
    /// </para>
    /// </remarks>
    private static bool IsTaskbarFlushLeft(IntPtr taskbarHandle, RECT taskbarRect)
    {
        if (taskbarHandle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var monitor = MonitorUtil.GetMonitor(taskbarHandle);
            var area = monitor.monitorArea;

            if (area.IsEmpty || area.Width <= 0)
            {
                return false;
            }

            // 判据本身在 Core 里（WidgetPlacement.IsFlushLeft）：多显示器时左侧屏幕的
            // x 是负的，按符号判会全反，只能比「离哪边更近」。这里只负责拿显示器信息。
            return WidgetPlacement.IsFlushLeft(
                taskbarRect.Left,
                taskbarRect.Right,
                area.Left,
                area.Right);
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to resolve which side the taskbar is docked to; keeping vertical lyrics unmirrored.");
            return false;
        }
    }

    private Rect PositionWidget(IntPtr taskbarHandle, RECT taskbarRect, double dpiScale, bool isMainTaskbarSelected, bool isVertical)
    {
        if (!SettingsManager.Current.TaskbarWidgetEnabled)
            return Rect.Empty;

        bool isTaskbarOnLeft = isVertical && IsTaskbarFlushLeft(taskbarHandle, taskbarRect);
        Widget.SetVerticalMode(isVertical, isTaskbarOnLeft);

        // 竖排歌词的左右镜像必须在这里定：任务栏贴左侧时主列要贴屏幕边缘，
        // 而不是继续贴屏幕中间（真机反馈的「左侧方向不对」）。
        // 必须在 CalculateSize / MeasureDesiredWidth 之前写入——那两个方法
        // 会读面板长度，而长度由列数决定，列的位置由这个标志决定。
        Widget.SetVerticalMirror(isTaskbarOnLeft);

        int taskbarHeight = taskbarRect.Bottom - taskbarRect.Top;
        int taskbarWidth = taskbarRect.Right - taskbarRect.Left;

        // 先按「理想宽度」算一遍，再去实测任务栏可用区间，
        // 用区间长度作为上限重算。见 ComputeWidgetBudget。
        var budget = ComputeWidgetBudget(taskbarHandle, taskbarRect, dpiScale, isVertical);

        // Calculate widget size
        var (logicalWidth, logicalHeight) = Widget.CalculateSize(dpiScale, budget);

        int physicalWidth = (int)(logicalWidth * dpiScale * _scale);
        int physicalHeight = (int)(logicalHeight * dpiScale);

        // Apply orientation transform
        Widget.LayoutTransform = isVertical ? new System.Windows.Media.RotateTransform(90) : null;
        Widget.RenderTransform = System.Windows.Media.Transform.Identity;

        // On a vertical taskbar the widget is rotated 90°, so the axes flip:
        //   primarySize = taskbarHeight, positioning runs along Y
        //   physicalWidth  = visual extent along primary axis (logical width = visual height after rotation)
        //   physicalHeight = visual extent along cross axis   (logical height = visual width after rotation)
        //
        // 次轴居中与轴对调留在下面交给 WidgetPlacement.Resolve——那段是纯算术，
        // 四种方向 × 三档 DPI 由 Core 单测精确断言。本机摆不出竖向任务栏
        // （见文档 7.2.6），不抽出来就没有任何一条断言能碰到「左/右」这两列。
        int primarySize = isVertical ? taskbarHeight : taskbarWidth;

        // Primary axis position (calculated per-case below)
        int primaryPos = 0;

        switch (SettingsManager.Current.TaskbarWidgetPosition)
        {
            case 0: // near start (left for horizontal, top for vertical)
                primaryPos = 20;

                // 先定锚点，再让出频谱的宽度。**顺序不能反**：
                // 下面 padding 分支是赋值（primaryPos = …）而不是累加，
                // 先加偏移会被它覆盖掉，频谱就正好盖在 Widgets 按钮上。
                // 频谱与歌词同时打开时这条路径每次更新都会走到。
                if (SettingsManager.Current.TaskbarWidgetPadding)
                {
                    try
                    {
                        // find widget button in XAML
                        (bool found, Rect nativeWidgetRect) = GetTaskbarWidgetRect(taskbarHandle);

                        // Accept only if the native Widgets button is in the start half of the taskbar
                        bool inStartHalf = isVertical
                            ? nativeWidgetRect.Bottom < (taskbarRect.Top + taskbarRect.Bottom) / 2.0
                            : nativeWidgetRect.Right < (taskbarRect.Left + taskbarRect.Right) / 2.0;

                        if (found && inStartHalf)
                        {
                            // Convert absolute screen position to relative position within taskbar
                            primaryPos = isVertical
                                ? (int)(nativeWidgetRect.Bottom - taskbarRect.Top) + 2
                                : (int)(nativeWidgetRect.Right - taskbarRect.Left) + 2;
                        }
                    }
                    catch (Exception ex)
                    {
                        // fallback to default padding
                        Logger.Warn(ex, "Failed to get Widgets button position.");
                        primaryPos += _nativeWidgetsPadding + 2;
                    }
                }

                if (SettingsManager.Current.TaskbarVisualizerEnabled && SettingsManager.Current.TaskbarVisualizerPosition == 0)
                    primaryPos += (int)(TaskbarVisualizer.Width * dpiScale) + 4;

                break;

            case 1: // center of the taskbar
                primaryPos = (primarySize - physicalWidth) / 2;

                if (SettingsManager.Current.TaskbarVisualizerEnabled)
                    if (SettingsManager.Current.TaskbarVisualizerPosition == 0)
                        primaryPos += (int)(TaskbarVisualizer.Width * dpiScale) / 2 + 4;
                    else
                        primaryPos -= (int)(TaskbarVisualizer.Width * dpiScale) / 2 - 4;
                break;

            case 2: // near end (right for horizontal, bottom for vertical)
                try
                {
                    if (SettingsManager.Current.TaskbarVisualizerEnabled && SettingsManager.Current.TaskbarVisualizerPosition == 1)
                        primaryPos -= (int)(TaskbarVisualizer.Width * dpiScale) - 4;

                    // Horizontal only: try to position next to native Widgets button on the end side
                    if (!isVertical && SettingsManager.Current.TaskbarWidgetPadding)
                    {
                        try
                        {
                            // find widget button in XAML
                            (bool found, Rect nativeWidgetRect) = GetTaskbarWidgetRect(taskbarHandle);

                            // make sure it's on the right side, otherwise ignore (widget might be to the left)
                            if (found && nativeWidgetRect.Left > (taskbarRect.Left + taskbarRect.Right) / 2.0)
                            {
                                // Convert absolute screen position to relative position within taskbar
                                primaryPos += (int)(nativeWidgetRect.Left - taskbarRect.Left) - 1 - physicalWidth;
                                break;
                            }
                        }
                        catch (Exception ex) // catch exception when getting widget position
                        {
                            Logger.Warn(ex, "Failed to get Widgets button position.");
                        }
                    }

                    // try to position next to system tray
                    if (!isMainTaskbarSelected)
                    {
                        // find secondary tray with automation
                        (bool found, Rect trayRect) = GetSystemTrayRect(taskbarHandle);

                        if (found)
                        {
                            // Convert absolute screen position to relative position within taskbar
                            double trayOffset = isVertical
                                ? trayRect.Top - taskbarRect.Top
                                : trayRect.Left - taskbarRect.Left;
                            primaryPos += (int)trayOffset - physicalWidth - (isVertical ? 2 : 1);
                            break;
                        }
                    }
                    else
                    {
                        // Primary taskbar: for vertical, try automation first (more reliable on ExplorerPatcher)
                        if (isVertical)
                        {
                            (bool trayFound, Rect trayAutomationRect) = GetSystemTrayRect(taskbarHandle);
                            if (trayFound && trayAutomationRect.Top >= taskbarRect.Top)
                            {
                                primaryPos += (int)(trayAutomationRect.Top - taskbarRect.Top) - physicalWidth - 2;
                                break;
                            }
                        }

                        // Primary taskbar: TrayNotifyWnd (original approach for horizontal, fallback for vertical)
                        if (_trayHandle == IntPtr.Zero || !IsPositionedForCurrentTarget())
                            _trayHandle = FindWindowEx(taskbarHandle, IntPtr.Zero, "TrayNotifyWnd", null);

                        if (_trayHandle != IntPtr.Zero)
                        {
                            GetWindowRect(_trayHandle, out RECT trayWndRect);
                            // Convert absolute screen position to relative position within taskbar
                            double trayOffset = isVertical
                                ? trayWndRect.Top - taskbarRect.Top
                                : trayWndRect.Left - taskbarRect.Left;

                            // For vertical: validate the tray is in the lower half of the taskbar
                            if (!isVertical || trayOffset > taskbarHeight / 2)
                            {
                                primaryPos += (int)trayOffset - physicalWidth - (isVertical ? 2 : 6); // trayOffset isn't 100% accurate, so we subtract a few pixels
                                break;
                            }
                        }
                        else if (!isVertical)
                        {
                            // TrayNotifyWnd not found on horizontal: fallback to right alignment,
                            // since we are aligning to the right side and know the size of the taskbar.
                            primaryPos += taskbarWidth - physicalWidth - 20;
                            break;
                        }
                    }

                    // Final fallback: place near the end of the taskbar
                    primaryPos += primarySize - physicalWidth - 20;
                }
                catch (Exception ex)
                {
                    // Fallback to left alignment
                    Logger.Warn(ex, "Failed to get System Tray position.");
                    primaryPos = isVertical ? primarySize - physicalWidth - 20 : 20;
                }
                break;
        }

        primaryPos += SettingsManager.Current.TaskbarWidgetManualPadding;

        // 画布坐标（DIP）：竖向时主轴走 Top、次轴居中走 Left，横向相反。
        // 屏幕占位矩形在竖向要换宽高——旋转只发生在渲染层，屏幕不知道这回事。
        var placement = WidgetPlacement.Resolve(
            taskbarWidth,
            taskbarHeight,
            isVertical,
            physicalWidth,
            physicalHeight,
            primaryPos,
            dpiScale);

        Canvas.SetLeft(Widget, placement.CanvasLeft);
        Canvas.SetTop(Widget, placement.CanvasTop);
        Widget.Width = physicalWidth / dpiScale;
        Widget.Height = physicalHeight / dpiScale;

        return new Rect(placement.RectX, placement.RectY, placement.RectWidth, placement.RectHeight);
    }

    /// <summary>
    /// 算出小组件这块占位「最多能用多宽」，单位是 **DIP 视觉宽度**
    /// （与 <c>_nativeWidgetsPadding = 216</c> 同一坐标系）。
    ///
    /// 这是 P3-8/P3-9 的核心：把「与原生小组件等宽」这个硬编码常量，
    /// 换成「先问自己要多大，再问任务栏给不给」的两遍流程。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 为什么是两遍：区间依赖宽度（要放多宽才知道能塞进哪个缝），
    /// 宽度又依赖区间（能塞多宽才知道放多大）。这个环不能靠迭代解，
    /// 因为第二遍只会把宽度**改小**——一旦变小，原来找到的缝只会更宽松，
    /// 不需要重新求位置。所以一遍「理想宽度 → 求缝」，一遍「缝长 → 压宽度」即可。
    /// </para>
    /// <para>
    /// 三种情况刻意分开处理，避免「为了新功能牺牲老行为」：
    /// </para>
    /// <list type="bullet">
    /// <item>非歌词模式：直接返回 <c>null</c>，<c>CalculateSize</c> 走原来的 216 常量，
    /// 行为与改动前逐像素一致。</item>
    /// <item>歌词模式但拿不到占用区间（UIA 失败 / 托盘元素不存在）：返回
    /// <see cref="MaxLyricsWidgetWidth"/>（480，与 <c>desiredDip</c> 取小），
    /// 比 216 宽但仍是个有界值。**按主轴现算的自适应上限不参与这条退路**，
    /// 理由见下方 <c>fallbackWidth</c> 的注释。</item>
    /// <item>歌词模式且拿到区间：返回实测可用长度，且**不超过**理想宽度。</item>
    /// </list>
    /// <para>
    /// <b>单位换算点只有一处</b>：交给 <see cref="TaskbarWidthBudget.Resolve"/> 前乘
    /// <c>dpiScale</c> 换成物理像素，出来后除回去。这个函数之外的所有宽度
    /// 都是 DIP 视觉宽度——包括 <see cref="MaxLyricsWidgetWidth"/>。
    /// 所有降级判定与算术都在 <see cref="TaskbarWidthBudget"/> 里，
    /// 这里只负责取数，便于单测覆盖。
    /// </para>
    /// </remarks>
    /// <returns>DIP 视觉宽度上限；<c>null</c> 表示「不参与避让，用原有常量」。</returns>
    private double? ComputeWidgetBudget(IntPtr taskbarHandle, RECT taskbarRect, double dpiScale, bool isVertical)
    {
        if (!Widget.IsLyricsMode || !double.IsFinite(dpiScale) || dpiScale <= 0)
        {
            return null;
        }

        // 任务栏主轴长度，换算到「相对任务栏左上角的物理像素」，
        // 与 UIA 返回的矩形同一坐标系。
        //
        // 必须先求它：竖向的「能占多长」上限是按它现算的，不是常量。
        var taskbarLength = isVertical
            ? taskbarRect.Bottom - taskbarRect.Top
            : taskbarRect.Right - taskbarRect.Left;

        var maxLengthDip = ResolveMaxLengthDip(taskbarLength, dpiScale, isVertical);
        var desiredDip = Math.Min(Widget.MeasureDesiredWidth(maxLengthDip), maxLengthDip);

        if (taskbarLength <= 0 || !double.IsFinite(desiredDip) || desiredDip <= 0)
        {
            return MaxLyricsWidgetWidth;
        }

        // 频谱与歌词同时开时，频谱要占的那一段必须从预算里扣掉。
        //
        // 它不是「障碍物」而是「同伴」：PositionVisualizer 永远把它贴在小组件
        // 旁边（见 PositionWidget 里 +Width+4 的偏移），所以只要向避让算法
        // 多要 84+4，扣回来就是歌词自己的宽度。若把它当固定区间塞进
        // occupied，避让算法会把「小组件自己现在占的地方」当成禁区，
        // 宽度会逐帧萎缩（详见 GetOccupiedIntervals 的 remarks）。
        var visualizerExtraDip = SettingsManager.Current.TaskbarVisualizerEnabled
            ? TaskbarVisualizer.Width + 4
            : 0;

        var occupied = GetOccupiedIntervals(taskbarHandle, taskbarRect, isVertical);

        // 进避让算法前统一换成物理像素：UIA 与 GetWindowRect 都是物理坐标，
        // 而 desiredDip / MaxLyricsWidgetWidth 是 DIP 视觉宽度。
        // 这个换算是本函数唯一的单位边界，进出各一次。
        //
        // fallbackWidth 刻意仍是 480，**不跟着竖向上限变大**：它表示
        // 「一个空隙都塞不进去 / 占用区未知」时退回的有界常量。那种情况下
        // 任务栏已经没有空间了，退回一个更大的值只会压到托盘图标上。
        // 它同样不预先扣频谱宽度——扣在下面统一做，于是退路下歌词实际拿
        // 480−88=392：频谱在场时把 480 全给歌词，加 84 就会顶到托盘。
        var budget = TaskbarWidthBudget.Resolve(
            desiredWidth: (desiredDip + visualizerExtraDip) * dpiScale,
            fallbackWidth: MaxLyricsWidgetWidth * dpiScale,
            taskbarLength: taskbarLength,
            preferredStart: ResolvePreferredStart(taskbarLength),
            occupied: occupied);

        switch (budget.Outcome)
        {
            case WidthBudgetOutcome.NoUsableGap:
                Logger.Debug(
                    "Lyrics widget has no usable taskbar gap (length={0}, desired={1}px); falling back to bounded width {2} DIP.",
                    taskbarLength, desiredDip * dpiScale, MaxLyricsWidgetWidth);
                break;

            case WidthBudgetOutcome.OccupancyUnknown:
                Logger.Debug(
                    "Taskbar occupancy unknown; lyrics widget falls back to bounded width {0} DIP.",
                    MaxLyricsWidgetWidth);
                break;
        }

        // 换回 DIP 视觉宽度。budget.Width 是物理像素，而 CalculateSize 的预算
        // 是「乘过 _scale 的视觉宽度」，所以只除 dpiScale，不除 _scale。
        //
        // 再扣掉上面多要的频谱宽度。扣完可能不足 100 DIP（任务栏挤到极限），
        // 那时歌词只剩一条细缝——这比让它压到托盘图标上要好。
        var widthDip = (budget.Width / dpiScale) - visualizerExtraDip;

        return Math.Max(widthDip, 0);
    }

    /// <summary>
    /// 歌词块「能占多长/多宽」的上限（DIP 视觉宽度）。
    ///
    /// 横向：固定 <see cref="MaxLyricsWidgetWidth"/>（480）。横向超长的句子
    /// 会走滚动（见 <c>LyricsPanel</c> 的跑马灯逻辑），不需要把块做大；
    /// 而 480 正好挡住任务栏中部的应用按钮。
    ///
    /// 竖向：**按任务栏实际主轴长度现算**（<see cref="LyricsVerticalLayout.ResolveMaxMainAxisLength"/>）。
    /// 这个值决定一句能同时看到几个字：超出的部分照样排出来、靠面板沿主轴
    /// 平移带进视口（见 <c>LyricsPanel.VerticalScroll.cs</c>），但视口本身
    /// 还是越宽越好读——4K 竖屏主轴两千多 DIP，继续用 480 会让长句多滚一大截。
    /// </summary>
    /// <param name="taskbarLength">任务栏主轴长度（物理像素）。</param>
    private static double ResolveMaxLengthDip(double taskbarLength, double dpiScale, bool isVertical)
    {
        if (!isVertical || taskbarLength <= 0 || !double.IsFinite(dpiScale) || dpiScale <= 0)
        {
            return MaxLyricsWidgetWidth;
        }

        return LyricsVerticalLayout.ResolveMaxMainAxisLength(taskbarLength / dpiScale);
    }

    /// <summary>
    /// 期望起点，用来在多个空隙里挑「最符合用户设置的那个」。
    ///
    /// <see cref="TaskbarFreeSpaceLayout.TryPlace"/> 用哨兵值表达「越靠前越好」
    /// 和「越靠后越好」，正好对应 <c>TaskbarWidgetPosition</c> 的 0 和 2；
    /// 居中则给真实中点。
    /// </summary>
    private static double ResolvePreferredStart(double taskbarLength)
    {
        return SettingsManager.Current.TaskbarWidgetPosition switch
        {
            0 => -1,                      // near start：越靠前越好
            2 => taskbarLength + 1,       // near end：越靠后越好
            _ => taskbarLength / 2,       // center
        };
    }

    /// <summary>
    /// 取任务栏上已被占用的区间（主轴坐标，相对任务栏左上角的物理像素）。
    ///
    /// 返回 <c>null</c> 表示「不知道」——与「知道且为空」是两回事，
    /// 调用方必须区别对待，否则一次 UIA 超时就会让歌词盖住托盘。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 只取两块：Widgets 按钮与系统托盘。任务栏上的应用按钮不取——
    /// 那是用户正在用的东西，UIA 逐个枚举几十个按钮的代价远超收益，
    /// 而 <see cref="TaskbarFreeSpaceLayout"/> 的 <c>safetyGap</c> 已经
    /// 保证不会贴到相邻元素上。
    /// </para>
    /// <para>
    /// <b>频谱刻意不在这里</b>，尽管它也是我们画的。避让算法只能处理
    /// 「固定障碍物」，而频谱永远被 <see cref="PositionVisualizer"/> 贴在
    /// 小组件边上——把它当障碍物会形成正反馈：本帧小组件宽 W，频谱就在
    /// 它右侧，于是下一帧的空隙变成「W − safetyGap」，再下一帧又少 8……
    /// 宽度会逐帧萎缩到下限再跳回 480，表现为一条慢速抖动。
    /// 正确做法是把它当「同伴」：长度从预算里扣（见
    /// <see cref="ComputeWidgetBudget"/> 的 <c>visualizerExtraDip</c>），
    /// 而不是作为禁区把空隙切开。
    /// </para>
    /// <para>
    /// 缓存 500ms。这两块位置的查询全部走跨进程 UIA，单次最坏 1.5s；
    /// <c>UpdatePosition</c> 由 1.5s 定时器 + 每次换歌 + 歌词换行触发，
    /// 不缓存会直接把任务栏拖死（见落点文档 3.1 节）。
    /// </para>
    /// </remarks>
    private IReadOnlyList<TaskbarInterval>? GetOccupiedIntervals(IntPtr taskbarHandle, RECT taskbarRect, bool isVertical)
    {
        var now = Stopwatch.GetTimestamp();

        if (_occupiedSnapshot is { } cached &&
            cached.TaskbarHandle == taskbarHandle &&
            cached.IsVertical == isVertical &&
            cached.TaskbarRect.Left == taskbarRect.Left &&
            cached.TaskbarRect.Top == taskbarRect.Top &&
            cached.TaskbarRect.Right == taskbarRect.Right &&
            cached.TaskbarRect.Bottom == taskbarRect.Bottom &&
            Stopwatch.GetElapsedTime(cached.Timestamp, now) < OccupiedCacheLifetime)
        {
            return cached.Occupied;
        }

        var occupied = new List<TaskbarInterval>(2);
        var anyQuerySucceeded = false;

        // Widgets 按钮
        if (TryGetOccupiedInterval(() => GetTaskbarWidgetRect(taskbarHandle), taskbarRect, isVertical, out var widgetInterval))
        {
            occupied.Add(widgetInterval);
            anyQuerySucceeded = true;
        }

        // 系统托盘
        if (TryGetOccupiedInterval(() => GetSystemTrayRect(taskbarHandle), taskbarRect, isVertical, out var trayInterval))
        {
            occupied.Add(trayInterval);
            anyQuerySucceeded = true;
        }

        if (!anyQuerySucceeded)
        {
            // 两块 UIA 查询全失败：视为「不知道」。注意**不写缓存**——
            // 下一次调用立刻重试，而不是把「未知」缓存 500ms。
            _occupiedSnapshot = null;
            return null;
        }

        _occupiedSnapshot = new TaskbarOccupancySnapshot(
            taskbarHandle, taskbarRect, isVertical, occupied, now);

        return occupied;
    }

    /// <summary>
    /// 把一次 UIA 元素查询结果转成主轴区间。
    ///
    /// 元素可能落在任务栏外（副屏任务栏上的托盘有时报出主屏坐标），
    /// 这种情况按「查询失败」处理而不是塞一个越界区间进去——
    /// <see cref="TaskbarFreeSpaceLayout"/> 会裁掉越界部分，
    /// 但裁剩的碎片会让空隙判断变得莫名其妙。
    /// </summary>
    private static bool TryGetOccupiedInterval(
        Func<(bool found, Rect rect)> query,
        RECT taskbarRect,
        bool isVertical,
        out TaskbarInterval interval)
    {
        interval = default;

        try
        {
            var (found, rect) = query();
            if (!found || rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0)
            {
                return false;
            }

            if (isVertical)
            {
                var start = rect.Top - taskbarRect.Top;
                var end = rect.Bottom - taskbarRect.Top;
                if (end <= 0 || start >= taskbarRect.Bottom - taskbarRect.Top)
                {
                    return false;
                }

                interval = new TaskbarInterval(start, end);
            }
            else
            {
                var start = rect.Left - taskbarRect.Left;
                var end = rect.Right - taskbarRect.Left;
                if (end <= 0 || start >= taskbarRect.Right - taskbarRect.Left)
                {
                    return false;
                }

                interval = new TaskbarInterval(start, end);
            }

            return true;
        }
        catch (Exception ex)
        {
            // 这里不记 Warn：UIA 在任务栏刷新期间失败是常态，
            // 每 500ms 一条 Warn 会把日志刷满。
            Logger.Debug(ex, "Failed to query taskbar element bounds for occupancy.");
            return false;
        }
    }

    private Rect PositionVisualizer(IntPtr taskbarHandle, RECT taskbarRect, double dpiScale, bool isMainTaskbarSelected, bool isVertical)
    {
        if (!SettingsManager.Current.TaskbarVisualizerEnabled)
            return Rect.Empty;

        // Rotate visualizer 90° on vertical taskbar so it fits the slim width
        TaskbarVisualizer.LayoutTransform = isVertical ? new System.Windows.Media.RotateTransform(90) : null;

        int taskbarHeight = taskbarRect.Bottom - taskbarRect.Top;
        int taskbarWidth = taskbarRect.Right - taskbarRect.Left;

        // TaskbarVisualizer.Height (40) is the cross-axis extent for both orientations:
        //   horizontal: actual height = 40, centered vertically (-1 to match native element alignment)
        //   vertical:   visual width after rotation = 40, centered horizontally
        int crossSize = isVertical ? taskbarWidth : taskbarHeight;
        int crossOffset = isVertical ? 0 : -1; // -1 aligns with native taskbar elements on horizontal
        int crossPos = (crossSize - (int)(TaskbarVisualizer.Height * dpiScale)) / 2 + crossOffset;

        // TaskbarVisualizer.Width (84) is the primary-axis extent for both orientations:
        //   horizontal: actual width = 84
        //   vertical:   visual height after rotation = 84
        // Position adjacent to the widget along the primary axis
        double widgetPrimaryStart = isVertical ? Canvas.GetTop(Widget) : Canvas.GetLeft(Widget);
        int primaryPos;

        switch (SettingsManager.Current.TaskbarVisualizerPosition)
        {
            case 0: // before widget (left for horizontal, above for vertical)
                primaryPos = (int)(widgetPrimaryStart * dpiScale) - (int)(TaskbarVisualizer.Width * dpiScale);
                break;

            case 1: // after widget (right for horizontal, below for vertical)
                // Widget.Width holds the logical width; after 90° rotation its visual height = Widget.Width * dpiScale
                primaryPos = (int)(widgetPrimaryStart * dpiScale) + (int)(Widget.Width * dpiScale);
                break;

            default:
                primaryPos = 0;
                break;
        }

        // Set visualizer position within canvas
        // primaryPos → left (horizontal) or top (vertical); crossPos → top (horizontal) or left (vertical)
        Canvas.SetLeft(TaskbarVisualizer, (isVertical ? crossPos : primaryPos) / dpiScale);
        Canvas.SetTop(TaskbarVisualizer, (isVertical ? primaryPos : crossPos) / dpiScale);

        // After 90° LayoutTransform the visual bounding rect has swapped dimensions
        double rectW = isVertical ? TaskbarVisualizer.Height * dpiScale : TaskbarVisualizer.Width * dpiScale;
        double rectH = isVertical ? TaskbarVisualizer.Width * dpiScale : TaskbarVisualizer.Height * dpiScale;
        return new Rect(Canvas.GetLeft(TaskbarVisualizer) * dpiScale, Canvas.GetTop(TaskbarVisualizer) * dpiScale, rectW, rectH);
    }

    public void UpdateUi(string title, string artist, BitmapImage? icon, GlobalSystemMediaTransportControlsSessionPlaybackStatus? playbackStatus, GlobalSystemMediaTransportControlsSessionPlaybackControls? playbackControls = null, ImageSource? mediaPlayerIcon = null)
    {
        if (_isClosing) return;

        // Check premium status - hide widget if not unlocked
        if ((!SettingsManager.Current.TaskbarWidgetEnabled || !SettingsManager.Current.IsPremiumUnlocked))
        {
            Widget.StopPlaybackProgress();
            if (_timer.IsEnabled) // pause timer to save resources
                _timer.Stop();

            Dispatcher.Invoke(() =>
            {
                Visibility = Visibility.Collapsed;
            });
            return;
        }

        // Autohide - Widget hides when playback is paused
        _lastPlaybackStatus = playbackStatus;

        bool hideWhilePaused = SettingsManager.Current.TaskbarWidgetAutoHide
            && playbackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

        if ((SettingsManager.Current.TaskbarWidgetAutoHide))
        {
            // Media events arrive on arbitrary threads. A DispatcherTimer is bound to the dispatcher of the thread
            // that creates it, so one created on a thread without a message loop never ticks and, being kept in
            // _autoHideTimer, blocks every later hide timer. Keep all of this on the UI thread.
            Dispatcher.Invoke(() =>
            {
                if (playbackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    _autoHideTimer?.Stop();
                    _autoHideTimer = null;

                    Visibility = Visibility.Visible;
                }
                // Start delayed hide (not needed if the widget is already hidden)
                else if (_autoHideTimer == null && Visibility == Visibility.Visible)
                {
                    var localTimer = new DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(750)
                    };

                    localTimer.Tick += (s, e) =>
                    {
                        localTimer.Stop();
                        if (_autoHideTimer != localTimer) return;
                        _autoHideTimer = null;

                        if (SettingsManager.Current.TaskbarWidgetAutoHide &&
                            _lastPlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        {
                            Visibility = Visibility.Collapsed;
                        }
                    };

                    _autoHideTimer = localTimer;
                    localTimer.Start();
                }
            });
        }

        if (!_timer.IsEnabled)
            _timer.Start();

        // Delegate UI update to widget control
        Widget.UpdateUi(title, artist, icon, playbackStatus, playbackControls, mediaPlayerIcon);

        // Update position after UI change
        Dispatcher.BeginInvoke(() => UpdatePosition(RepositionReason.MediaUi), DispatcherPriority.Background);

        // Don't re-show a widget that auto-hide has hidden: updates for paused/closed sessions
        // (e.g. another, filtered-out app being paused) must not make it flash up again
        if (!hideWhilePaused)
        {
            Dispatcher.Invoke(() =>
            {
                // Turning off auto-hide also invalidates a pending pause timer.
                if (!SettingsManager.Current.TaskbarWidgetAutoHide)
                {
                    _autoHideTimer?.Stop();
                    _autoHideTimer = null;
                }
                Visibility = Visibility.Visible;
            });
        }
    }

    internal bool WantsPlaybackProgress => !_isClosing && SettingsManager.Current is
    {
        TaskbarWidgetEnabled: true,
        IsPremiumUnlocked: true,
        TaskbarWidgetSeekbarMode: 1 or 2
    };

    public void RefreshAppVolumeTooltip()
    {
        Widget.RefreshAppVolumeTooltip();
    }

    /// <summary>
    /// 取任务栏里某个 XAML 元素的屏幕矩形。**永不阻塞调用线程。**
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这套查询必须跨进程进到 explorer 的 XAML 树，慢起来没有上限：开机、解锁、
    /// 显示器重新协商这些时刻 explorer 的 UI 线程本身就忙，UIA 往返能耗上秒级。
    /// 早先的写法是 <c>Task.Run</c> + <c>Wait(1000)</c> / <c>Wait(500)</c>——
    /// 查询在后台跑，**但等待发生在 dispatcher 线程上**。而本窗口是任务栏的
    /// 跨进程子窗口，我们的线程被堵住时 explorer 发来的同步消息、以及它回查
    /// 我们这棵子树的 UIA，都只能跟着等 → 整条任务栏点不动、小组件也不再更新。
    /// 这正是用户报的那个现象。
    /// </para>
    /// <para>
    /// 现在分三步：没在途的就起一个（不等）、在途且没做完就按「这轮拿不到」处理、
    /// 在途且做完了就收割。收割到**变化过的**矩形才叫醒一次重排，所以稳态下
    /// 每 1.5s 仍是每元素一次查询——与改动前完全相同的流量，只是不再有同步等待。
    /// </para>
    /// </remarks>
    private (bool, Rect) GetTaskbarXamlElementRect(IntPtr taskbarHandle, ref AutomationElement? elementCache, string elementName)
    {
        if (taskbarHandle == IntPtr.Zero)
            return (false, Rect.Empty);

        // reset if monitor changed
        if (!IsPositionedForCurrentTarget())
        {
            elementCache = null;
            _lastAppliedElementRects.Remove(elementName);
        }

        try
        {
            if (_pendingAutomationTasks.TryGetValue(elementName, out var pending))
            {
                if (!pending.IsCompleted)
                {
                    // 卡住的探测必须留痕：以前这种情况会打印 "Timeout querying…"，
                    // 现在只是「等它做完」，但 UIA 真卡死时不能一声不响。
                    // 每个元素最多一个在途，所以不会堆积线程；任务栏换掉时缓存整体清空。
                    if (_lastProbeStarted.TryGetValue(elementName, out var stuckSince) &&
                        Stopwatch.GetElapsedTime(stuckSince) >= StuckProbeWarnThreshold)
                    {
                        Logger.Warn("Taskbar XAML element query is still pending: " + elementName);
                    }

                    // 有上一轮的结果就先用着：直接返回「拿不到」会让调用方退回无偏移的位置，
                    // 播放中每帧一来，小组件就在「按 Widgets 按钮偏移」和「x=20」之间来回跳。
                    if (TryGetCachedElementRect(elementName, out var duringProbe))
                        return (true, duringProbe);

                    return (false, Rect.Empty);
                }

                _pendingAutomationTasks.Remove(elementName);

                XamlProbeResult result;
                try
                {
                    result = pending.GetAwaiter().GetResult();
                }
                catch (ElementNotAvailableException)
                {
                    // element became stale, reset cache
                    elementCache = null;
                    _lastAppliedElementRects.Remove(elementName);
                    Logger.Warn("Taskbar XAML element became stale, resetting cache: " + elementName);
                    return (false, Rect.Empty);
                }
                catch (COMException ex)
                {
                    elementCache = null;
                    _lastAppliedElementRects.Remove(elementName);
                    Logger.Warn(ex, "COM error retrieving taskbar XAML element Rect: " + elementName);
                    return (false, Rect.Empty);
                }

                elementCache = result.Element;

                if (result.ElapsedMs >= SlowAutomationQueryMs)
                {
                    // 以前这条是 "Timeout querying…"。不阻塞之后它仍然是有用的信号：
                    // 查询变慢说明 explorer 那边在忙，接下来大概率还会慢。
                    Logger.Warn("Taskbar XAML element query was slow: " + elementName);
                }

                if (!result.Found || result.Rect == Rect.Empty)
                {
                    elementCache = null; // widget shown before but most likely disabled now
                    _lastAppliedElementRects.Remove(elementName);
                    return (false, Rect.Empty);
                }

                if (!_lastAppliedElementRects.TryGetValue(elementName, out var lastApplied) || lastApplied != result.Rect)
                {
                    _lastAppliedElementRects[elementName] = result.Rect;
                    ScheduleRepositionAfterProbe();
                }

                return (true, result.Rect);
            }

            long probeStarted = Stopwatch.GetTimestamp();
            if (_lastProbeStarted.TryGetValue(elementName, out var previousProbe) &&
                Stopwatch.GetElapsedTime(previousProbe, probeStarted) < ProbeCooldown)
            {
                // 冷却中：不发新查询，沿用上一轮结果（没有就按拿不到处理）。
                if (TryGetCachedElementRect(elementName, out var cooled))
                    return (true, cooled);

                return (false, Rect.Empty);
            }

            _lastProbeStarted[elementName] = probeStarted;
            StartElementProbe(taskbarHandle, elementName, elementCache);
        }
        catch (Exception ex)
        {
            elementCache = null; // reset cache on error
            _lastAppliedElementRects.Remove(elementName);
            Logger.Error(ex, "Error retrieving taskbar XAML element Rect: " + elementName);
        }

        return (false, Rect.Empty);
    }

    /// <summary>上一次**据以排版过**的矩形。用于探测在途/冷却期间顶替返回值。</summary>
    private bool TryGetCachedElementRect(string elementName, out Rect rect) =>
        _lastAppliedElementRects.TryGetValue(elementName, out rect);

    /// <summary>
    /// 起一次 XAML 探测，**不等结果**。每个元素同时最多一个在途。
    /// </summary>
    /// <remarks>
    /// 找元素与取边界合成一个任务而不是两段：合成之后「冷启动到拿到矩形」只需
    /// 一次收割，不会像原来那样中间还要再等一轮心跳。
    /// </remarks>
    private void StartElementProbe(IntPtr taskbarHandle, string elementName, AutomationElement? knownElement)
    {
        long started = Stopwatch.GetTimestamp();

        _pendingAutomationTasks[elementName] = Task.Run(() =>
        {
            AutomationElement? element = knownElement;

            if (element is null)
            {
                var root = AutomationElement.FromHandle(taskbarHandle);
                element = root.FindFirst(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, elementName));
            }

            if (element is null)
                return new XamlProbeResult(false, Rect.Empty, null, ElapsedMilliseconds(started));

            return new XamlProbeResult(true, element.Current.BoundingRectangle, element, ElapsedMilliseconds(started));
        });
    }

    private static long ElapsedMilliseconds(long startedTimestamp) =>
        (long)Stopwatch.GetElapsedTime(startedTimestamp).TotalMilliseconds;

    /// <summary>
    /// 探测拿到**变化过的**矩形之后叫醒一次重排。
    /// </summary>
    /// <remarks>
    /// 这是「事件驱动」替代「同步等待」的落点：以前调用方在 UI 线程上等结果，
    /// 拿到矩形的代价是锁住线程；现在结果什么时候到、什么时候补一次。
    /// 不会失控——只有矩形变了才走到这里，而稳态下矩形不变。
    /// </remarks>
    private void ScheduleRepositionAfterProbe()
    {
        if (_isClosing)
            return;

        Dispatcher.BeginInvoke(
            () =>
            {
                if (!_isClosing)
                    UpdatePosition(RepositionReason.WidgetProbe);
            },
            DispatcherPriority.Background);
    }

    /// <summary>
    /// Attempts to locate the Windows taskbar widgets button and retrieves its bounding rectangle.
    /// </summary>
    /// <returns>A tuple where the first value indicates whether the widgets button was found (<see langword="true"/> if found;
    /// otherwise, <see langword="false"/>), and the second value is the bounding rectangle of the button if found, or
    /// <see cref="Rect.Empty"/> if not found.</returns>
    private (bool, Rect) GetTaskbarWidgetRect(IntPtr taskbarHandle)
    {
        return GetTaskbarXamlElementRect(taskbarHandle, ref _widgetElement, "WidgetsButton");
    }

    private (bool, Rect) GetSystemTrayRect(IntPtr taskbarHandle)
    {
        return GetTaskbarXamlElementRect(taskbarHandle, ref _trayElement, "SystemTrayIcon");
    }

    private (bool, Rect) GetTaskbarFrameRect(IntPtr taskbarHandle)
    {
        return GetTaskbarXamlElementRect(taskbarHandle, ref _taskbarFrameElement, "TaskbarFrame");
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosing = true;
        _timer.Stop();
        _autoHideTimer?.Stop();
        _autoHideTimer = null;
        Widget.StopPlaybackProgress();
        _widgetElement = null;
        _trayElement = null;
        _taskbarFrameElement = null;
        _pendingAutomationTasks.Clear();
        _lastAppliedElementRects.Clear();
        _lastProbeStarted.Clear();
        base.OnClosed(e);
    }
}