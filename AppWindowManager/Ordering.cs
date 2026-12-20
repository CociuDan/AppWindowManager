namespace AppWindowManager;

/// <summary>Keeping and applying the saved order. The map says which entry each open window is (handle to entry id).</summary>
internal static class Ordering
{
    /// <summary>
    /// Gives every window without an entry a new one, last, as a new window's taskbar button goes last.
    /// Adds to <paramref name="entries"/> and <paramref name="map"/> in place; returns the windows that got one.
    /// </summary>
    public static List<AppWindow> EnsureEntries(
        IEnumerable<AppWindow> windows, List<Entry> entries, Dictionary<IntPtr, string> map, DateTime now)
    {
        var ids = entries.Select(e => e.Id).ToHashSet();
        var added = new List<AppWindow>();
        foreach (var window in windows)
        {
            if (map.TryGetValue(window.Handle, out var id) && ids.Contains(id))
                continue;
            var entry = new Entry { ExePath = window.ExePath };
            Refresh(entry, window, now);
            entries.Add(entry);
            ids.Add(entry.Id);
            map[window.Handle] = entry.Id;
            added.Add(window);
        }
        return added;
    }

    /// <summary>Updates each open window's entry with its current title, class and place.</summary>
    public static void RefreshFingerprints(
        IEnumerable<AppWindow> windows, List<Entry> entries, Dictionary<IntPtr, string> map, DateTime now)
    {
        var byId = entries.ToDictionary(e => e.Id);
        foreach (var window in windows)
        {
            if (map.TryGetValue(window.Handle, out var id) && byId.TryGetValue(id, out var entry))
                Refresh(entry, window, now);
        }
    }

    /// <summary>
    /// Notes that the windows' slots are in use, keeping the titles they're matched by: so after a restart they come
    /// before slots of windows closed long ago.
    /// </summary>
    public static void Touch(IEnumerable<AppWindow> windows, List<Entry> entries, IReadOnlyDictionary<IntPtr, string> map, DateTime now)
    {
        var used = windows.Select(w => map.GetValueOrDefault(w.Handle)).ToHashSet();
        foreach (var entry in entries.Where(e => used.Contains(e.Id)))
            entry.LastSeen = now;
    }

    /// <summary>
    /// The windows of the apps whose windows are in another order among themselves in <paramref name="after"/> than in
    /// <paramref name="before"/>: the ones somebody arranged, rather than just moved along with their app.
    /// </summary>
    public static HashSet<IntPtr> Rearranged(
        IReadOnlyList<IntPtr> before, IReadOnlyList<IntPtr> after, Func<IntPtr, string> appOf)
    {
        var was = before.ToLookup(appOf, StringComparer.OrdinalIgnoreCase);
        return after.GroupBy(appOf, StringComparer.OrdinalIgnoreCase)
            .Where(g => !g.SequenceEqual(was[g.Key]))
            .SelectMany(g => g)
            .ToHashSet();
    }

    /// <summary>
    /// The open windows' entries take the given relative order; closed windows' entries keep their places.
    /// Every window in <paramref name="orderedWindows"/> must have an entry.
    /// </summary>
    public static List<Entry> ReorderOpenEntries(
        List<Entry> entries, IEnumerable<IntPtr> orderedWindows, IReadOnlyDictionary<IntPtr, string> map)
    {
        var openIds = orderedWindows.Select(h => map[h]).ToList();
        var open = openIds.ToHashSet();
        var byId = entries.ToDictionary(e => e.Id);
        var next = 0;
        return entries.Select(e => open.Contains(e.Id) ? byId[openIds[next++]] : e).ToList();
    }

    /// <summary>The windows in their entries' order; windows without an entry go last, in the order given.</summary>
    public static List<AppWindow> InSavedOrder(
        IEnumerable<AppWindow> windows, IReadOnlyList<Entry> entries, IReadOnlyDictionary<IntPtr, string> map)
    {
        var index = new Dictionary<string, int>();
        for (var i = 0; i < entries.Count; i++)
            index[entries[i].Id] = i;
        int Position(AppWindow w) =>
            map.TryGetValue(w.Handle, out var id) && index.TryGetValue(id, out var i) ? i : int.MaxValue;
        return windows.OrderBy(Position).ToList(); // OrderBy is stable
    }

    /// <summary>
    /// Matches windows that have just opened to slots again, with their current titles. An app that restores several
    /// windows at once, such as a browser or VS Code, shows placeholder titles at first ("New Tab"), so the first
    /// match can pair them up wrongly; once the titles load, this pairs each with the slot it really had.
    /// Settling windows give up their slots, then take the best free ones of their own app. One that matches none
    /// keeps its <paramref name="provisional"/> slot (made new for it while settling), or gets one, last.
    /// Provisional slots no window holds any more are dropped. Returns whether any button needs moving: a window
    /// changed slots, other than a new one getting or keeping a slot of its own, last, which is where Windows already
    /// puts a new window's button.
    /// A window opened while its app already had windows open, as when a new browser window is opened, is a new one:
    /// it only takes a free slot whose title its own clearly matches (<see cref="Matching.StrongTitle"/>), such as a
    /// closed window brought back, and otherwise goes last. A title any empty window has, such as "New Tab - Brave",
    /// matches no slot that way: the closed empty window's place isn't the new one's. Any free slot of its app is only
    /// for a window of an app that's starting, whose windows all just opened.
    /// </summary>
    /// <param name="settling">The windows that have just opened, with their current titles.</param>
    /// <param name="provisional">Ids of slots made for settling windows; kept up to date here.</param>
    /// <param name="running">The exes of the apps that already had windows open before these opened.</param>
    public static bool Rematch(IReadOnlyList<AppWindow> settling, List<Entry> entries, Dictionary<IntPtr, string> map,
        HashSet<string> provisional, DateTime now, IReadOnlySet<string>? running = null)
    {
        var before = settling.ToDictionary(w => w.Handle, w => map.GetValueOrDefault(w.Handle));
        var wasNew = settling.Where(w => before[w.Handle] is not { } id || provisional.Contains(id)).Select(w => w.Handle).ToHashSet();
        foreach (var window in settling)
            map.Remove(window.Handle);

        // Provisional slots are left out: they carry the window's own current title and place, so they'd always win
        // over the remembered slot the window is looking for.
        var taken = map.Values.ToHashSet();
        var free = entries.Where(e => !taken.Contains(e.Id) && !provisional.Contains(e.Id));
        bool Allow(AppWindow window, Entry entry) =>
            running is null || !running.Contains(window.ExePath)
            || !Matching.IsPlaceholder(window.Title, AppNames.Of(window.ExePath))
            && Matching.TitleStrength(window.Title, entry) >= Matching.StrongTitle;
        foreach (var (handle, id) in Matching.MatchWindowsToEntries(settling, free, Allow, before))
            map[handle] = id;

        foreach (var window in settling)
        {
            if (!map.ContainsKey(window.Handle) && before[window.Handle] is { } id && provisional.Contains(id))
                map[window.Handle] = id;
        }
        foreach (var window in EnsureEntries(settling.Where(w => !map.ContainsKey(w.Handle)), entries, map, now))
            provisional.Add(map[window.Handle]);

        var held = map.Values.ToHashSet();
        entries.RemoveAll(e => provisional.Contains(e.Id) && !held.Contains(e.Id));
        provisional.RemoveWhere(id => !held.Contains(id));

        return settling.Any(w => before[w.Handle] != map[w.Handle] && !(wasNew.Contains(w.Handle) && provisional.Contains(map[w.Handle])));
    }

    /// <summary>
    /// Whether the window's title shows that its slot is really its own, rather than just one of its app's: the same or
    /// a similar title (<see cref="Matching.StrongTitle"/>). A slot made new for the window is its own, and once the
    /// window has <paramref name="settled"/>, so is the one it has with any title that says what it shows: a browser
    /// window restored on another page than the remembered one is still that slot's, and has to be known by its own
    /// title after the next restart.
    /// </summary>
    public static bool IsConfirmed(AppWindow window, IReadOnlyList<Entry> entries, IReadOnlyDictionary<IntPtr, string> map,
        IReadOnlySet<string> provisional, bool settled = false)
    {
        if (!map.TryGetValue(window.Handle, out var id))
            return false;
        if (provisional.Contains(id))
            return true;
        var entry = entries.FirstOrDefault(e => e.Id == id);
        if (entry is null)
            return false;
        // The app's name as its titles have it ("Word") can differ from its name for itself ("Microsoft Word").
        if (settled && !Matching.IsPlaceholder(window.Title, AppNames.Of(window.ExePath))
            && !Matching.IsPlaceholder(window.Title, Matching.AppNameOf(entry.Title)))
            return true;
        return Matching.TitleStrength(window.Title, entry) >= Matching.StrongTitle;
    }

    /// <summary>
    /// For a window whose slot isn't confirmed by its title (such as Word's start screen, which took one of Word's
    /// slots before a document was opened in it): when its title now fits a free slot of its app clearly, and better
    /// than its own, it takes that slot instead. Its old slot stays free, with the title it had. Returns whether it moved.
    /// A title any empty window has fits no slot: opening a new tab doesn't send a browser window to where an empty
    /// window was closed.
    /// </summary>
    public static bool MoveToBetterSlot(AppWindow window, IReadOnlyList<Entry> entries, Dictionary<IntPtr, string> map)
    {
        if (!map.TryGetValue(window.Handle, out var currentId)
            || Matching.IsPlaceholder(window.Title, AppNames.Of(window.ExePath)))
            return false;
        var current = entries.FirstOrDefault(e => e.Id == currentId);
        var own = current is null ? 0 : Matching.TitleStrength(window.Title, current);

        var taken = map.Values.ToHashSet();
        (var best, var strength) = entries
            .Where(e => !taken.Contains(e.Id) && string.Equals(e.ExePath, window.ExePath, StringComparison.OrdinalIgnoreCase))
            .Select(e => ((Entry?)e, Matching.TitleStrength(window.Title, e)))
            .OrderByDescending(p => p.Item2)
            .FirstOrDefault();

        if (best is null || strength < Matching.StrongTitle || strength <= own)
            return false;
        map[window.Handle] = best.Id;
        return true;
    }

    /// <summary>Drops the entries of closed windows that haven't been open since <paramref name="cutoff"/>.</summary>
    public static int DropStale(List<Entry> entries, IEnumerable<string> openIds, DateTime cutoff)
    {
        var open = openIds.ToHashSet();
        return entries.RemoveAll(e => !open.Contains(e.Id) && e.LastSeen < cutoff);
    }

    /// <summary>
    /// The order with the window one place earlier (<paramref name="step"/> -1) or later (+1), as its button would move
    /// on the taskbar, or null when it's at that end already or isn't in the order.
    /// <para>
    /// When the taskbar keeps each app's buttons together, as it does unless grouping is turned off, an app's windows
    /// sit next to each other in the order. Then a window moves within its app's windows, and the first or last of them
    /// takes all of them past the neighbouring app's, as only that changes the taskbar. When its app's windows aren't
    /// together, the taskbar doesn't group them, and it simply changes places with its neighbour.
    /// </para>
    /// </summary>
    /// <param name="groupOf">What the taskbar groups a window's button by.</param>
    public static List<IntPtr>? MoveOne(IReadOnlyList<IntPtr> order, IntPtr window, int step, Func<IntPtr, string> groupOf)
    {
        var at = order.ToList().IndexOf(window);
        var to = at + Math.Sign(step);
        if (at < 0 || step == 0 || to < 0 || to >= order.Count)
            return null;

        var group = groupOf(window);
        var together = order.Select((h, i) => (h, i)).Where(x => groupOf(x.h) == group).Select(x => x.i).ToList();
        var grouped = together[^1] - together[0] == together.Count - 1;
        var result = order.ToList();
        if (!grouped || groupOf(order[to]) == group)
        {
            (result[at], result[to]) = (result[to], result[at]);
            return result;
        }

        // The whole app's block goes past the neighbouring block, whatever app that is.
        var block = result.GetRange(together[0], together.Count);
        var neighbour = groupOf(order[to]);
        var neighbourCount = 1;
        while (to + Math.Sign(step) * neighbourCount is var next && next >= 0 && next < order.Count
               && groupOf(order[next]) == neighbour)
            neighbourCount++;
        result.RemoveRange(together[0], together.Count);
        var insertAt = step < 0 ? together[0] - neighbourCount : together[0] + neighbourCount;
        result.InsertRange(insertAt, block);
        return result;
    }

    private static void Refresh(Entry entry, AppWindow window, DateTime now)
    {
        entry.ClassName = window.ClassName;
        entry.Title = window.Title;
        entry.Left = window.Left;
        entry.Top = window.Top;
        entry.Width = window.Width;
        entry.Height = window.Height;
        entry.LastSeen = now;
    }
}
