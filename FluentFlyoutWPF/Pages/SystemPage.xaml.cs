// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Classes.Settings;
using FluentFlyoutWPF.Classes.Utils;
using NLog;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Windows.ApplicationModel;
using MessageBox = Wpf.Ui.Controls.MessageBox;

namespace FluentFlyoutWPF.Pages;

public partial class SystemPage : Page
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    public SystemPage()
    {
        InitializeComponent();
        DataContext = SettingsManager.Current;
        UpdateMonitorList();
    }

    private async void StartupSwitch_Loaded(object sender, RoutedEventArgs e)
    {
        if (!StartupRegistration.IsPackaged) return;
        StartupSwitch.IsEnabled = false;
        try
        {
            var task = await StartupTask.GetAsync(StartupRegistration.TaskId);
            SettingsManager.Current.Startup = task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
            StartupSwitch.IsEnabled = task.State is StartupTaskState.Enabled or StartupTaskState.Disabled;
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Could not read Windows startup task");
        }
    }

    private async void StartupSwitch_Click(object sender, RoutedEventArgs e)
    {
        var binding = StartupSwitch.GetBindingExpression(ToggleButton.IsCheckedProperty);
        var enable = StartupSwitch.IsChecked == true;
        StartupSwitch.IsEnabled = false;
        try
        {
            if (StartupRegistration.IsPackaged)
            {
                var task = await StartupTask.GetAsync(StartupRegistration.TaskId);
                if (enable)
                {
                    if (await task.RequestEnableAsync() is not (StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy))
                        throw new InvalidOperationException("Check Windows Startup Apps settings.");
                }
                else
                {
                    task.Disable();
                }
            }
            else if (StartupRegistration.Current.UpdateRunEntry(enable) is { } error)
            {
                throw new InvalidOperationException(error);
            }
            binding?.UpdateSource();
        }
        catch (Exception ex)
        {
            binding?.UpdateTarget();
            MessageBox messageBox = new()
            {
                Title = "Error",
                Content = $"Failed to set startup: {ex.Message}",
                CloseButtonText = "OK",
            };

            _ = messageBox.ShowDialogAsync();
        }
        finally
        {
            StartupSwitch.IsEnabled = true;
        }
    }

    private void StartupHyperlink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    private void ToggleSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (NIconHideSwitch.IsChecked is not bool hide ||
            (Application.Current?.MainWindow as MainWindow)?.nIcon is not { } icon)
            return;

        if (hide)
            icon.Unregister();
        else
            icon.Register();
    }

    private void UpdateMonitorList()
    {
        MonitorUtil.UpdateMonitorList(
            FlyoutSelectedMonitorComboBox,
            () => SettingsManager.Current.FlyoutSelectedMonitor,
            value => SettingsManager.Current.FlyoutSelectedMonitor = value);
    }


    private async void ExportButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var saveFileDialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"FluentFlyout_Settings_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}",
            DefaultExt = ".xml",
            Filter = "XML Files (*.xml)|*.xml|All Files (*.*)|*.*"
        };

        if (saveFileDialog.ShowDialog() == true)
        {
            try
            {
                await SettingsManager.SaveSettingsAsync(saveFileDialog.FileName);

                Wpf.Ui.Controls.MessageBox messageBox = new()
                {
                    Title = Application.Current.FindResource("ExportSuccessful").ToString(),
                    Content = Application.Current.FindResource("SettingsExportedSuccessfully").ToString(),
                    CloseButtonText = "OK",
                };

                _ = messageBox.ShowDialogAsync();
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error exporting settings");

                Wpf.Ui.Controls.MessageBox messageBox = new()
                {
                    Title = Application.Current.FindResource("ExportFailed").ToString(),
                    Content = Application.Current.FindResource("FailedToExportSettings").ToString(),
                    CloseButtonText = "OK",
                };

                _ = messageBox.ShowDialogAsync();
            }
        }
    }

    private async void ImportButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var openFileDialog = new Microsoft.Win32.OpenFileDialog
        {
            DefaultExt = ".xml",
            Filter = "XML Files (*.xml)|*.xml|All Files (*.*)|*.*"
        };

        if (openFileDialog.ShowDialog() == true)
        {
            Wpf.Ui.Controls.MessageBox confirmBox = new()
            {
                Title = Application.Current.FindResource("ImportSettings").ToString(),
                Content = Application.Current.FindResource("ImportSettingsWarning").ToString(),
                CloseButtonText = "No",
                SecondaryButtonText = "Yes",
            };

            var result = await confirmBox.ShowDialogAsync();

            if (result == Wpf.Ui.Controls.MessageBoxResult.Secondary)
            {
                try
                {
                    IsEnabled = false;
                    await SettingsManager.ImportSettingsAsync(openFileDialog.FileName);

                    Wpf.Ui.Controls.MessageBox messageBox = new()
                    {
                        Title = Application.Current.FindResource("ImportSuccessful").ToString(),
                        Content = Application.Current.FindResource("SettingsImportedSuccessfully").ToString(),
                        CloseButtonText = "OK",
                    };

                    await messageBox.ShowDialogAsync();
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "Error importing settings");

                    Wpf.Ui.Controls.MessageBox messageBox = new()
                    {
                        Title = Application.Current.FindResource("ImportFailed").ToString(),
                        Content = Application.Current.FindResource("FailedToImportSettings").ToString(),
                        CloseButtonText = "OK",
                    };

                    await messageBox.ShowDialogAsync();
                    return;
                }
                finally
                {
                    IsEnabled = true;
                }

                try
                {
                    var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable path");
                    Process.Start(executable, $"--restart-after {Environment.ProcessId}");
                    Application.Current.Shutdown();
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "Settings imported; restart failed");
                    await new MessageBox { Content = Application.Current.FindResource("ImportRestartRequired"), CloseButtonText = "OK" }.ShowDialogAsync();
                }
            }
        }
    }

    private void AppFiltering_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        SettingsWindow.NavigateToPage(typeof(AppFilteringPage));
    }

    private void Advanced_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        SettingsWindow.NavigateToPage(typeof(AdvancedPage));
    }
}