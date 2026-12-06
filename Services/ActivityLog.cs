using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace ScreenCurtain.Services;

/// <summary>
/// The local list of "what happened when": curtain on / off, mode changes, armed / disarmed,
/// each with what triggered it. Newest entry first, at most 500 entries, kept in
/// activity.json in the settings folder. Nothing in it ever leaves the computer.
/// Use it on the UI thread only (lists in the dashboard are bound directly to it).
/// </summary>
public sealed class ActivityLog : IActivityLog, IStartable, IDisposable
{
    private const int MaxEntries = 500;
    private const string FileName = "activity.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly AppServices _services;
    private Dispatcher? _dispatcher;
    private DispatcherTimer? _saveTimer;
    private bool _started;
    private bool _disposed;
    private bool _dirty;

    public ActivityLog(AppServices services)
    {
        _services = services;
    }

    public ObservableCollection<ActivityEntry> Entries { get; } = new();

    private string FilePath => Path.Combine(_services.Settings.FolderPath, FileName);

    // ------------------------------------------------------------------ life cycle

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }
        _started = true;

        try
        {
            _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

            // Several events often arrive together (panic = curtain + mode...): write the file once things settle.
            _saveTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromSeconds(1.5)
            };
            _saveTimer.Tick += OnSaveTimerTick;
        }
        catch (Exception ex)
        {
            Log.Error("Could not set up the activity log.", ex);
        }

        Load();

        if (_dirty)
        {
            _saveTimer?.Start(); // something was logged before Start(): make sure it reaches the file
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        try
        {
            if (_saveTimer is not null)
            {
                _saveTimer.Stop();
                _saveTimer.Tick -= OnSaveTimerTick;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not stop the activity log timer.", ex);
        }

        if (_dirty)
        {
            Save();
        }
    }

    // ------------------------------------------------------------------ IActivityLog

    public void Add(string eventText, string trigger)
    {
        try
        {
            // Lists bound to Entries may only be changed on the UI thread.
            Dispatcher? dispatcher = _dispatcher ?? Application.Current?.Dispatcher;
            if (dispatcher is not null && !dispatcher.CheckAccess())
            {
                DateTime happenedAt = DateTime.Now;
                dispatcher.BeginInvoke(new Action(() => AddCore(happenedAt, eventText, trigger)));
                return;
            }

            AddCore(DateTime.Now, eventText, trigger);
        }
        catch (Exception ex)
        {
            Log.Error("Could not add an activity log entry.", ex);
        }
    }

    public void Clear()
    {
        try
        {
            Entries.Clear();
            _dirty = false;
            _saveTimer?.Stop();

            string path = FilePath;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not clear the activity log.", ex);

            // Deleting failed (file in use?): overwrite it with the now empty list at the next save.
            _dirty = true;
            _saveTimer?.Start();
        }
    }

    // ------------------------------------------------------------------ helpers

    private void AddCore(DateTime time, string eventText, string trigger)
    {
        try
        {
            if (_disposed)
            {
                return;
            }

            Entries.Insert(0, new ActivityEntry(time, eventText ?? "", trigger ?? ""));
            while (Entries.Count > MaxEntries)
            {
                Entries.RemoveAt(Entries.Count - 1);
            }

            _dirty = true;
            if (_saveTimer is not null)
            {
                _saveTimer.Stop();
                _saveTimer.Start();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not add an activity log entry.", ex);
        }
    }

    private void OnSaveTimerTick(object? sender, EventArgs e)
    {
        try
        {
            _saveTimer?.Stop();
            if (_dirty)
            {
                Save();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not save the activity log.", ex);
        }
    }

    private void Load()
    {
        try
        {
            string path = FilePath;
            if (!File.Exists(path))
            {
                return;
            }

            List<StoredEntry?>? stored = JsonSerializer.Deserialize<List<StoredEntry?>>(File.ReadAllText(path), JsonOptions);
            if (stored is null)
            {
                return;
            }

            // The file is newest first, like the list. Entries logged before Start() stay on top.
            foreach (StoredEntry? item in stored)
            {
                if (Entries.Count >= MaxEntries)
                {
                    break;
                }

                if (item is null)
                {
                    continue;
                }

                Entries.Add(new ActivityEntry(item.Time, item.Event ?? "", item.Trigger ?? ""));
            }
        }
        catch (Exception ex)
        {
            // A damaged log file is not worth bothering the user: start with an empty list.
            Log.Error("Could not read activity.json; starting with an empty activity log.", ex);
        }
    }

    private void Save()
    {
        try
        {
            var stored = new List<StoredEntry>(Entries.Count);
            foreach (ActivityEntry entry in Entries)
            {
                stored.Add(new StoredEntry { Time = entry.Time, Event = entry.Event, Trigger = entry.Trigger });
            }

            string path = FilePath;
            Directory.CreateDirectory(_services.Settings.FolderPath);

            // Write to a temporary file first so a crash can never leave a half-written log.
            string tempPath = path + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(stored, JsonOptions));
            File.Move(tempPath, path, overwrite: true);
            _dirty = false;
        }
        catch (Exception ex)
        {
            Log.Error("Could not save activity.json.", ex);
        }
    }

    /// <summary>The shape of one entry in activity.json.</summary>
    private sealed class StoredEntry
    {
        public DateTime Time { get; set; }
        public string? Event { get; set; }
        public string? Trigger { get; set; }
    }
}
