using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppWindowManager;

/// <summary>
/// A remembered taskbar slot: one window, recognised after a restart by its app, its window class, its title and where
/// it was. Entries are kept in the saved order.
/// </summary>
internal sealed class Entry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ExePath { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Title { get; set; } = "";
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>When the window was last open; slots of windows not seen for a long time are dropped.</summary>
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;
}

/// <summary>The few settings there are, changed in the tray menu.</summary>
internal sealed class Settings
{
    /// <summary>HideShow if the buttons don't move on this PC with the default.</summary>
    public ReorderMethod ReorderMethod { get; set; } = ReorderMethod.TaskbarList;

    /// <summary>Whether windows' buttons can be dragged to a new place on the taskbar, as with 7+ Taskbar Tweaker.</summary>
    public bool DragToReorder { get; set; } = true;

    /// <summary>Whether scrolling over a window's button brings up its app's windows in turn.</summary>
    public bool ScrollToSwitch { get; set; } = true;

    /// <summary>Whether middle-clicking a window's button closes the window, rather than opening another.</summary>
    public bool MiddleClickToClose { get; set; } = true;

    /// <summary>Whether the keyboard shortcuts are on.</summary>
    public bool KeyboardShortcuts { get; set; } = true;

    /// <summary>Exe paths of apps whose windows are left alone.</summary>
    public List<string> IgnoredApps { get; set; } = [];

    /// <summary>Whether the app is left alone. Exe paths are compared ignoring case, as Windows does.</summary>
    public bool IsIgnored(string exePath) => IgnoredApps.Contains(exePath, StringComparer.OrdinalIgnoreCase);

    /// <summary>Leaves the app alone, or stops leaving it alone. Returns whether that changed anything.</summary>
    public bool SetIgnored(string exePath, bool ignored)
    {
        if (IsIgnored(exePath) == ignored)
            return false;
        if (ignored)
            IgnoredApps.Add(exePath);
        else
            IgnoredApps.RemoveAll(path => string.Equals(path, exePath, StringComparison.OrdinalIgnoreCase));
        return true;
    }
}

internal sealed class SavedState
{
    public List<Entry> Entries { get; set; } = [];
    public Settings Settings { get; set; } = new();
}

/// <summary>Keeps the order and settings in %LOCALAPPDATA%\AppWindowManager\order.json.</summary>
internal sealed class Store(string filePath)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static Store Default { get; } = new(Path.Combine(AppPaths.DataFolder, "order.json"));

    public string FilePath { get; } = filePath;

    /// <summary>The order as saved before the last save, kept in case the last one was cut short.</summary>
    public string BackupPath => FilePath + ".bak";

    /// <summary>
    /// The saved order, or the one saved before it when the file is missing, empty or garbled, as it can be after the
    /// power goes while saving. Neither readable: nothing saved yet.
    /// </summary>
    public SavedState Load()
    {
        if (TryRead(FilePath, out var problem) is { } state)
            return state;
        if (TryRead(BackupPath, out var backupProblem) is { } backup)
        {
            Log.Error($"Could not read {FilePath} ({problem}); using the order saved before it.");
            return backup;
        }
        if (problem is not null || backupProblem is not null)
            Log.Error($"Could not read {FilePath} ({problem ?? "missing"}) or its backup ({backupProblem ?? "missing"}); starting with no saved order.");
        return new SavedState();
    }

    /// <summary>
    /// Saves so that a crash or power cut at any moment leaves a readable order: the new file is written beside the
    /// old one and forced onto the disk, not just into Windows' cache, then swapped in, and the old one becomes the backup.
    /// </summary>
    public void Save(SavedState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, state, Options);
                stream.Flush(flushToDisk: true);
            }

            if (!File.Exists(FilePath))
            {
                File.Move(temp, FilePath);
                return;
            }

            try
            {
                File.Replace(temp, FilePath, BackupPath, ignoreMetadataErrors: true);
            }
            catch (IOException)
            {
                // Replace can refuse while something, such as an antivirus scan, has the file open.
                File.Copy(FilePath, BackupPath, overwrite: true);
                File.Move(temp, FilePath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Could not save {FilePath}: {ex.Message}");
        }
    }

    /// <summary>The state in the file, or null with the reason (null too when the file isn't there).</summary>
    private static SavedState? TryRead(string path, out string? problem)
    {
        problem = null;
        try
        {
            if (!File.Exists(path))
                return null;
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json) || json.Contains('\0'))
            {
                problem = "empty or unfinished";
                return null;
            }
            var state = JsonSerializer.Deserialize<SavedState>(json, Options);
            if (state is null)
            {
                problem = "empty";
                return null;
            }
            state.Entries ??= [];
            state.Settings ??= new Settings();
            state.Entries.RemoveAll(e => string.IsNullOrEmpty(e.Id) || string.IsNullOrEmpty(e.ExePath));
            state.Settings.IgnoredApps ??= [];
            return state;
        }
        catch (Exception ex)
        {
            problem = ex.Message;
            return null;
        }
    }
}
