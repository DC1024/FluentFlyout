// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Classes;
using FluentFlyout.Classes.Settings;
using FluentFlyoutWPF.Classes.Services;
using FluentFlyoutWPF.Classes.Utils;
using FluentFlyoutWPF.Pages;
using FluentFlyoutWPF.ViewModels;
using FluentFlyoutWPF.Windows;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Wpf.Ui.Controls;

namespace FluentFlyoutWPF;

public partial class SettingsWindow : FluentWindow
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    private static SettingsWindow? instance;
    private readonly SettingsWindowLifetime _lifetime;
    private Type? _currentPageType;
    private ScrollViewer? _contentScrollViewer;
    private List<SearchItem> _allSearchItems = [];
    private string? _pendingHighlightElementId = null;
    static readonly Regex SplitCamelCaseRegex = new(@"(?<=[a-z0-9])(?=[A-Z])", RegexOptions.Compiled);

    public SettingsWindow()
    {
        var settings = SettingsManager.Current;
        _lifetime = new SettingsWindowLifetime(this, settings, RefreshSettingsAsync);

        if (instance != null)
        {
            if (instance.WindowState == WindowState.Minimized)
            {
                instance.WindowState = WindowState.Normal;
            }

            instance.Activate();
            instance.Focus();
            Close();
            return;
        }

        InitializeComponent();
        instance = this;

        Width = settings.SettingsWindowWidth >= MinWidth ? settings.SettingsWindowWidth : 900;
        Height = settings.SettingsWindowHeight >= MinHeight ? settings.SettingsWindowHeight : 700;

        if (!double.IsNaN(settings.SettingsWindowLeft) && !double.IsNaN(settings.SettingsWindowTop))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            var workArea = MonitorUtil.GetWorkAreaDips(settings.SettingsWindowLeft, settings.SettingsWindowTop);

            Width = Math.Max(MinWidth, Math.Min(Width, workArea.Width));
            Height = Math.Max(MinHeight, Math.Min(Height, workArea.Height));

            Left = Math.Max(workArea.Left, Math.Min(settings.SettingsWindowLeft, workArea.Right - Width));
            Top = Math.Max(workArea.Top, Math.Min(settings.SettingsWindowTop, workArea.Bottom - Height));
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (settings.SettingsWindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Maximized;
        }

        Closed += SettingsWindow_Closed;
        DataContext = settings;

        RootNavigation.SetCurrentValue(NavigationView.IsPaneOpenProperty, false);
    }

    public static void ShowInstance(string? navigationPage = null)
    {
        if (instance == null)
        {
            new SettingsWindow().Show();
            instance?.Activate();
        }
        else
        {
            if (instance.WindowState == WindowState.Minimized)
            {
                instance.WindowState = WindowState.Normal;
            }

            instance.Activate();
            instance.Focus();
        }

        if (navigationPage != null)
        {
            var pageType = System.Reflection.Assembly
                .GetExecutingAssembly()
                .GetType($"FluentFlyoutWPF.Pages.{navigationPage}");
            if (pageType != null)
                NavigateToPage(pageType);
        }
    }

    private void SearchBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is SearchItem selectedItem)
        {
            if (selectedItem.TargetPageType != null)
            {
                if (_currentPageType != selectedItem.TargetPageType)
                {
                    _pendingHighlightElementId = selectedItem.TargetElementId;
                    RootNavigation.Navigate(selectedItem.TargetPageType);
                }
                else if (!string.IsNullOrEmpty(selectedItem.TargetElementId))
                {
                    // Already on the page, just scroll and highlight
                    ScrollToAndHighlight(selectedItem.TargetElementId);
                }
            }
        }
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            var query = sender.Text.ToLowerInvariant();
            var matches = _allSearchItems.Where(x => x.Title.ToLowerInvariant().Contains(query)).ToList();
            sender.ItemsSource = matches;
            sender.IsSuggestionListOpen = matches.Count > 0;
        }
    }

    private void FluentWindow_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (SearchBox.IsKeyboardFocusWithin && !SearchBox.IsMouseOver)
        {
            SearchBox.IsSuggestionListOpen = false;
            // Move focus to the window to unfocus the search box
            this.Focus();
        }
    }

    public static void NavigateToPage(Type pageType)
    {
        instance?.RootNavigation.Navigate(pageType);
    }

    private void BuildSearchItems()
    {
        var items = new List<SearchItem>();

        // Add all tabs
        foreach (var navItem in RootNavigation.MenuItems.OfType<NavigationViewItem>().Concat(RootNavigation.FooterMenuItems.OfType<NavigationViewItem>()))
        {
            if (navItem.Content != null)
            {
                items.Add(new SearchItem { Title = navItem.Content.ToString()!, TargetPageType = navItem.TargetPageType });
            }
        }

        // Add specific settings deep links from auto-generated static array
        foreach (var item in SearchItems)
        {
            string title = Application.Current.TryFindResource(item.ResourceKey)?.ToString() ?? item.ResourceKey;
            // Clean up the page type name (e.g. "SystemPage" -> "System") and split camel case (e.g. "MediaFlyout" -> "Media Flyout")
            string pageName = SplitCamelCaseRegex.Replace(item.TargetPageType.Name.Replace("Page", ""), " ");
            items.Add(new SearchItem { Title = $"{title}", Subtitle = pageName, TargetPageType = item.TargetPageType, TargetElementId = item.TargetElementId });
        }

        _allSearchItems = items;
        SearchBox.OriginalItemsSource = _allSearchItems;
    }

    private void ScrollToAndHighlight(string elementId)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            try
            {
                var targetElement = FindChildByName<FrameworkElement>(RootNavigation, elementId);
                if (targetElement != null)
                {
                    targetElement.BringIntoView();

                    // Heartbeat animation
                    var heartbeatAnimation = new System.Windows.Media.Animation.DoubleAnimation
                    {
                        From = 1.0,
                        To = 0.5,
                        Duration = new Duration(TimeSpan.FromMilliseconds(300)),
                        AutoReverse = true,
                        RepeatBehavior = new System.Windows.Media.Animation.RepeatBehavior(2)
                    };
                    targetElement.BeginAnimation(UIElement.OpacityProperty, heartbeatAnimation);
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error scrolling to and highlighting element");
            }
        }, DispatcherPriority.Loaded, _lifetime.Token);
    }

    private async void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= SettingsWindow_Loaded;
        var token = _lifetime.Token;
        if (token.IsCancellationRequested)
            return;

        RootNavigation.IsPaneOpen = false;
        _currentPageType = typeof(HomePage);
        RootNavigation.Navigate(_currentPageType);

        try
        {
            await TogglePaneAsync(token);
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }

        LicenseManager.GetPremiumProductInfo();
        RootNavigation.Navigated += RootNavigation_Navigated;
        _lifetime.Subscribe();
        BuildSearchItems();

        var settings = SettingsManager.Current;
        if (ChangelogService.HasUnseenUpdate(settings.LastKnownVersion, settings.LastViewedChangelogVersion))
        {
            var changelogWindow = new ChangelogWindow(settings.LastViewedChangelogVersion, settings.LastKnownVersion)
            {
                Owner = this
            };
            changelogWindow.Show();
        }
        else
        {
            try
            {
                await LicenseManager.Instance.ShowReviewPromptIfEligibleAsync(this);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error showing review prompt");
            }
        }
    }

    private void SettingsWindow_Closed(object? sender, EventArgs e)
    {
        RootNavigation.Navigated -= RootNavigation_Navigated;
        instance = null;
    }

    private async void RootNavigation_Navigated(object? sender, NavigatedEventArgs args)
    {
        _currentPageType = args.Page?.GetType();
        ResetScrollPosition();
        if (string.IsNullOrEmpty(_pendingHighlightElementId))
            return;

        var elementId = _pendingHighlightElementId;
        _pendingHighlightElementId = null;
        var token = _lifetime.Token;
        try
        {
            // Wait for the new page to render before finding the target.
            await Task.Delay(300, token);
            if (!token.IsCancellationRequested)
                ScrollToAndHighlight(elementId);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    // WPF-UI needs a pane toggle at startup and after theme changes to restore its width.
    private async Task TogglePaneAsync(CancellationToken token)
    {
        var wasPaneOpen = RootNavigation.IsPaneOpen;
        await Task.Delay(100, token);
        token.ThrowIfCancellationRequested();
        RootNavigation.IsPaneOpen = !wasPaneOpen;
        await Task.Delay(10, token);
        token.ThrowIfCancellationRequested();
        RootNavigation.IsPaneOpen = wasPaneOpen;
    }

    private async Task RefreshSettingsAsync(string property, CancellationToken token)
    {
        if (property == nameof(UserSettings.AppTheme))
        {
            await TogglePaneAsync(token);
            await Task.Delay(300, token);
            token.ThrowIfCancellationRequested();
            RootNavigation.Navigate(typeof(HomePage));
        }

        BuildSearchItems();
    }

    private void SettingsWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        var settings = SettingsManager.Current;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;

        if (bounds.Width >= MinWidth && bounds.Height >= MinHeight)
        {
            settings.SettingsWindowWidth = bounds.Width;
            settings.SettingsWindowHeight = bounds.Height;
            settings.SettingsWindowLeft = bounds.Left;
            settings.SettingsWindowTop = bounds.Top;
            settings.SettingsWindowState = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        }

        SettingsManager.SaveSettings();
    }

    private void ResetScrollPosition()
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            try
            {
                _contentScrollViewer ??= FindScrollableScrollViewer(RootNavigation);

                if (_contentScrollViewer != null)
                {
                    _contentScrollViewer.ScrollToVerticalOffset(0);
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error resetting scroll position in SettingsWindow");
            }
        }, DispatcherPriority.Loaded, _lifetime.Token);
    }


    // helper functions to traverse visual tree

    private static T? FindChildByName<T>(DependencyObject parent, string name) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typedChild && typedChild.Name == name)
            {
                return typedChild;
            }

            var result = FindChildByName<T>(child, name);
            if (result != null)
            {
                return result;
            }
        }
        return null;
    }

    private static ScrollViewer? FindScrollableScrollViewer(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer sv && sv.ScrollableHeight > 0)
            {
                return sv;
            }

            var result = FindScrollableScrollViewer(child);
            if (result != null)
            {
                return result;
            }
        }
        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typedChild)
            {
                return typedChild;
            }

            var result = FindVisualChild<T>(child);
            if (result != null)
            {
                return result;
            }
        }
        return null;
    }

    public class SearchItem
    {
        public string Title { get; set; } = string.Empty;
        public string? Subtitle { get; set; }
        public Type? TargetPageType { get; set; }
        public string? TargetElementId { get; set; }
        public override string ToString() => Title;
    }
}