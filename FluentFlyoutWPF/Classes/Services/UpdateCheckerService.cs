// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyoutWPF.Classes.Clients;
using FluentFlyoutWPF.Classes.Utils;
using NLog;
using System.Net.Http;
using System.Text.Json;

namespace FluentFlyoutWPF.Classes.Services;

/// <summary>
/// Handles checking for application updates from the API
/// </summary>
public static class UpdateCheckerService
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private const string ApiEndpoint = "newest-version";

    /// <summary>
    /// Result of an update check
    /// </summary>
    public class UpdateCheckResult
    {
        public bool IsUpdateAvailable { get; set; }
        public string NewestVersion { get; set; } = string.Empty;
        public string UpdateUrl { get; set; } = string.Empty;
        public DateTime CheckedAt { get; set; }
        public bool NoRelease { get; set; }
        public bool Success { get; set; }
    }

    /// <summary>
    /// Check for updates from the API
    /// </summary>
    /// <param name="currentVersion">The current app version (e.g., "v2.5.0")</param>
    /// <returns>UpdateCheckResult with update information</returns>
    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion)
    {
        var result = new UpdateCheckResult
        {
            CheckedAt = DateTime.Now
        };

        try
        {
            if (StartupRegistration.IsPackaged)
            {
                var response = await FluentFlyoutApiClient.GetStringAsync(ApiEndpoint);
                using var json = JsonDocument.Parse(response);
                result.NewestVersion = json.RootElement.GetProperty("version").GetString() ?? string.Empty;
                result.UpdateUrl = json.RootElement.GetProperty("url").GetString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(result.UpdateUrl)) result.UpdateUrl = "https://fluentflyout.com/changelog/";
            }
            else
            {
                var release = await PortableRelease.LatestAsync();
                if (release == null)
                {
                    result.NoRelease = true;
                    return result;
                }
                result.NewestVersion = release.Tag;
                result.UpdateUrl = release.Url;
            }
            result.IsUpdateAvailable = PortableRelease.ParseVersion(result.NewestVersion) > PortableRelease.ParseVersion(currentVersion);
            result.Success = true;

            Logger.Info($"Update check complete. Current: {currentVersion}, Newest: {result.NewestVersion}, Update available: {result.IsUpdateAvailable}");
        }
        catch (HttpRequestException ex)
        {
            Logger.Info($"Failed to check for updates - network error: {ex.Message}");
            result.Success = false;
        }
        catch (TaskCanceledException ex)
        {
            Logger.Info(ex, "Failed to check for updates - request timed out.");
            result.Success = false;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unexpected error checking for updates");
            result.Success = false;
        }

        return result;
    }

    public static void OpenUpdateUrl(string url)
    {
        if (string.IsNullOrEmpty(url)) return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to open update URL");
        }
    }
}
