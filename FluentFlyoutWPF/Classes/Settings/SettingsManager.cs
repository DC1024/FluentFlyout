// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyoutWPF.ViewModels;
using System.IO;
using System.Xml.Serialization;

namespace FluentFlyout.Classes.Settings;

/// <summary>
/// Manages the application settings and saves them to a file in \AppData\FluentFlyout.
/// </summary>
public class SettingsManager
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    private static readonly SemaphoreSlim SettingsFileLock = new(1, 1);

    private static string SettingsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "FluentFlyout",
        "settings.xml"
    );

    private static UserSettings? _current;
    private static XmlSerializer? _exportSerializer;

    private static XmlSerializer GetExportSerializer()
    {
        if (_exportSerializer == null)
        {
            XmlAttributeOverrides overrides = new XmlAttributeOverrides();
            XmlAttributes ignoreAttrs = new XmlAttributes();
            ignoreAttrs.XmlIgnore = true;
            overrides.Add(typeof(UserSettings), "Uuid", ignoreAttrs);
            overrides.Add(typeof(UserSettings), "IsStoreVersion", ignoreAttrs);
            _exportSerializer = new XmlSerializer(typeof(UserSettings), overrides);
        }
        return _exportSerializer;
    }

    private static bool DeserializeSettings(string filePath, out UserSettings? settings)
    {
        settings = null;

        if (!File.Exists(filePath))
            return false;

        using StreamReader reader = new(filePath);
        XmlSerializer xmlSerializer = new(typeof(UserSettings));
        settings = (UserSettings?)xmlSerializer.Deserialize(reader);
        return settings != null;
    }

    /// <summary>
    /// The current user settings stored in the app.
    /// </summary>
    /// <returns>The current user settings.</returns>
    public static UserSettings Current
    {
        get
        {
            _current ??= new UserSettings();
            return _current;
        }
        set => _current = value;
    }

    /// <summary>
    /// Restores the settings `SettingsManager.Current` from the settings file.
    /// </summary>
    /// <returns>The restored settings.</returns>
    public static UserSettings RestoreSettings()
    {
        string filePath = SettingsFilePath;
        string backupPath = filePath + ".bak";

        try
        {
            if (DeserializeSettings(filePath, out var loadedSettings) && loadedSettings != null)
            {
                _current = loadedSettings;
                _current.CompleteInitialization();

                Logger.Info("Settings successfully restored");
                return _current;
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            Logger.Error(ex, "No permission to read in settings file");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error restoring settings");
        }

        // try restoring backup (version before the last save)
        try
        {
            if (DeserializeSettings(backupPath, out var backupSettings) && backupSettings != null)
            {
                _current = backupSettings;
                _current.CompleteInitialization();

                Logger.Warn("Could not restore primary settings file, restored settings from backup");
                return _current;
            }
        }
        catch (Exception backupEx)
        {
            Logger.Error(backupEx, "Error restoring settings from backup file");
        }

        // if the settings/backup file not found or cannot be read
        Logger.Warn("Settings & backup file not found or cannot be read, loading default settings");
        _current = new UserSettings();
        _current.CompleteInitialization();
        return _current;
    }

    public static async Task ImportSettingsAsync(string sourcePath, string destinationPath)
    {
        if (!DeserializeSettings(sourcePath, out var candidate) || candidate == null)
            throw new InvalidDataException("The selected settings file could not be read.");

        await SettingsFileLock.WaitAsync();
        try
        {
            candidate.Uuid = Current.Uuid;
            candidate.IsStoreVersion = Current.IsStoreVersion;
            await WriteSettingsAsync(candidate, destinationPath, isExport: false);
            candidate.CompleteInitialization();
            Current = candidate;
        }
        finally
        {
            SettingsFileLock.Release();
        }
    }

    public static Task ImportSettingsAsync(string sourcePath) => ImportSettingsAsync(sourcePath, SettingsFilePath);

    /// <summary>
    /// Saves the app settings to the settings file.
    /// </summary>
    public static async void SaveSettings()
    {
        try
        {
            await SaveSettingsAsync();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error saving settings");
        }
    }

    public static async Task SaveSettingsAsync(string? exportPath = null)
    {
        await SettingsFileLock.WaitAsync();
        try
        {
            await WriteSettingsAsync(Current, exportPath ?? SettingsFilePath, exportPath != null);
        }
        finally
        {
            SettingsFileLock.Release();
        }
    }

    private static async Task WriteSettingsAsync(UserSettings settings, string filePath, bool isExport)
    {
        filePath = Path.GetFullPath(filePath);
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        string tempPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new StreamWriter(tempPath))
            {
                var serializer = isExport ? GetExportSerializer() : new XmlSerializer(typeof(UserSettings));
                serializer.Serialize(writer, settings);
            }

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(filePath))
                        File.Replace(tempPath, filePath, filePath + ".bak", ignoreMetadataErrors: true);
                    else
                        File.Move(tempPath, filePath);
                    return;
                }
                catch (IOException) when (attempt < 5)
                {
                    await Task.Delay(75);
                }
            }
        }
        finally
        {
            TryDeleteFileIfExists(tempPath);
        }
    }

    private static void TryDeleteFileIfExists(string path)
    {
        // delete file if it still exists
        if (File.Exists(path))
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error deleting file at {0}", path);
            }
        }
    }
}