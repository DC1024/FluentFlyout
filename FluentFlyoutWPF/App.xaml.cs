// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Classes;
using FluentFlyout.Classes.Settings;
using FluentFlyoutWPF.Classes.Services;
using FluentFlyoutWPF.Classes.Utils;
using Microsoft.Toolkit.Uwp.Notifications;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Wpf.Ui.Appearance;

namespace FluentFlyoutWPF;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args is ["--restart-after", var parent] && int.TryParse(parent, out int pid) && pid > 0 && pid != Environment.ProcessId)
        {
            try
            {
                using var previous = System.Diagnostics.Process.GetProcessById(pid);
                if (!previous.WaitForExit(10000))
                {
                    Shutdown();
                    return;
                }
            }
            catch (ArgumentException) { /* Previous instance already exited. */ }
        }

        // log unhandled exceptions before crashing
        AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
        {
            NLog.LogManager.GetCurrentClassLogger().Fatal(args.ExceptionObject as Exception, "Unhandled exception occurred");
            NLog.LogManager.Flush(); // Ensure logs are written before application dies
        };

        // Elect on the UI thread after the restart hand-off, before either
        // instance registers with Windows or starts creating the media UI.
        var activation = new SingleInstanceActivation("FluentFlyout");
        Exit += (_, _) => activation.Dispose();
        if (!activation.IsPrimary)
        {
            try
            {
                // Two logon entries can run together. Only a manual launch
                // should ask the surviving instance to display settings.
                activation.SignalExistingInstance(StartupOptions.IsMinimized);
                Logger.Info("Existing instance detected; minimized launch: {0}. PID={1}.", StartupOptions.IsMinimized, Environment.ProcessId);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to signal existing instance");
            }
            NLog.LogManager.Flush();
            Shutdown();
            return;
        }

        // Only the owner gets a startup window. Dispatch any request that
        // arrived during election after the window has restored its settings.
        // The WPF resources belong to the app even when a separate host loads it.
        StartupUri = new Uri($"/{typeof(App).Assembly.GetName().Name};component/MainWindow.xaml", UriKind.Relative);
        activation.Listen(() => Dispatcher.InvokeAsync(() =>
        {
            if (!Dispatcher.HasShutdownStarted) SettingsWindow.ShowInstance();
        }, DispatcherPriority.Loaded));

        // Register before asynchronous startup work so Restart Manager can restart the app after an update.
        int restartRegistrationResult = NativeMethods.RegisterApplicationRestart(
            StartupOptions.MinimizedFlag,
            NativeMethods.RESTART_NO_CRASH | NativeMethods.RESTART_NO_HANG);
        if (restartRegistrationResult == NativeMethods.S_OK)
        {
            Logger.Info("Registered for application restart after an update. PID={0}.", Environment.ProcessId);
        }
        else
        {
            Logger.Warn($"Failed to register for application restart. HRESULT: 0x{restartRegistrationResult:X8}");
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        // Register AUMID for toast notifications
        ToastNotificationManagerCompat.OnActivated += Notifications.HandleNotificationActivation;

        // WPF-UI still updates the window backdrop after raising Changed.
        ApplicationThemeManager.Changed += (_, _) =>
            Dispatcher.InvokeAsync(() =>
            {
                RefreshAcrylic();
                (MainWindow as MainWindow)?.RefreshBlurredBackground();
            }, DispatcherPriority.Background);

        await ExperimentsService.GetExperimentsAsync();

        base.OnStartup(e);
    }

    // WispLogic is WPF's pen and touch code. When a pen or touch device is added or removed, for
    // example when a Remote Desktop session connects from a touch screen, it loops over every WPF
    // window and waits for its pen thread inside the loop. That wait dispatches sent messages and
    // keyboard hook calls, and a window created by one of them makes the loop throw "Collection was
    // modified". See dotnet/wpf#7222 and dotnet/wpf#11123. Handling the exception ends that device
    // update early. Touch input may then miss some windows until the next device change.
    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (!IsWpfTabletUpdateException(e.Exception))
            return;

        NLog.LogManager.GetCurrentClassLogger().Warn(e.Exception, "Ignored a WPF error while it updated pen and touch devices");
        e.Handled = true;
    }

    private static bool IsWpfTabletUpdateException(Exception exception) =>
        exception is InvalidOperationException
        && new StackTrace(exception).GetFrames().Any(frame => frame.GetMethod() is
        {
            DeclaringType.FullName: "System.Windows.Input.StylusWisp.WispLogic",
            Name: "RefreshTablets" or "OnTabletAdded" or "OnTabletRemovedImpl" or "EnableCore",
        });

    private static void RefreshAcrylic()
    {
        try
        {
            WindowBlurHelper.AdjustBlurOpacityForAllWindows(SettingsManager.Current.AcrylicBlurOpacity);
        }
        catch (Exception ex)
        {
            NLog.LogManager.GetCurrentClassLogger().Error(ex, "Failed to refresh acrylic after applying the theme");
        }
    }
}