using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace AppWindowManager;

/// <summary>
/// Reads Windows 11's taskbar, whose buttons UI Automation lists: one for each app, named like "Visual Studio Code - 5
/// running windows pinned", with the app's ID in its automation ID ("Appid: Microsoft.VisualStudioCode").
/// </summary>
internal static partial class Windows11Taskbar
{
    private const string ButtonClass = "Taskbar.TaskListButtonAutomationPeer";
    private const string AppIdPrefix = "Appid: ";
    private const string PinnedSuffix = " pinned";

    private static volatile string _lastRead = "not read yet";

    /// <summary>What the last read of the taskbars found, for the log.</summary>
    public static string LastRead => _lastRead;

    /// <summary>The taskbars' app buttons, the main taskbar's first, each taskbar's in order along it.</summary>
    public static List<TaskbarButton> GetButtons()
    {
        var buttons = new List<TaskbarButton>();
        var found = new List<string>();
        var condition = new PropertyCondition(AutomationElement.ClassNameProperty, ButtonClass);
        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);

        var trays = TaskbarDiagnostics.Trays();
        if (trays.Count == 0)
            found.Add("no taskbar window (Shell_TrayWnd)");
        for (var bar = 0; bar < trays.Count; bar++)
        {
            var trayRect = NativeMethods.RectOf(trays[bar]);
            var horizontal = trayRect.Right - trayRect.Left >= trayRect.Bottom - trayRect.Top;
            AutomationElementCollection elements;
            try
            {
                // The taskbar itself is fetched whole, outside the cache, as the buttons are looked for under it.
                var tray = AutomationElement.FromHandle(trays[bar]);
                using (cache.Activate())
                    elements = tray.FindAll(TreeScope.Descendants, condition);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
            {
                found.Add($"taskbar {bar}: couldn't be read ({ex.GetType().Name}: {ex.Message})");
                continue;
            }

            var onBar = new List<TaskbarButton>();
            foreach (AutomationElement element in elements)
            {
                var cached = element.Cached;
                var bounds = cached.BoundingRectangle;
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
                    continue;
                var id = cached.AutomationId;
                var appId = id.StartsWith(AppIdPrefix, StringComparison.Ordinal) ? id[AppIdPrefix.Length..] : null;
                var rectangle = new Rectangle((int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height);
                onBar.Add(new TaskbarButton(cached.Name, bar, rectangle, horizontal, AppId: appId));
            }
            buttons.AddRange(onBar.OrderBy(b => b.Position));
            found.Add($"taskbar {bar}: {onBar.Count} app buttons");
        }
        _lastRead = string.Join("; ", found);
        return buttons;
    }

    /// <summary>How many windows the button says its app has open: "Notepad - 2 running windows" has 2, a pinned app's 0.</summary>
    public static int RunningWindows(string name) =>
        RunningPattern().Match(name) is { Success: true } match ? int.Parse(match.Groups[1].Value) : 0;

    /// <summary>The app's name on the button: "Notepad - 2 running windows pinned" is "Notepad".</summary>
    public static string AppName(string name)
    {
        var withoutPin = name.EndsWith(PinnedSuffix, StringComparison.Ordinal) ? name[..^PinnedSuffix.Length] : name;
        return RunningPattern().Replace(withoutPin, "").Trim();
    }

    /// <summary>
    /// The exe an app ID names, when it's a path in a known folder, as Windows makes for apps that set no ID of their
    /// own: "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe" is C:\Windows\System32\cmd.exe. Null for any other ID.
    /// </summary>
    public static string? ExePathOf(string appId)
    {
        if (KnownFolderPattern().Match(appId) is not { Success: true } match)
            return null;
        var folder = Guid.Parse(match.Groups[1].Value);
        if (NativeMethods.SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out var path) != 0)
            return null;
        try
        {
            return Path.Combine(Marshal.PtrToStringUni(path)!, match.Groups[2].Value);
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    [GeneratedRegex(@" - (\d+) running windows?")]
    private static partial Regex RunningPattern();

    [GeneratedRegex(@"^(\{[0-9A-Fa-f-]{36}\})\\(.+)$")]
    private static partial Regex KnownFolderPattern();
}
