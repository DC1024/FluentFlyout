// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Xml.Linq;
using FluentFlyout.Classes;
using FluentFlyoutWPF.ViewModels;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class WpfTextResourceTests
{
    [Fact]
    public void OnboardingCanOpenWithoutApplicationStrings()
    {
        WithResources(() => new(), () =>
        {
            var model = new OnboardingViewModel();
            Assert.Equal(4, model.Steps.Count);
            Assert.All(model.Steps, step => Assert.False(string.IsNullOrWhiteSpace(step.Title)));
            Assert.All(model.Steps.Take(3), step => Assert.False(string.IsNullOrWhiteSpace(step.Description)));
            Assert.Equal("Step 1 of 4", model.StepProgressText);
            Assert.Equal("Next", model.NextButtonText);
            model.CurrentStepIndex = model.Steps.Count - 1;
            Assert.Equal("Step 4 of 4", model.StepProgressText);
            Assert.Equal("Finish", model.NextButtonText);
        });
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("{0")]
    [InlineData("{2}")]
    public void BrokenStringsFallBackWithoutLosingOtherTranslations(string format)
    {
        WithResources(() => new()
        {
            ["MediaFlyoutTitle"] = 42,
            ["MediaFlyoutDescription"] = "音量键可显示浮窗",
            ["VolumeFlyoutTitle"] = " ",
            ["OnboardingStepsCounter"] = format,
            ["UpdateToastMessage"] = format,
            ["UpdateAvailableNotificationMessage"] = format,
        }, () =>
        {
            var model = new OnboardingViewModel();
            Assert.Equal("Media Flyout", model.CurrentStep.Title);
            Assert.Equal("音量键可显示浮窗", model.CurrentStep.Description);
            Assert.Equal("Volume Flyout", model.Steps[1].Title);
            Assert.Equal("Step 1 of 4", model.StepProgressText);

            // Build the actual XML without showing a notification or opening a URL.
            var updated = XDocument.Parse(Notifications.CreateUpdatedToast("1.2.3").GetToastContent().GetContent());
            Assert.Contains(updated.Descendants("text"), node => node.Value == "You are now on 1.2.3.");
            Assert.Equal("View Updates", Assert.Single(updated.Descendants("action")).Attribute("content")?.Value);
            var available = XDocument.Parse(Notifications.CreateUpdateAvailableToast("2.0", "").GetToastContent().GetContent());
            Assert.Contains(available.Descendants("text"), node => node.Value == "A new version (2.0) is available.");
            Assert.Empty(available.Descendants("action"));
        });
    }

    [Fact]
    public void LocalizedFormatsAndUpdateActionsArePreserved()
    {
        WithResources(() => new()
        {
            ["OnboardingStepsCounter"] = "共 {1} 步，第 {0} 步",
            ["Next"] = "下一步",
            ["Finish"] = "完成",
            ["UpdateToastMessage"] = "现在运行 {0}",
            ["UpdateAvailableNotificationMessage"] = "可用版本 {0}",
            ["UpdateAvailableNotificationButton"] = "下载",
        }, () =>
        {
            var model = new OnboardingViewModel();
            Assert.Equal("共 4 步，第 1 步", model.StepProgressText);
            Assert.Equal("下一步", model.NextButtonText);
            model.CurrentStepIndex = 3;
            Assert.Equal("完成", model.NextButtonText);
            var updated = XDocument.Parse(Notifications.CreateUpdatedToast("1.2.3").GetToastContent().GetContent());
            Assert.Contains(updated.Descendants("text"), node => node.Value == "现在运行 1.2.3");
            Assert.Contains("openSettings", updated.Root?.Attribute("launch")?.Value);
            var available = XDocument.Parse(Notifications.CreateUpdateAvailableToast("2.0", "https://example.org/").GetToastContent().GetContent());
            Assert.Contains(available.Descendants("text"), node => node.Value == "可用版本 2.0");
            var button = Assert.Single(available.Descendants("action"));
            Assert.Equal("下载", button.Attribute("content")?.Value);
            Assert.Contains("downloadUpdate", button.Attribute("arguments")?.Value);
            Assert.Contains("example.org", button.Attribute("arguments")?.Value);
        });
    }

    private static void WithResources(Func<ResourceDictionary> createDictionary, Action test)
    {
        WpfStaHost.Invoke(() =>
        {
            var resources = Application.Current.Resources.MergedDictionaries;
            var dictionary = createDictionary();
            resources.Add(dictionary);
            try
            {
                test();
                return true;
            }
            finally
            {
                resources.Remove(dictionary);
            }
        });
    }
}
