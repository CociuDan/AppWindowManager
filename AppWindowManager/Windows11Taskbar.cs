using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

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
    private const string PreviewHostClass = "XamlExplorerHostIslandWindow";
    private const string ThumbnailClass = "NamedContainerAutomationPeer";
    private const int MaxPreviewDepth = 6; // the thumbnails are four levels under the preview's window
    private const int MaxPreviewElements = 300;
    private const int MaxPointerLevels = 8; // how far up from the element under the pointer a thumbnail is looked for

    private static volatile string _lastRead = "not read yet";

    /// <summary>What the last read of the taskbars found, for the log.</summary>
    public static string LastRead => _lastRead;

    /// <summary>The taskbars' app buttons, the main taskbar's first, each taskbar's in order along it.</summary>
    public static List<TaskbarButton> GetButtons()
    {
        var buttons = new List<TaskbarButton>();
        var found = new List<string>();
        var automation = UiAutomation.Automation;
        var condition = automation.CreatePropertyCondition(UiAutomation.ClassNameProperty, ButtonClass);
        var cache = automation.CreateCacheRequest();
        cache.SetAutomationElementMode(UiAutomation.ElementModeNone);
        cache.AddProperty(UiAutomation.NameProperty);
        cache.AddProperty(UiAutomation.AutomationIdProperty);
        cache.AddProperty(UiAutomation.BoundingRectangleProperty);

        var trays = TaskbarDiagnostics.Trays();
        if (trays.Count == 0)
            found.Add("no taskbar window (Shell_TrayWnd)");
        for (var bar = 0; bar < trays.Count; bar++)
        {
            var trayRect = NativeMethods.RectOf(trays[bar]);
            var horizontal = trayRect.Right - trayRect.Left >= trayRect.Bottom - trayRect.Top;
            var onBar = new List<TaskbarButton>();
            try
            {
                var elements = automation.ElementFromHandle(trays[bar])
                    .FindAllBuildCache(UiAutomation.ScopeDescendants, condition, cache);
                for (var i = 0; i < elements.GetLength(); i++)
                {
                    var element = elements.GetElement(i);
                    var bounds = UiAutomation.Bounds(element.GetCachedPropertyValue(UiAutomation.BoundingRectangleProperty));
                    if (bounds.Width <= 0 || bounds.Height <= 0)
                        continue;
                    var id = UiAutomation.Text(element.GetCachedPropertyValue(UiAutomation.AutomationIdProperty));
                    var appId = id.StartsWith(AppIdPrefix, StringComparison.Ordinal) ? id[AppIdPrefix.Length..] : null;
                    var name = UiAutomation.Text(element.GetCachedPropertyValue(UiAutomation.NameProperty));
                    onBar.Add(new TaskbarButton(name, bar, bounds, horizontal, AppId: appId));
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                found.Add($"taskbar {bar}: couldn't be read ({ex.GetType().Name}: {ex.Message})");
                continue;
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

    /// <summary>
    /// The window that shows the thumbnail preview over an app's button, when it's at the point, or zero. It covers the
    /// whole screen, with the thumbnails in a row just above the taskbar.
    /// </summary>
    public static IntPtr PreviewHostAt(Point point)
    {
        var root = NativeMethods.GetAncestor(
            NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = point.X, Y = point.Y }), NativeMethods.GA_ROOT);
        return root != IntPtr.Zero && NativeMethods.ClassNameOf(root) == PreviewHostClass ? root : IntPtr.Zero;
    }

    /// <summary>
    /// The thumbnails in the preview, in the order shown, each with its window's title and where it is. Takes a moment:
    /// call it off the UI thread and the mouse hook's.
    /// </summary>
    /// <param name="automation">UI Automation to read with, from <see cref="UiAutomation.Create"/>.</param>
    /// <param name="host">The preview's window, from <see cref="PreviewHostAt"/>.</param>
    /// <param name="pointer">Where the pointer is: the thumbnails are also found from the element under it.</param>
    /// <param name="found">How they were found, or what was looked at when they weren't, for the log.</param>
    public static List<PreviewThumbnail> GetPreviewThumbnails(
        IUIAutomation automation, IntPtr host, Point pointer, out string found)
    {
        // The whole tree, not the filtered views a search uses, which may leave the thumbnails out. It's small.
        var walker = automation.GetRawViewWalker();
        var thumbnails = new List<PreviewThumbnail>();
        var visited = 0;
        FindThumbnails(automation.ElementFromHandle(host), walker, 0, ref visited, thumbnails);
        if (thumbnails.Count > 0)
        {
            found = $"from the preview's window, {visited} elements in it";
            return thumbnails;
        }

        // Going down from the window can stop at its XAML content. Hit-testing reaches into it, and the thumbnail the
        // pointer is on leads to the others beside it.
        var chain = new List<string>();
        var element = automation.ElementFromPoint(new NativeMethods.POINT { X = pointer.X, Y = pointer.Y });
        for (var level = 0; element is not null && level < MaxPointerLevels; level++)
        {
            var className = UiAutomation.Text(element.GetCurrentPropertyValue(UiAutomation.ClassNameProperty));
            chain.Add(className.Length == 0 ? "(no class)" : className);
            if (className == ThumbnailClass && walker.GetParentElement(element) is { } strip)
            {
                visited = 0;
                FindThumbnails(strip, walker, MaxPreviewDepth, ref visited, thumbnails);
                found = $"from the thumbnail under the pointer, {visited} elements beside it";
                return thumbnails;
            }
            element = walker.GetParentElement(element);
        }
        found = $"{visited} elements in the preview's window; under the pointer: " +
                (chain.Count == 0 ? "nothing" : string.Join(" < ", chain));
        return thumbnails;
    }

    /// <summary>A thumbnail's window title: "Inbox - Mail - 2 running windows" is "Inbox - Mail".</summary>
    public static string ThumbnailTitle(string name) => RunningEndPattern().Replace(name, "");

    /// <summary>
    /// The preview's thumbnails as a strip of the windows they're of, in the order shown, for dragging them; or null
    /// when there are fewer than two, or a thumbnail's title isn't exactly one window's, as two windows with the same
    /// title can't be told apart.
    /// </summary>
    /// <param name="thumbnails">The preview's thumbnails, from <see cref="GetPreviewThumbnails"/>.</param>
    /// <param name="windows">The windows the taskbar shows, with their titles.</param>
    /// <param name="groups">The app buttons and their windows, for the button the preview is over.</param>
    public static ThumbnailStrip? PreviewStrip(
        IReadOnlyList<PreviewThumbnail> thumbnails, IReadOnlyList<(IntPtr Handle, string Title)> windows,
        IReadOnlyList<ButtonGroup> groups)
    {
        if (thumbnails.Count < 2)
            return null;
        var handles = new List<IntPtr>();
        foreach (var thumbnail in thumbnails)
        {
            var titled = windows.Where(w => w.Title == thumbnail.Title).ToList();
            if (titled.Count != 1 || handles.Contains(titled[0].Handle))
                return null;
            handles.Add(titled[0].Handle);
        }

        var bounds = thumbnails.Select(t => t.Bounds).Aggregate(Rectangle.Union);
        var button = groups.FirstOrDefault(g => g.Windows.Contains(handles[0]))?.Button
            ?? new TaskbarButton(string.Empty, 0, Rectangle.Empty, bounds.Width >= bounds.Height);
        return new ThumbnailStrip(new ButtonGroup(button, handles), bounds);
    }

    /// <summary>Adds the thumbnails under the element, in the order shown, without looking inside them.</summary>
    private static void FindThumbnails(
        IUIAutomationElement element, IUIAutomationTreeWalker walker, int depth, ref int visited, List<PreviewThumbnail> thumbnails)
    {
        for (var child = walker.GetFirstChildElement(element); child is not null && visited < MaxPreviewElements; child = walker.GetNextSiblingElement(child))
        {
            visited++;
            if (UiAutomation.Text(child.GetCurrentPropertyValue(UiAutomation.ClassNameProperty)) != ThumbnailClass)
            {
                if (depth < MaxPreviewDepth)
                    FindThumbnails(child, walker, depth + 1, ref visited, thumbnails);
                continue;
            }
            var bounds = UiAutomation.Bounds(child.GetCurrentPropertyValue(UiAutomation.BoundingRectangleProperty));
            if (bounds.Width <= 0 || bounds.Height <= 0)
                continue;
            var name = UiAutomation.Text(child.GetCurrentPropertyValue(UiAutomation.NameProperty));
            thumbnails.Add(new PreviewThumbnail(ThumbnailTitle(name), bounds));
        }
    }

    [GeneratedRegex(@" - (\d+) running windows?")]
    private static partial Regex RunningPattern();

    [GeneratedRegex(@" - \d+ running windows?$")]
    private static partial Regex RunningEndPattern();

    [GeneratedRegex(@"^(\{[0-9A-Fa-f-]{36}\})\\(.+)$")]
    private static partial Regex KnownFolderPattern();
}

/// <summary>A thumbnail in Windows 11's preview: its window's title, and where it is.</summary>
internal sealed record PreviewThumbnail(string Title, Rectangle Bounds);
