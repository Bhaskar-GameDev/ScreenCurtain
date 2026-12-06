using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

/// <summary>Loads and saves settings.json in %AppData%\ScreenCurtain.</summary>
public sealed class SettingsService
{
    /// <summary>The JSON format used for settings.json and for profile files.</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        // Keeps the file readable for hand-editing: "Ctrl+Shift+F9" instead of "Ctrl\u002BShift\u002BF9".
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Settings as JSON text (also used for profile files).</summary>
    public static string ToJson(AppSettings settings) => JsonSerializer.Serialize(settings, JsonOptions);

    /// <summary>Reads settings from JSON text. Throws if the text is not valid; the result is already normalized.</summary>
    public static AppSettings FromJson(string json)
    {
        AppSettings settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        settings.Normalize();
        return settings;
    }

    public string FolderPath { get; } = Log.FolderPath;

    public string FilePath => Path.Combine(FolderPath, "settings.json");

    /// <summary>
    /// Reads the settings file. Never throws: a missing file gives defaults, and an unreadable
    /// file is kept as a backup copy and replaced by defaults (warning explains what happened).
    /// </summary>
    public AppSettings Load(out string? warning)
    {
        warning = null;

        try
        {
            if (!File.Exists(FilePath))
            {
                var fresh = new AppSettings();
                Save(fresh);
                return fresh;
            }

            string json = File.ReadAllText(FilePath);
            return FromJson(json);
        }
        catch (Exception ex)
        {
            Log.Error("Could not read settings.json; using defaults.", ex);

            string backupName = $"settings.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            try
            {
                File.Copy(FilePath, Path.Combine(FolderPath, backupName), overwrite: true);
            }
            catch (Exception copyEx)
            {
                Log.Error("Could not back up the unreadable settings file.", copyEx);
            }

            warning = "The settings file could not be read, so default settings are in use. " +
                      $"The old file was kept as {backupName}.";

            var defaults = new AppSettings();
            Save(defaults);
            return defaults;
        }
    }

    /// <summary>Writes the settings file. Returns false (and logs) if that fails.</summary>
    public bool Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(FolderPath);

            // Write to a temporary file first so a crash can never leave a half-written settings file.
            string tempPath = FilePath + ".tmp";
            File.WriteAllText(tempPath, ToJson(settings));
            File.Move(tempPath, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Could not save settings.json.", ex);
            return false;
        }
    }
}
