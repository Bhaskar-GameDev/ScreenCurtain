using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

/// <summary>
/// Profiles: complete configurations saved under a name ("Work call", "Gaming").
/// Each profile is one JSON file in the "Profiles" folder inside the settings folder, in the
/// same format as settings.json. Applying a profile replaces every setting except the
/// "General" page (start with Windows, theme...), which belongs to the PC, not to a profile.
/// </summary>
public sealed class ProfileService : IProfileService
{
    private const string Extension = ".json";
    private const int MaxNameLength = 80;

    private static readonly string[] ReservedNames =
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly AppServices _services;

    public ProfileService(AppServices services)
    {
        _services = services;
    }

    private string FolderPath => Path.Combine(_services.Settings.FolderPath, "Profiles");

    public event EventHandler? ProfilesChanged;

    // ------------------------------------------------------------------ IProfileService

    public IReadOnlyList<string> GetNames()
    {
        try
        {
            string folder = FolderPath;
            if (!Directory.Exists(folder))
            {
                return Array.Empty<string>();
            }

            return Directory.GetFiles(folder, "*" + Extension)
                .Where(f => string.Equals(Path.GetExtension(f), Extension, StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.GetFileNameWithoutExtension(f))
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Error("Could not list the profiles.", ex);
            return Array.Empty<string>();
        }
    }

    public bool Save(string name, out string? error)
    {
        if (!TryCleanName(name, out string cleanName, out error))
        {
            return false;
        }

        try
        {
            // A copy through JSON, so the profile is a snapshot and not tied to the live settings.
            AppSettings snapshot = SettingsService.FromJson(SettingsService.ToJson(_services.Settings.Current));
            cleanName = FindStoredName(cleanName) ?? cleanName; // overwrite keeps the spelling it was first saved with
            snapshot.General.ActiveProfile = cleanName;

            WriteTextSafely(PathFor(cleanName), SettingsService.ToJson(snapshot));
        }
        catch (Exception ex)
        {
            Log.Error($"Could not save the profile \"{cleanName}\".", ex);
            error = $"The profile could not be saved: {ex.Message}";
            return false;
        }

        try
        {
            AppSettings current = _services.Settings.Current;
            if (!string.Equals(current.General.ActiveProfile, cleanName, StringComparison.Ordinal))
            {
                current.General.ActiveProfile = cleanName;
                _services.Settings.NotifyChanged(SettingsSection.General, this);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not mark the saved profile as the active one.", ex);
        }

        RaiseProfilesChanged();
        return true;
    }

    public bool Apply(string name, out string? error)
    {
        if (!TryCleanName(name, out string cleanName, out error))
        {
            return false;
        }

        try
        {
            string? storedName = FindStoredName(cleanName);
            if (storedName is null)
            {
                error = $"The profile \"{cleanName}\" no longer exists.";
                RaiseProfilesChanged(); // lists showing it are out of date
                return false;
            }

            cleanName = storedName; // the name exactly as it was saved (upper / lower case)
            string path = PathFor(cleanName);

            AppSettings profile;
            try
            {
                profile = SettingsService.FromJson(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                Log.Error($"The profile \"{cleanName}\" could not be read.", ex);
                error = $"The profile \"{cleanName}\" is damaged and could not be read.";
                return false;
            }

            // Keep this PC's General settings (copied, so old and new settings share no objects).
            AppSettings currentCopy = SettingsService.FromJson(SettingsService.ToJson(_services.Settings.Current));
            profile.General = currentCopy.General;
            profile.General.ActiveProfile = cleanName;

            _services.Settings.Replace(profile, this);
            Log.Info($"Profile \"{cleanName}\" applied.");
        }
        catch (Exception ex)
        {
            Log.Error($"Could not apply the profile \"{cleanName}\".", ex);
            error = $"The profile could not be applied: {ex.Message}";
            return false;
        }

        RaiseProfilesChanged();
        return true;
    }

    public bool Delete(string name, out string? error)
    {
        if (!TryCleanName(name, out string cleanName, out error))
        {
            return false;
        }

        try
        {
            string? storedName = FindStoredName(cleanName);
            if (storedName is not null)
            {
                File.Delete(PathFor(storedName));
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Could not delete the profile \"{cleanName}\".", ex);
            error = $"The profile could not be deleted: {ex.Message}";
            return false;
        }

        try
        {
            AppSettings current = _services.Settings.Current;
            if (string.Equals(current.General.ActiveProfile, cleanName, StringComparison.OrdinalIgnoreCase))
            {
                current.General.ActiveProfile = "";
                _services.Settings.NotifyChanged(SettingsSection.General, this);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not clear the active profile name.", ex);
        }

        RaiseProfilesChanged();
        return true;
    }

    public bool Export(string name, string filePath, out string? error)
    {
        if (!TryCleanName(name, out string cleanName, out error))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            error = "Choose where to save the file.";
            return false;
        }

        try
        {
            string? storedName = FindStoredName(cleanName);
            if (storedName is null)
            {
                error = $"The profile \"{cleanName}\" no longer exists.";
                return false;
            }

            File.Copy(PathFor(storedName), filePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Could not export the profile \"{cleanName}\".", ex);
            error = $"The profile could not be exported: {ex.Message}";
            return false;
        }
    }

    public bool Import(string filePath, out string? name, out string? error)
    {
        name = null;
        error = null;

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            error = "The file was not found.";
            return false;
        }

        string json;
        try
        {
            json = File.ReadAllText(filePath);
        }
        catch (Exception ex)
        {
            Log.Error("Could not read the profile file to import.", ex);
            error = $"The file could not be read: {ex.Message}";
            return false;
        }

        try
        {
            // Check that it really is a ScreenCurtain configuration before taking it in.
            if (!json.TrimStart().StartsWith('{'))
            {
                throw new InvalidDataException("Not a settings object.");
            }
            SettingsService.FromJson(json);
        }
        catch (Exception ex)
        {
            Log.Error("The file to import is not a ScreenCurtain profile.", ex);
            error = "This file is not a ScreenCurtain profile.";
            return false;
        }

        try
        {
            string baseName = MakeUsableName(Path.GetFileNameWithoutExtension(filePath));
            string finalName = baseName;
            for (int number = 2; FindStoredName(finalName) is not null; number++)
            {
                if (number > 1000)
                {
                    error = "There are too many profiles with this name.";
                    return false;
                }
                finalName = $"{baseName} ({number})";
            }

            WriteTextSafely(PathFor(finalName), json);
            name = finalName;
        }
        catch (Exception ex)
        {
            Log.Error("Could not import the profile.", ex);
            error = $"The profile could not be imported: {ex.Message}";
            return false;
        }

        RaiseProfilesChanged();
        return true;
    }

    // ------------------------------------------------------------------ helpers

    private string PathFor(string cleanName) => Path.Combine(FolderPath, cleanName + Extension);

    /// <summary>
    /// The saved profile with this name, spelled exactly as it is stored (names are compared
    /// without regard to upper / lower case, like Windows file names), or null if there is none.
    /// </summary>
    private string? FindStoredName(string cleanName) =>
        GetNames().FirstOrDefault(n => string.Equals(n, cleanName, StringComparison.OrdinalIgnoreCase));

    private void WriteTextSafely(string path, string text)
    {
        Directory.CreateDirectory(FolderPath);

        // Write to a temporary file first so a crash can never leave a half-written profile.
        string tempPath = path + ".tmp";
        File.WriteAllText(tempPath, text);
        File.Move(tempPath, path, overwrite: true);
    }

    /// <summary>Trims the name and checks that it can be used as a file name.</summary>
    private static bool TryCleanName(string? name, out string cleanName, out string? error)
    {
        cleanName = (name ?? "").Trim();
        error = null;

        if (cleanName.Length == 0)
        {
            error = "Type a name for the profile.";
            return false;
        }

        if (cleanName.Length > MaxNameLength)
        {
            error = $"The name is too long (at most {MaxNameLength} characters).";
            return false;
        }

        if (cleanName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            error = "A profile name cannot contain any of these characters: \\ / : * ? \" < > |";
            return false;
        }

        if (cleanName.EndsWith('.'))
        {
            error = "A profile name cannot end with a dot.";
            return false;
        }

        if (IsReservedName(cleanName))
        {
            error = $"\"{cleanName}\" is a name Windows keeps for itself. Please choose another name.";
            return false;
        }

        return true;
    }

    /// <summary>Windows refuses files called CON, NUL, COM1... (with or without something after a dot).</summary>
    private static bool IsReservedName(string name)
    {
        int dot = name.IndexOf('.');
        string firstPart = (dot >= 0 ? name.Substring(0, dot) : name).Trim();
        return ReservedNames.Contains(firstPart, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Turns an imported file's name into a valid profile name.</summary>
    private static string MakeUsableName(string? rawName)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string((rawName ?? "").Select(c => Array.IndexOf(invalid, c) >= 0 ? ' ' : c).ToArray())
            .Trim()
            .TrimEnd('.')
            .Trim();

        if (cleaned.Length > MaxNameLength - 8) // leave room for " (2)"
        {
            cleaned = cleaned.Substring(0, MaxNameLength - 8).Trim();
        }

        return cleaned.Length == 0 || IsReservedName(cleaned) ? "Imported profile" : cleaned;
    }

    private void RaiseProfilesChanged()
    {
        EventHandler? handlers = ProfilesChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler)handler)(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Log.Error("A profile list listener failed.", ex);
            }
        }
    }
}
