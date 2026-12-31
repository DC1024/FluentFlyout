// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Classes.Settings;
using FluentFlyout.Controls;
using FluentFlyout.Lyrics.Diagnostics;
using FluentFlyout.Lyrics.Layout;
using FluentFlyoutWPF;
using FluentFlyoutWPF.Classes;
using FluentFlyoutWPF.Classes.Services;
using FluentFlyoutWPF.Classes.Utils;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using static FluentFlyout.Classes.NativeMethods;
using PixelRect = System.Drawing.Rectangle;

namespace FluentFlyout.Windows;

/// <summary>
/// Interaction logic for TaskbarWindow.xaml
/// </summary>
public partial class TaskbarWindow : Window
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    private const double SmallTaskbarDetectionThreshold = 40;

    private readonly DispatcherTimer _timer;
    private readonly double _scale = 0.9;

    /// <summary>
    /// 歌词小组件的上限（DIP 视觉长度）——**横向专用**，也用作竖向的兜底值。
    ///
    /// 横向时是宽度上限；竖向时只是「拿不到任务栏长度时」的退路，正常路径
    /// 由 LyricsVerticalLayout 按主轴实际长度现算。
    /// 实际定义在 <see cref="TaskbarWidgetControl.MaxLyricsWidgetLength"/>，
    /// 与 <c>MeasureDesiredWidth</c> 的默认参数共用一份。
    /// </summary>
    private const double MaxLyricsWidgetWidth = TaskbarWidgetControl.MaxLyricsWidgetLength;

    private readonly TaskbarSnapshotCache _shell = new(TaskbarShell.QueryAsync);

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

    /// <summary>上一次「目标屏没有任务栏」告警对应的设备路径，用于判重（该路径在空闲时也会周期性重查）。</summary>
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

    private readonly TaskbarPositionPoll _positionPoll = new();
    private static readonly TimeSpan RetryUpdateInterval = TimeSpan.FromMilliseconds(400);

    private readonly TaskbarAutoHide _autoHide;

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

        _autoHide = new TaskbarAutoHide(() => SettingsManager.Current.TaskbarWidgetAutoHide,
            visible => Visibility = visible ? Visibility.Visible : Visibility.Collapsed);
        _timer = new DispatcherTimer();
        _timer.Interval = TaskbarPositionPoll.Interval;
        _timer.Tick += (s, e) => PollPosition();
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
        // 必须无条件重排一次。不能等下一次空闲刷新：那期间用户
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
    /// 这条路径由定时器反复走到，不判重的话日志会被刷满，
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
        _autoHide.Cancel();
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

    /// <summary>
    /// 这一轮重排是被谁叫起来的。只用于诊断统计（见 <see cref="RepositionBudget"/>）。
    /// </summary>
    /// <remarks>
    /// 分来源而不是只数总数，是因为「超了」这个事实本身不足以定位问题：
    /// 空闲时完整布局维持原有频率（1.5s → 40 次/分），真正会失控的是事件驱动的
    /// 那几路。日志里带上来源次数，才看得出该去改谁。
    /// </remarks>
    private enum RepositionReason
    {
        /// <summary>定时器触发的定位。属于基线，不计入预算。</summary>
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
    }

    private void PollPosition()
    {
        if (_isClosing || MainWindow.ExplorerRestarting || MainWindow.DisplayChanging)
            return;

        // A missing or detached host must still take the full recovery path.
        var host = _lastTaskbarHandle;
        if (_timer.Interval == TaskbarPositionPoll.Interval && host != IntPtr.Zero &&
            GetWindowRect(host, out var rect) && GetParent(new WindowInteropHelper(this).Handle) == host)
        {
            var bounds = new TaskbarPositionPoll.Host(host, rect.Left, rect.Top, rect.Right, rect.Bottom, GetDpiForWindow(host));
            if (!_positionPoll.ShouldRefresh(Stopwatch.GetElapsedTime(_repositionClockStart), bounds, _shell.HasNewBounds))
                return;
        }

        UpdatePosition(RepositionReason.Timer);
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
                    _timer.Interval = TaskbarPositionPoll.Interval;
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
        _shell.Reset();
    }

    /// <summary>
    /// 设置里的目标显示器变了：立刻按新目标重排，不等下一次轮询。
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
    /// Explorer 恢复之后叫醒一次重排，不必等下一次轮询。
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

        _shell.Reset();
        UpdatePosition(RepositionReason.Startup);
    }

    private void CalculateAndSetPosition(
        IntPtr taskbarHandle,
        IntPtr taskbarWindowHandle,
        bool isMainTaskbarSelected,
        RepositionReason reason)
    {
        // Coalesce reentrant layout requests and replay once after this pass.
        if (_positionUpdateInProgress)
        {
            _pendingRepositionReason = reason;
            return;
        }

        _positionUpdateInProgress = true;

        try
        {
            // get DPI scaling
            uint dpi = GetDpiForWindow(taskbarHandle);
            double dpiScale = dpi / 96.0;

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

            if (!GetWindowRect(taskbarHandle, out var host) || host.Right <= host.Left || host.Bottom <= host.Top)
            {
                ShowWindow(taskbarWindowHandle, 0 /* SW_HIDE */);
                return;
            }

            var key = new TaskbarPositionPoll.Host(taskbarHandle, host.Left, host.Top, host.Right, host.Bottom, dpi);
            var snapshot = _shell.Get(key, Stopwatch.GetElapsedTime(_repositionClockStart));
            var taskbarRect = PixelRect.FromLTRB(host.Left, host.Top, host.Right, host.Bottom);
            if (!SettingsManager.Current.LegacyTaskbarWidthEnabled && snapshot != null)
            {
                var frame = PixelRect.Intersect(taskbarRect, snapshot.Frame);
                if (frame.Width > 0 && frame.Height > 0) taskbarRect = frame;
            }

            int taskbarHeight = taskbarRect.Height;
            int taskbarWidth = taskbarRect.Width;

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
            var (widget, visualizer) = PositionControls(taskbarHandle, taskbarRect, snapshot,
                dpiScale, isMainTaskbarSelected, isVertical);
            // A pending first probe or a full taskbar has no safe click target.
            // Keep polling with an empty region so a freed slot can be reclaimed.
            if (!TaskbarShell.TryApplyRegion(taskbarWindowHandle, widget, visualizer))
            {
                // Resetting the region to NULL would intercept the entire taskbar.
                Logger.Warn("Could not restrict the taskbar hit region. Retrying on the next poll.");
                ShowWindow(taskbarWindowHandle, 0 /* SW_HIDE */);
                return;
            }

            // HWND_TOP keeps this child above Explorer's full-width XAML bridge.
            SetWindowPos(taskbarWindowHandle, HWND_TOP,
                     containerPos.X, containerPos.Y,
                     containerWidth, containerHeight,
                     SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS | (Visibility == Visibility.Visible ? SWP_SHOWWINDOW : 0));

            if (_logFirstPosition && !widget.IsEmpty)
            {
                _logFirstPosition = false;
                Logger.Info(
                    $"Taskbar widget positioned (first time for this window): reason={reason}, " +
                    $"origin=({containerPos.X},{containerPos.Y}), size={containerWidth}x{containerHeight}, " +
                    $"widget={widget}, visualizer={visualizer}");
            }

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
    /// 也不要让一整块歌词在边界情况下随定时刷新来回翻转。
    /// </para>
    /// </remarks>
    private static bool IsTaskbarFlushLeft(IntPtr taskbarHandle, PixelRect taskbarRect)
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

    private (Rect Widget, Rect Visualizer) PositionControls(IntPtr taskbarHandle, PixelRect taskbar,
        TaskbarSnapshot? snapshot, double dpiScale, bool isMainTaskbarSelected, bool isVertical)
    {
        var settings = SettingsManager.Current;
        if (!settings.TaskbarWidgetEnabled || snapshot == null)
            return (Rect.Empty, Rect.Empty);

        bool isTaskbarOnLeft = isVertical && IsTaskbarFlushLeft(taskbarHandle, taskbar);
        Widget.SetVerticalMode(isVertical, isTaskbarOnLeft);
        Widget.SetVerticalMirror(isTaskbarOnLeft);

        int length = isVertical ? taskbar.Height : taskbar.Width;
        double maxDip = isVertical
            ? LyricsVerticalLayout.ResolveMaxMainAxisLength(length / dpiScale)
            : MaxLyricsWidgetWidth;
        double desiredDip = Widget.IsLyricsMode
            ? Math.Min(Widget.MeasureDesiredWidth(maxDip), maxDip)
            : Widget.DefaultWidthLimit;
        int desiredWidth = (int)Math.Ceiling(desiredDip * dpiScale);
        int visualizerWidth = settings.TaskbarVisualizerEnabled
            ? (int)Math.Ceiling(TaskbarVisualizer.Width * dpiScale)
            : 0;

        // Re-read even if the host window and the cached XAML controls are
        // unchanged. Explorer can rebuild or resize just the tray child.
        var tray = isMainTaskbarSelected ? TaskbarShell.GetChildBounds(taskbarHandle, "TrayNotifyWnd") : null;
        var occupied = snapshot.Occupied(taskbar, isVertical, settings.TaskbarWidgetPadding, tray);
        var slot = TaskbarWidgetSlot.Find(length, desiredWidth, visualizerWidth,
            settings.TaskbarWidgetPosition, dpiScale, occupied);
        if (slot is not { } space)
            return (Rect.Empty, Rect.Empty);

        var (logicalWidth, logicalHeight) = Widget.CalculateSize(dpiScale, space.WidgetLimit / dpiScale);
        int physicalWidth = (int)(logicalWidth * dpiScale * _scale);
        int physicalHeight = (int)(logicalHeight * dpiScale);
        // Playback controls have a minimum intrinsic size. Do not spill into
        // the next system button when that alone is wider than our budget.
        if (physicalWidth <= 0 || physicalWidth > space.WidgetLimit)
            return (Rect.Empty, Rect.Empty);

        var (widgetStart, visualizerStart) = space.Arrange(physicalWidth,
            settings.TaskbarVisualizerPosition == 0, settings.TaskbarWidgetManualPadding);
        var placement = WidgetPlacement.Resolve(taskbar.Width, taskbar.Height, isVertical,
            physicalWidth, physicalHeight, widgetStart, dpiScale);
        Widget.LayoutTransform = isVertical ? new RotateTransform(90) : Transform.Identity;
        Widget.RenderTransform = Transform.Identity;
        Canvas.SetLeft(Widget, placement.CanvasLeft);
        Canvas.SetTop(Widget, placement.CanvasTop);
        Widget.Width = physicalWidth / dpiScale;
        Widget.Height = physicalHeight / dpiScale;
        var widget = new Rect(placement.RectX, placement.RectY, placement.RectWidth, placement.RectHeight);

        TaskbarVisualizer.Visibility = space.VisualizerWidth > 0 ? Visibility.Visible : Visibility.Hidden;
        if (space.VisualizerWidth == 0) return (widget, Rect.Empty);

        TaskbarVisualizer.LayoutTransform = isVertical ? new RotateTransform(90) : Transform.Identity;
        int crossSize = isVertical ? taskbar.Width : taskbar.Height;
        int height = (int)(TaskbarVisualizer.Height * dpiScale);
        int cross = (crossSize - height) / 2 - (isVertical ? 0 : 1);
        int left = isVertical ? cross : visualizerStart;
        int top = isVertical ? visualizerStart : cross;
        Canvas.SetLeft(TaskbarVisualizer, left / dpiScale);
        Canvas.SetTop(TaskbarVisualizer, top / dpiScale);
        return (widget, new Rect(left, top, isVertical ? height : space.VisualizerWidth,
            isVertical ? space.VisualizerWidth : height));
    }

    public void UpdateUi(string title, string artist, BitmapImage? icon, GlobalSystemMediaTransportControlsSessionPlaybackStatus? playbackStatus, GlobalSystemMediaTransportControlsSessionPlaybackControls? playbackControls = null, ImageSource? mediaPlayerIcon = null)
    {
        if (_isClosing) return;

        // Media callbacks may arrive on a worker thread. Keep the timer, the
        // visibility decision and the UI it applies to on the same dispatcher.
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => UpdateUi(title, artist, icon, playbackStatus, playbackControls, mediaPlayerIcon));
            return;
        }

        if (!SettingsManager.Current.TaskbarWidgetEnabled || !SettingsManager.Current.IsPremiumUnlocked)
        {
            _autoHide.Cancel();
            Widget.StopPlaybackProgress();
            _timer.Stop();
            Visibility = Visibility.Collapsed;
            return;
        }

        _autoHide.Update(playbackStatus, Visibility == Visibility.Visible);
        if (!_timer.IsEnabled)
            _timer.Start();

        Widget.UpdateUi(title, artist, icon, playbackStatus, playbackControls, mediaPlayerIcon);
        Dispatcher.BeginInvoke(() => UpdatePosition(RepositionReason.MediaUi), DispatcherPriority.Background);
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

    protected override void OnClosed(EventArgs e)
    {
        _isClosing = true;
        _timer.Stop();
        _autoHide.Cancel();
        Widget.StopPlaybackProgress();
        _shell.Reset();
        base.OnClosed(e);
    }
}