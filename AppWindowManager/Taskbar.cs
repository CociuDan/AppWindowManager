using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Accessibility;

namespace AppWindowManager;

public enum ReorderMethod
{
    /// <summary>ITaskbarList: remove the buttons and add them back in order. No flicker.</summary>
    TaskbarList,
    /// <summary>Hide and re-show each window in order, which re-adds its button. Brief flicker.</summary>
    HideShow,
}

/// <summary>
/// A button on the taskbar, as the taskbar's accessibility interface shows it: its name (a window's title, or a pinned
/// app's name), which taskbar it's on (0 is the main one), and where it is on the screen, in physical pixels. On
/// Windows 11, where a button is an app's, <see cref="AppId"/> is the app's ID.
/// </summary>
internal sealed record TaskbarButton(string Name, int Bar, Rectangle Bounds, bool Horizontal, bool Hidden = false, string? AppId = null)
{
    /// <summary>Where it is along its taskbar: from the left on a horizontal one, from the top on a vertical one.</summary>
    public int Position => Horizontal ? Bounds.Left : Bounds.Top;
}

/// <summary>Reads and changes the order of taskbar buttons (Windows 10 taskbar).</summary>
internal static class Taskbar
{
    private static volatile string _lastRead = "not read yet";

    /// <summary>What the last read of the taskbars found: each one's task list and how many entries it had. For the log.</summary>
    public static string LastRead => _lastRead;

    /// <summary>
    /// The windows sorted by where their buttons are on the taskbar (primary taskbar first, then the others from left
    /// to right), or null when the buttons can't be matched to the windows. A window's own button is named after its
    /// title. When the taskbar combines an app's windows into one button, they can't be told apart, so the order is
    /// unknown.
    /// </summary>
    /// <param name="problem">Short reason when the order is unknown; stays the same while the reason does.</param>
    /// <param name="detail">The specifics behind <paramref name="problem"/>, for the log.</param>
    public static IReadOnlyList<AppWindow>? TryGetOrder(
        IReadOnlyList<AppWindow> windows, out string? problem, out string? detail)
    {
        problem = null;
        detail = null;
        if (windows.Count == 0)
            return windows;

        List<TaskbarButton> buttons;
        try
        {
            buttons = GetButtons();
        }
        catch (Exception ex)
        {
            problem = "could not read the taskbar";
            detail = $"{ex.GetType().Name}: {ex.Message}";
            return null;
        }

        return MatchButtons(windows, buttons.Select(b => b.Name).ToList(), out problem, out detail);
    }

    /// <summary>The taskbars' buttons, the main taskbar's first, each taskbar's in order along it.</summary>
    public static List<TaskbarButton> GetButtons()
    {
        var buttons = new List<TaskbarButton>();
        ForEachEntry((owner, childId, bar, horizontal) =>
        {
            // When the taskbar combines an app's windows into one button, that button is listed next to one
            // invisible entry for each of its windows, all with the button's name ("Brave - 3 running windows").
            owner.accLocation(out var x, out var y, out var width, out var height, childId);
            var hidden = owner.get_accState(childId) is int state && (state & NativeMethods.STATE_SYSTEM_INVISIBLE) != 0;
            if (!hidden && (width <= 0 || height <= 0))
                return true;
            buttons.Add(new TaskbarButton(owner.get_accName(childId) ?? "", bar, new Rectangle(x, y, width, height), horizontal, hidden));
            return true;
        });

        // The taskbar lists them in order along it; OrderBy is stable.
        return buttons.OrderBy(b => b.Bar).ToList();
    }

    /// <summary>
    /// Presses the visible button with the name, as a click does: on a combined button, that opens its preview.
    /// Whether there was one.
    /// </summary>
    public static bool Press(string name)
    {
        var pressed = false;
        ForEachEntry((owner, childId, _, _) =>
        {
            if (owner.get_accName(childId) != name)
                return true;
            if (owner.get_accState(childId) is int state && (state & NativeMethods.STATE_SYSTEM_INVISIBLE) != 0)
                return true;
            owner.accDoDefaultAction(childId);
            pressed = true;
            return false;
        });
        return pressed;
    }

    /// <summary>
    /// Hides a combined button's open preview at once, without its closing animation: while a thumbnail is dragged, a
    /// picture of it stands in for it. Explorer shows it again itself the next time it opens.
    /// </summary>
    public static void HidePreview()
    {
        var shown = NativeMethods.WindowsOfClass("TaskListThumbnailWnd")
            .Concat(NativeMethods.WindowsOfClass("TaskListOverlayWnd"))
            .Where(NativeMethods.IsWindowVisible)
            .ToList();
        foreach (var h in shown)
            NativeMethods.ShowWindow(h, NativeMethods.SW_HIDE);
    }

    /// <summary>Where a combined button's open preview has its thumbnails, or null when none is open.</summary>
    public static Rectangle? OpenPreview()
    {
        foreach (var h in NativeMethods.WindowsOfClass("TaskListOverlayWnd"))
        {
            if (!NativeMethods.IsWindowVisible(h))
                continue;
            var r = NativeMethods.RectOf(h);
            return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        }
        return null;
    }

    /// <summary>
    /// After a combined button's windows were put back on the taskbar: makes sure its preview shows them all. Windows
    /// closes the preview, or leaves it open without the windows put back, so it's opened again by pressing the button
    /// (a press while it's open closes it; the next opens it again) until it's as long as all the thumbnails.
    /// </summary>
    /// <param name="name">The combined button's name.</param>
    /// <param name="count">How many thumbnails it should show.</param>
    /// <param name="thumbnail">How long one thumbnail is along the preview.</param>
    public static void ShowAllThumbnails(string name, int count, double thumbnail)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            Thread.Sleep(300);
            if (OpenPreview() is { } open)
            {
                var length = Math.Max(open.Width, open.Height);
                if (Math.Abs(length - count * thumbnail) < thumbnail / 2)
                    return;
            }
            if (!Press(name))
                return;
        }
        Log.Info($"The preview of \"{name}\" didn't show all {count} windows after their buttons were moved.");
    }

    /// <summary>
    /// Puts the windows' buttons in the given order: removes all of them, then adds them back one by one, so each goes
    /// last. When the taskbar groups each app's buttons together (Windows' default), an app's group goes where its first
    /// window is, and the rest of its windows follow inside the group; pinned apps keep their places.
    /// With <see cref="ReorderMethod.TaskbarList"/>, when the taskbar's order can be read and didn't change at all,
    /// falls back to hiding and re-showing the windows. Returns what was done.
    /// </summary>
    public static string Reorder(
        IReadOnlyList<IntPtr> desired, ReorderMethod method, Func<IReadOnlyList<IntPtr>?> currentOrder)
    {
        var handles = desired.Where(NativeMethods.IsWindow).ToList();
        if (handles.Count < 2)
            return "nothing to do";

        var before = currentOrder();
        if (before is not null && InOrder(before, handles))
            return "already in order";

        // The buttons already in their places at the start stay; only the rest are re-added, so after a drag only the
        // buttons from the drop point on blink, not the whole taskbar.
        var moving = before is null ? handles : handles.Skip(KeptPrefix(before, handles)).ToList();

        if (method == ReorderMethod.HideShow)
        {
            ReaddByHidingWindows(moving);
            return $"hide and show ({moving.Count} of {handles.Count})";
        }

        RunOnStaThread(() => ReaddWithTaskbarList(moving));
        Thread.Sleep(400);

        var after = currentOrder();
        if (after is null)
            return $"taskbar list ({moving.Count} of {handles.Count}; order not readable, so not verified)";
        if (InOrder(after, handles))
            return $"taskbar list ({moving.Count} of {handles.Count})";

        // Re-adding only some can fall short when the taskbar groups each app's buttons; all of them, then.
        if (moving.Count < handles.Count)
        {
            RunOnStaThread(() => ReaddWithTaskbarList(handles));
            Thread.Sleep(400);
            after = currentOrder();
            if (after is null)
                return "taskbar list (all; order not readable, so not verified)";
            if (InOrder(after, handles))
                return "taskbar list (all)";
        }
        // The buttons moved, but not all the way: the taskbar keeps each app's buttons together (and pinned apps in
        // place), so an order that mixes apps can't be reached. Hiding windows wouldn't get any closer.
        if (before is null || !after.SequenceEqual(before))
            return "taskbar list (as close as the taskbar's grouping allows)";
        // Windows 11 keeps pinned apps where they're pinned, which hiding windows wouldn't change either.
        if (TaskbarDiagnostics.IsWindows11)
            return "taskbar list (pinned apps keep their places)";

        Log.Info("Taskbar order unchanged after re-adding the buttons; hiding and re-showing the windows instead.");
        ReaddByHidingWindows(handles);
        return "hide and show (fallback)";
    }

    /// <summary>
    /// Takes each window's button off the taskbar and puts it straight back, which puts it last among its app's; one
    /// at a time, so the app's button never goes and its thumbnail preview stays open. Must run on an STA thread.
    /// </summary>
    public static void ReaddEach(IEnumerable<IntPtr> handles)
    {
        var taskbar = (ITaskbarList)new CTaskbarList();
        try
        {
            taskbar.HrInit();
            foreach (var hwnd in handles)
            {
                if (!NativeMethods.IsWindow(hwnd))
                    continue;
                taskbar.DeleteTab(hwnd);
                Thread.Sleep(20);
                taskbar.AddTab(hwnd);
                Thread.Sleep(30);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(taskbar);
        }
    }

    /// <summary>As <see cref="ReaddEach"/>, from any thread; returns once it's done.</summary>
    public static void PutBack(IReadOnlyList<IntPtr> handles) => RunOnStaThread(() => ReaddEach(handles));

    /// <summary>
    /// The windows in the order of the buttons named after them, or null when a window has no button of its own.
    /// <paramref name="buttonNames"/> are in taskbar order; buttons of windows not given (pinned apps, say) are skipped.
    /// </summary>
    internal static IReadOnlyList<AppWindow>? MatchButtons(
        IReadOnlyList<AppWindow> windows, IReadOnlyList<string> buttonNames, out string? problem, out string? detail)
    {
        var matched = MatchButtonIndexes(windows, buttonNames, out problem, out detail);
        return problem is null ? matched.OrderBy(p => p.Key).Select(p => p.Value).ToList() : null;
    }

    /// <summary>
    /// Which window each button is, by the button's place in <paramref name="buttonNames"/>. Buttons that aren't one of
    /// the windows (pinned apps, say) are left out, and so are windows without a button of their own, which
    /// <paramref name="problem"/> then names.
    /// </summary>
    internal static Dictionary<int, AppWindow> MatchButtonIndexes(
        IReadOnlyList<AppWindow> windows, IReadOnlyList<string> buttonNames, out string? problem, out string? detail)
    {
        problem = null;
        detail = null;
        var used = new HashSet<int>();
        var placed = new List<(int Index, AppWindow Window)>();
        var leftover = new List<AppWindow>();

        // Exact names first, so a loose match can't take a button that belongs to another window.
        foreach (var window in windows)
        {
            var index = FindSingle(buttonNames, used, name => name == window.Title);
            if (index >= 0)
            {
                used.Add(index);
                placed.Add((index, window));
            }
            else
                leftover.Add(window);
        }

        // A button's name can carry more than the title, such as " - 2 running windows" or a badge.
        foreach (var window in leftover)
        {
            var index = FindSingle(buttonNames, used, name => name.Contains(window.Title, StringComparison.Ordinal));
            if (index < 0)
            {
                problem = "some windows don't have a taskbar button of their own (combined, or two with the same title)";
                detail ??= $"no single button matches \"{window.Title}\"; buttons: {string.Join(" | ", buttonNames)}";
                continue;
            }
            used.Add(index);
            placed.Add((index, window));
        }

        return placed.ToDictionary(p => p.Index, p => p.Window);
    }

    /// <summary>
    /// How many of <paramref name="desired"/>, from the start, are already first and in that order on the taskbar
    /// (other windows ignored), so they can stay while the rest are re-added after them.
    /// </summary>
    internal static int KeptPrefix(IReadOnlyList<IntPtr> current, IReadOnlyList<IntPtr> desired)
    {
        var wanted = new HashSet<IntPtr>(desired);
        var present = current.Where(wanted.Contains).ToList();
        var kept = 0;
        while (kept < present.Count && kept < desired.Count && present[kept] == desired[kept])
            kept++;
        return kept;
    }

    /// <summary>Whether <paramref name="desired"/> appear in <paramref name="current"/> in that order (other windows ignored).</summary>
    internal static bool InOrder(IReadOnlyList<IntPtr> current, IReadOnlyList<IntPtr> desired)
    {
        var present = new HashSet<IntPtr>(current);
        var wanted = new HashSet<IntPtr>(desired);
        return current.Where(wanted.Contains).SequenceEqual(desired.Where(present.Contains));
    }

    /// <summary>
    /// Which of <paramref name="desired"/> to take off and put back, one after another, to turn the buttons from
    /// <paramref name="current"/> into <paramref name="desired"/>: a button put back goes last, so the ones before it
    /// that are already in order stay. The longest start of <paramref name="desired"/> that's in that order in
    /// <paramref name="current"/> stays; the rest are put back.
    /// </summary>
    internal static List<IntPtr> ToReadd(IReadOnlyList<IntPtr> current, IReadOnlyList<IntPtr> desired)
    {
        var kept = 0;
        var at = 0;
        while (kept < desired.Count)
        {
            while (at < current.Count && current[at] != desired[kept])
                at++;
            if (at == current.Count)
                break;
            kept++;
            at++;
        }
        return desired.Skip(kept).ToList();
    }

    private static int FindSingle(IReadOnlyList<string> buttonNames, HashSet<int> used, Func<string, bool> matches)
    {
        var found = -1;
        for (var i = 0; i < buttonNames.Count; i++)
        {
            if (used.Contains(i) || !matches(buttonNames[i]))
                continue;
            if (found >= 0)
            {
                return -1; // more than one: ambiguous
            }

            found = i;
        }
        return found;
    }

    /// <summary>Goes through the taskbars' entries, the main taskbar's first, until <paramref name="visit"/> says stop.</summary>
    private static void ForEachEntry(Func<IAccessible, object, int, bool, bool> visit)
    {
        var trays = new List<IntPtr>();
        var primary = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero)
            trays.Add(primary);

        var secondaries = new List<IntPtr>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (NativeMethods.ClassNameOf(hwnd) == "Shell_SecondaryTrayWnd")
                secondaries.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        trays.AddRange(secondaries.OrderBy(h => NativeMethods.RectOf(h).Left).ThenBy(h => NativeMethods.RectOf(h).Top));

        var found = new List<string>();
        try
        {
            if (trays.Count == 0)
                found.Add("no taskbar window (Shell_TrayWnd)");
            VisitTrays(trays, visit, found);
        }
        finally
        {
            _lastRead = string.Join("; ", found);
        }
    }

    private static void VisitTrays(List<IntPtr> trays, Func<IAccessible, object, int, bool, bool> visit, List<string> found)
    {
        for (var bar = 0; bar < trays.Count; bar++)
        {
            var taskList = FindDescendant(trays[bar], "MSTaskListWClass");
            if (taskList == IntPtr.Zero)
            {
                found.Add($"taskbar {bar} ({NativeMethods.ClassNameOf(trays[bar])}): no task list (MSTaskListWClass)");
                continue;
            }

            var trayRect = NativeMethods.RectOf(trays[bar]);
            var horizontal = trayRect.Right - trayRect.Left >= trayRect.Bottom - trayRect.Top;

            // The task list's buttons are only exposed through MSAA (the managed UI Automation client sees none).
            var iid = NativeMethods.IID_IAccessible;
            var hr = NativeMethods.AccessibleObjectFromWindow(taskList, NativeMethods.OBJID_CLIENT, ref iid, out var accessible);
            if (hr != 0)
                Marshal.ThrowExceptionForHR(hr);
            var list = (IAccessible)accessible;

            var count = list.accChildCount;
            var children = new object[count];
            hr = NativeMethods.AccessibleChildren(list, 0, count, children, out var obtained);
            if (hr < 0)
                Marshal.ThrowExceptionForHR(hr);
            var listRect = NativeMethods.RectOf(taskList);
            found.Add($"taskbar {bar}: task list 0x{taskList:X} {(NativeMethods.IsWindowVisible(taskList) ? "shown" : "hidden")} " +
                      $"at {listRect.Left},{listRect.Top} size {listRect.Right - listRect.Left}x{listRect.Bottom - listRect.Top}, " +
                      $"{obtained} entries");

            for (var i = 0; i < obtained; i++)
            {
                // A child is either its own accessible object or a simple element of the list, by id.
                var owner = children[i] as IAccessible ?? list;
                var childId = children[i] is IAccessible ? 0 : children[i];
                if (!visit(owner, childId, bar, horizontal))
                    return;
            }
        }
    }

    private static IntPtr FindDescendant(IntPtr parent, string className)
    {
        var found = IntPtr.Zero;
        NativeMethods.EnumChildWindows(parent, (hwnd, _) =>
        {
            if (NativeMethods.ClassNameOf(hwnd) != className)
                return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static void ReaddWithTaskbarList(List<IntPtr> handles)
    {
        var taskbar = (ITaskbarList)new CTaskbarList();
        try
        {
            taskbar.HrInit();
            foreach (var hwnd in handles)
                taskbar.DeleteTab(hwnd);
            Thread.Sleep(100);
            foreach (var hwnd in handles)
            {
                taskbar.AddTab(hwnd);
                Thread.Sleep(50);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(taskbar);
        }
    }

    private static void ReaddByHidingWindows(List<IntPtr> handles)
    {
        var foreground = NativeMethods.GetForegroundWindow();
        foreach (var hwnd in handles)
        {
            try
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                Thread.Sleep(100);
            }
            finally
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNA); // same state, not activated
            }
            Thread.Sleep(100);
        }
        if (foreground != IntPtr.Zero)
            NativeMethods.SetForegroundWindow(foreground);
    }

    private static void RunOnStaThread(Action action)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }

    [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    private class CTaskbarList { }
}
