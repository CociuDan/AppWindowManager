namespace AppWindowManager;

/// <summary>
/// Keeps the taskbar in the saved order. Watches windows open and close; recognises a reopened window as its remembered
/// slot and moves its button back there; and remembers the order the buttons are dragged into on the taskbar,
/// which is the only way the order is set. Runs on the UI thread; only the taskbar work runs in the background.
/// </summary>
internal sealed class OrderManager : IDisposable
{
    /// <summary>Quiet time after the last window event before acting, so an app that opens several windows is handled once.</summary>
    private const int SyncDelayMs = 1500;
    private const int LearnIntervalMs = 3000;
    /// <summary>Learning waits this long after a reorder, so the taskbar has settled.</summary>
    private static readonly TimeSpan QuietAfterApply = TimeSpan.FromSeconds(4);
    /// <summary>A closed window's slot is dropped once it hasn't been open for this long.</summary>
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromDays(60);
    /// <summary>
    /// How long a window that just opened is matched again whenever its title changes. Apps that restore several
    /// windows at once show placeholder titles until their pages or folders load.
    /// </summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(30);
    /// <summary>
    /// An app that started this short a time before this one may still be restoring its windows, as when both start
    /// with Windows: they settle as if they opened now.
    /// </summary>
    private static readonly TimeSpan JustStarted = TimeSpan.FromMinutes(2);
    /// <summary>Titles that changed are saved at most this often, as some change all the time.</summary>
    private static readonly TimeSpan TitleSaveInterval = TimeSpan.FromSeconds(30);

    private readonly Store _store;
    private SavedState _state = new();
    /// <summary>Which entry each open window is: handle to entry id.</summary>
    private readonly Dictionary<IntPtr, string> _map = [];
    /// <summary>The open windows as last seen.</summary>
    private List<AppWindow> _open = [];
    /// <summary>When each window that's still settling opened.</summary>
    private readonly Dictionary<IntPtr, DateTime> _openedAt = [];
    /// <summary>Slots made new for settling windows, which go again if the window turns out to have a remembered one.</summary>
    private readonly HashSet<string> _provisional = [];
    /// <summary>
    /// Open windows whose title doesn't show their slot is really theirs, such as Word's start screen in one of Word's
    /// slots. They move to a better slot when their title changes, and their slot keeps its own title meanwhile. Once
    /// settled, only windows with a title any empty window has are.
    /// </summary>
    private readonly HashSet<IntPtr> _unconfirmed = [];

    /// <summary>Open windows hidden since the last <see cref="Sync"/>: shown again by then, their buttons are last.</summary>
    private readonly HashSet<IntPtr> _hidden = [];
    /// <summary>The thumbnail order last put right, so one Explorer won't change isn't tried over and over.</summary>
    private List<IntPtr> _restoredFrom = [];

    private readonly System.Windows.Forms.Timer _syncTimer = new() { Interval = SyncDelayMs };
    private readonly System.Windows.Forms.Timer _learnTimer = new() { Interval = LearnIntervalMs };
    private WindowEvents? _events;

    private bool _busy;
    private bool _rerunSync;
    /// <summary>An apply asked for while busy, with its reason; run when the current work is done.</summary>
    private string? _pendingApply;
    /// <summary>Set once the saved order has been applied, so the taskbar's own order is worth learning from.</summary>
    private bool _settled;
    private DateTime _lastApply = DateTime.MinValue;
    private DateTime _lastTitleSave = DateTime.MinValue;
    private string? _lastProblem;
    private volatile TaskbarLayout _layout = TaskbarLayout.Empty;
    private bool _readingLayout;

    public OrderManager(Store store)
    {
        _store = store;
        _syncTimer.Tick += (_, _) => { _syncTimer.Stop(); Sync(); };
        _learnTimer.Tick += (_, _) => Log.Start(OnTickAsync, "Reading the taskbar's order");
    }

    public Settings Settings => _state.Settings;

    public void Start()
    {
        _state = _store.Load();
        var now = DateTime.UtcNow;

        var windows = ReadWindows();
        foreach (var (handle, id) in Matching.MatchWindowsToEntries(windows, _state.Entries))
            _map[handle] = id;
        var added = Ordering.EnsureEntries(windows, _state.Entries, _map, now);
        foreach (var window in windows.Where(w => AppWindows.StartedWithin(w.Handle, JustStarted)))
        {
            _openedAt[window.Handle] = now;
            if (added.Contains(window))
                _provisional.Add(_map[window.Handle]);
        }
        UpdateConfirmed(windows);
        Ordering.RefreshFingerprints(windows.Where(w => !_unconfirmed.Contains(w.Handle) &&
                (!IsSettling(w.Handle) || _provisional.Contains(_map[w.Handle]))),
            _state.Entries, _map, now);
        var dropped = Ordering.DropStale(_state.Entries, _map.Values, now - ForgetAfter);
        Save();

        Log.Info($"Started: {windows.Count} windows open, {windows.Count - added.Count} recognised, {added.Count} new, {_openedAt.Count} still settling; " +
                 $"{_state.Entries.Count} slots remembered{(dropped > 0 ? $", {dropped} old ones dropped" : "")}.");

        _events = new WindowEvents(OnWindowEvent);
        _learnTimer.Start();
        _ = ApplyAsync("start");
        // Titles that loaded before the events were watched.
        if (_openedAt.Count > 0)
            ScheduleSync();
    }

    /// <summary>Moves the open windows' taskbar buttons into the saved order.</summary>
    public async Task ApplyAsync(string reason)
    {
        if (_busy)
        {
            _pendingApply = reason;
            return;
        }
        _busy = true;
        try
        {
            var windows = ReadWindows().Where(w => _map.ContainsKey(w.Handle) && !w.Elsewhere).ToList();
            var ordered = Ordering.InSavedOrder(windows, _state.Entries, _map);
            // Windows 11 always shows an app's windows together, where its first one is: asked for apart, they'd never
            // be found in order, and every start would put all the buttons back.
            var desired = TaskbarDiagnostics.IsWindows11
                ? ordered.GroupBy(GroupOf).SelectMany(g => g).Select(w => w.Handle).ToList()
                : ordered.Select(w => w.Handle).ToList();
            var method = _state.Settings.ReorderMethod;

            var result = await Task.Run(() => Taskbar.Reorder(desired, method, () => ReadTaskbarOrder(desired)));
            Log.Info($"Applied the order ({reason}, {desired.Count} windows): {result}. " +
                     $"Asked for: {string.Join(" | ", ordered.Select(w => w.Title.Length > 40 ? w.Title[..40] + "…" : w.Title))}");
        }
        catch (Exception ex)
        {
            Log.Error($"Applying the order ({reason}) failed: {ex}");
        }
        finally
        {
            _lastApply = DateTime.UtcNow;
            _settled = true;
            _busy = false;
        }

        RefreshLayout();
        RunPendingSync();
    }

    /// <summary>After Explorer restarts, the taskbar adds every button back in an order of its own.</summary>
    public async Task OnTaskbarRecreatedAsync()
    {
        Log.Info("The taskbar was recreated (Explorer restarted).");
        await Task.Delay(3000);
        await ApplyAsync("taskbar recreated");
    }

    /// <summary>Reads the layout afresh, as a button is pressed, after windows open or close, and after a reorder.</summary>
    public void RefreshLayout() => Log.Start(RefreshLayoutAsync, "Reading the taskbar");

    /// <summary>
    /// A button was dragged to a new place: saves the windows' new order and, unless they're in it already (a
    /// thumbnail's are moved as it's dragged), moves the buttons to match.
    /// </summary>
    public void OnDropped(IReadOnlyList<IntPtr> order, bool applied)
    {
        var known = order.Where(_map.ContainsKey).ToList();
        if (known.Count < 2)
            return;
        KeepSlots(known);
        _state.Entries = Ordering.ReorderOpenEntries(_state.Entries, known, _map);
        Save();
        if (applied)
        {
            Log.Info("Order set by dragging a thumbnail.");
            _lastApply = DateTime.UtcNow;
            // The thumbnails are in the new order already, so the next drag goes by it straight away.
            _layoutChanges++;
            _layout = _layout.WithOrder(order);
            RefreshLayout();
        }
        else
        {
            Log.Info("Order set by dragging a button on the taskbar.");
            _ = ApplyAsync("dragged on the taskbar");
        }
    }

    /// <summary>Changes a setting and saves it for next time; <paramref name="what"/> says what changed, for the log.</summary>
    public void ChangeSetting(Action<Settings> change, string what)
    {
        change(_state.Settings);
        Save();
        Log.Info($"Setting changed: {what}.");
    }

    /// <summary>Changes how buttons are moved, and moves them that way to show it works.</summary>
    public void SetReorderMethod(ReorderMethod method)
    {
        if (_state.Settings.ReorderMethod == method)
            return;
        _state.Settings.ReorderMethod = method;
        Save();
        _ = ApplyAsync($"moving buttons by {method}");
    }

    /// <summary>
    /// Leaves an app's windows alone, or takes them back. Its slots stay while it's left alone, so taking it back puts
    /// its windows where they were, as when they reopen.
    /// </summary>
    public void SetIgnored(string exePath, bool ignored)
    {
        if (!_state.Settings.SetIgnored(exePath, ignored))
            return;
        Save();
        Log.Info($"{(ignored ? "Leaving alone" : "No longer leaving alone")}: {exePath}");
        Sync();
    }

    /// <summary>
    /// Moves the button of the window in front one place along the taskbar (<paramref name="step"/> -1 or +1), and
    /// saves the order, as dragging it there would.
    /// </summary>
    public void MoveActive(int step)
    {
        var active = NativeMethods.ForegroundAppWindow();
        var windows = ReadWindows().Where(w => _map.ContainsKey(w.Handle) && !w.Elsewhere).ToList();
        if (windows.All(w => w.Handle != active))
            return;
        var groups = windows.ToDictionary(w => w.Handle, GroupOf);
        var order = Ordering.InSavedOrder(windows, _state.Entries, _map).Select(w => w.Handle).ToList();
        if (Ordering.MoveOne(order, active, step, h => groups[h]) is not { } moved)
            return;
        Log.Info($"Moving the button of the window in front {(step < 0 ? "back" : "on")} one place.");
        OnDropped(moved, false);
    }

    private void OnWindowEvent(IntPtr hwnd, uint eventType)
    {
        var known = _map.ContainsKey(hwnd);
        var gone = eventType is NativeMethods.EVENT_OBJECT_DESTROY or NativeMethods.EVENT_OBJECT_HIDE;
        if (gone)
        {
            if (known)
            {
                _hidden.Add(hwnd);
                ScheduleSync();
            }
            return;
        }

        // A window that just opened and got its real title may be another of its app's remembered windows, and so may
        // one whose slot isn't confirmed by its title yet, such as Word's start screen once a document opens in it.
        // A window that left or joined this virtual desktop: on joining, its button goes to its place among the others.
        if (known)
        {
            if (WindowEvents.IsCloakChange(eventType))
                ScheduleSync();
            else if (WindowEvents.IsNameChange(eventType) && (IsSettling(hwnd) || _unconfirmed.Contains(hwnd)))
                ScheduleSync();
            return;
        }

        // Shown, uncloaked or renamed: only a window that newly gets a taskbar button matters. (A window shown with no
        // title yet is noticed when it gets one.)
        if (AppWindows.TryDescribe(hwnd) is { } window && !IsIgnored(window.ExePath))
            ScheduleSync();
    }

    private void ScheduleSync()
    {
        _syncTimer.Stop();
        _syncTimer.Start();
    }

    /// <summary>
    /// Catches up with the windows that opened and closed: reopened ones take their slots, new ones go last. Windows that
    /// opened in the last <see cref="SettleTime"/> are matched again with their current titles each time.
    /// </summary>
    private void Sync()
    {
        if (_busy)
        {
            _rerunSync = true;
            return;
        }
        var now = DateTime.UtcNow;

        // Closed windows: their slots stay, free for the window when it comes back.
        var previous = _open.ToDictionary(w => w.Handle);
        var windows = ReadWindows();
        var openHandles = windows.Select(w => w.Handle).ToHashSet();
        foreach (var handle in _map.Keys.Where(h => !openHandles.Contains(h)).ToList())
        {
            if (previous.TryGetValue(handle, out var closed))
                Log.Info($"Closed: {Describe(closed)}");
            _provisional.Remove(_map[handle]); // a slot made for it while settling is a real one now
            _map.Remove(handle);
            _openedAt.Remove(handle);
            _unconfirmed.Remove(handle);
        }

        foreach (var window in windows.Where(w => _hidden.Contains(w.Handle) && _map.ContainsKey(w.Handle)))
            Log.Info($"Hidden and shown again: {Describe(window)}");
        _hidden.Clear();

        var fresh = windows.Where(w => !_map.ContainsKey(w.Handle)).ToList();
        foreach (var window in fresh)
            _openedAt[window.Handle] = now;

        // Windows that came to this virtual desktop, as when switching to it, have buttons to put in their places.
        var moved = windows.Any(w => !w.Elsewhere && previous.TryGetValue(w.Handle, out var before) && before.Elsewhere);
        var settling = windows.Where(w => _openedAt.ContainsKey(w.Handle)).ToList();
        if (settling.Count > 0)
        {
            var before = settling.ToDictionary(w => w.Handle, w => _map.GetValueOrDefault(w.Handle));
            // Apps with a window open that isn't settling were running already: their new windows are new ones.
            var running = windows.Where(w => !_openedAt.ContainsKey(w.Handle))
                .Select(w => w.ExePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            moved = Ordering.Rematch(settling, _state.Entries, _map, _provisional, now, running);
            foreach (var window in settling)
            {
                var id = _map[window.Handle];
                if (before[window.Handle] == id)
                    continue;
                var what = _provisional.Contains(id) ? "New" : before[window.Handle] is null ? "Reopened" : "Recognised again";
                Log.Info($"{what}: {Describe(window)}");
            }
        }

        // Settled windows whose title didn't fit their slot: one whose title now clearly fits a free slot of its app
        // takes that slot. That's how a document opened later from Word's start screen, or reopened from Word's
        // recovery pane, finds its place.
        foreach (var window in windows.Where(w => _unconfirmed.Contains(w.Handle) && !IsSettling(w.Handle)))
        {
            if (!Ordering.MoveToBetterSlot(window, _state.Entries, _map))
                continue;
            Log.Info($"Found its place by its new title: {Describe(window)}");
            moved = true;
        }
        UpdateConfirmed(windows.Where(w => IsSettling(w.Handle) || _unconfirmed.Contains(w.Handle)));

        // A slot keeps the title it's matched by while its window is settling or unconfirmed.
        Ordering.RefreshFingerprints(windows.Where(w => !_unconfirmed.Contains(w.Handle) &&
                (!IsSettling(w.Handle) || _provisional.Contains(_map[w.Handle]))),
            _state.Entries, _map, now);
        Ordering.Touch(windows.Where(w => _unconfirmed.Contains(w.Handle) && !IsSettling(w.Handle)), _state.Entries, _map, now);
        Save();

        if (moved)
            _ = ApplyAsync(fresh.Count > 0 ? "windows opened" : "windows recognised or came to this desktop");
        else
            RefreshLayout();
    }

    private void UpdateConfirmed(IEnumerable<AppWindow> windows)
    {
        foreach (var window in windows)
        {
            if (Ordering.IsConfirmed(window, _state.Entries, _map, _provisional, !IsSettling(window.Handle)))
                _unconfirmed.Remove(window.Handle);
            else
                _unconfirmed.Add(window.Handle);
        }
    }

    /// <summary>
    /// The user put an app's windows in this order, so each keeps the slot it has, however recently it opened and
    /// whatever its title: matched again, it could take another's slot and undo that.
    /// </summary>
    private void KeepSlots(IReadOnlyList<IntPtr> order)
    {
        var exes = _open.ToDictionary(w => w.Handle, w => w.ExePath);
        var dragged = order.ToHashSet();
        var before = Ordering.InSavedOrder(_open.Where(w => dragged.Contains(w.Handle)), _state.Entries, _map)
            .Select(w => w.Handle)
            .ToList();
        var arranged = Ordering.Rearranged(before, order.Where(exes.ContainsKey).ToList(), h => exes[h]);
        foreach (var handle in arranged)
        {
            _openedAt.Remove(handle);
            _provisional.Remove(_map[handle]);
            _unconfirmed.Remove(handle);
        }
        Ordering.RefreshFingerprints(_open.Where(w => arranged.Contains(w.Handle)), _state.Entries, _map, DateTime.UtcNow);
    }

    /// <summary>
    /// Saves the open windows' titles when they've changed, such as a browser window's as its tabs change: after a
    /// restart, the windows are recognised by the titles they had last, and no event comes before the PC goes off.
    /// </summary>
    private void SaveTitles()
    {
        var now = DateTime.UtcNow;
        if (now - _lastTitleSave < TitleSaveInterval)
            return;
        var titles = _state.Entries.ToDictionary(e => e.Id, e => e.Title);
        var own = _open.Where(w => _map.ContainsKey(w.Handle) && !_unconfirmed.Contains(w.Handle) && !IsSettling(w.Handle)).ToList();
        if (own.All(w => titles.GetValueOrDefault(_map[w.Handle]) == w.Title))
            return;
        _lastTitleSave = now;
        Ordering.RefreshFingerprints(own, _state.Entries, _map, now);
        Save();
    }

    private bool IsSettling(IntPtr handle) =>
        _openedAt.TryGetValue(handle, out var openedAt) && DateTime.UtcNow - openedAt < SettleTime;

    /// <summary>Windows open for longer than <see cref="SettleTime"/> keep their slots; their slots take their current titles.</summary>
    private void FinishSettling()
    {
        var settled = _openedAt.Keys.Where(h => !IsSettling(h)).ToList();
        if (settled.Count == 0)
            return;
        foreach (var handle in settled)
        {
            _openedAt.Remove(handle);
            if (_map.TryGetValue(handle, out var id))
                _provisional.Remove(id);
        }
        UpdateConfirmed(_open.Where(w => settled.Contains(w.Handle) && _map.ContainsKey(w.Handle)));
        var done = settled.Where(h => !_unconfirmed.Contains(h)).ToHashSet();
        Ordering.RefreshFingerprints(_open.Where(w => done.Contains(w.Handle)), _state.Entries, _map, DateTime.UtcNow);
        Save();
    }

    /// <summary>
    /// The open windows, those on other virtual desktops included: they're still open, with their slots, though only
    /// the ones on this desktop have buttons on its taskbar to move or read.
    /// </summary>
    private List<AppWindow> ReadWindows()
    {
        _open = AppWindows.Enumerate(otherDesktops: true).Where(w => !IsIgnored(w.ExePath)).ToList();
        return _open;
    }

    private bool IsIgnored(string exePath) => _state.Settings.IsIgnored(exePath);

    /// <summary>The taskbar's buttons as last read, with their windows. Read by the drag hook's thread.</summary>
    public TaskbarLayout Layout => _layout;

    /// <summary>The windows' handles in taskbar order, with their current titles; null when it can't be read.</summary>
    private static IReadOnlyList<IntPtr>? ReadTaskbarOrder(IEnumerable<IntPtr> handles)
    {
        var windows = handles.Select(h => AppWindows.TryDescribe(h)).OfType<AppWindow>().ToList();
        // On Windows 11, the apps' order, each app's windows as they're asked for: so apps already in order are left be.
        if (TaskbarDiagnostics.IsWindows11)
        {
            return TaskbarLayout.BuildByApp(windows, Windows11Taskbar.GetButtons(), GroupOf, AppNames.Of,
                w => NativeMethods.PackagedAppIdOf(w.Handle)).WindowOrder;
        }
        return Taskbar.TryGetOrder(windows, out _, out _)?.Select(w => w.Handle).ToList();
    }

    private void RunPendingSync()
    {
        if (_pendingApply is { } reason)
        {
            _pendingApply = null;
            _ = ApplyAsync(reason);
        }
        if (_rerunSync)
        {
            _rerunSync = false;
            ScheduleSync();
        }
    }

    /// <summary>
    /// Every few seconds: reads the taskbar's buttons, for dragging, and, when each window has its own button and their
    /// order differs from the saved one (buttons moved some other way, such as by another tool), saves it.
    /// </summary>
    private async Task OnTickAsync()
    {
        if (_busy || _syncTimer.Enabled)
            return;
        FinishSettling();

        var windows = ReadWindows().Where(w => _map.ContainsKey(w.Handle) && !w.Elsewhere).ToList();
        SaveTitles();
        _busy = true;
        var changes = _layoutChanges;
        TaskbarLayout layout;
        try
        {
            layout = await ReadLayoutAsync(windows);
        }
        finally
        {
            _busy = false;
        }

        // While windows settle, or just after a reorder, their buttons are still being put in place.
        var canLearn = _settled && _openedAt.Count == 0 && DateTime.UtcNow - _lastApply >= QuietAfterApply && windows.Count >= 2;
        // Not when a thumbnail was dropped, or windows came or went, while the taskbar was being read.
        if (canLearn && changes == _layoutChanges && _pendingApply is null && !_rerunSync && !_syncTimer.Enabled)
            await RestoreThumbnailsAsync(layout);
        if (canLearn && layout.WindowOrder is null)
        {
            if (layout.Problem != _lastProblem)
                Log.Info($"Can't learn the taskbar's order: {layout.Problem} ({layout.Detail}).");
            _lastProblem = layout.Problem;
        }
        else if (canLearn && layout.WindowOrder is { } taskbar)
        {
            _lastProblem = null;
            var stillOpen = taskbar.All(_map.ContainsKey);
            var saved = Ordering.InSavedOrder(windows, _state.Entries, _map).Select(w => w.Handle).ToList();
            // A new order set while the taskbar was being read, such as by a drop, wins over what was read.
            if (stillOpen && _pendingApply is null && !taskbar.SequenceEqual(saved))
            {
                _state.Entries = Ordering.ReorderOpenEntries(_state.Entries, taskbar, _map);
                Save();
                Log.Info("Learned a new order from the taskbar.");
            }
        }

        RunPendingSync();
    }

    /// <summary>
    /// Puts a combined button's thumbnails back in the saved order when Explorer shows them in another. It adds a
    /// window's button last again when the window is hidden and shown, for one, which opens and closes no window.
    /// Waits while a preview is open, as a thumbnail may be being dragged in it. Only with the DLL in Explorer, which
    /// is what says the order they're really in.
    /// </summary>
    private async Task RestoreThumbnailsAsync(TaskbarLayout layout)
    {
        var misplaced = layout.Misplaced();
        if (misplaced.Count == 0)
        {
            _restoredFrom = [];
            return;
        }
        var shown = misplaced.SelectMany(p => p.Group.Windows).ToList();
        if (shown.SequenceEqual(_restoredFrom) || Taskbar.OpenPreview() is not null)
            return;
        _restoredFrom = shown;

        _busy = true;
        try
        {
            foreach (var (group, readd) in misplaced)
            {
                var titles = _open.ToDictionary(w => w.Handle, w => w.Title);
                Log.Info($"Explorer changed the order of \"{group.Button.Name}\" to: " +
                         $"{string.Join(" | ", group.Windows.Select(h => titles.GetValueOrDefault(h, "?")))}. " +
                         $"Putting back {readd.Count} of {group.Windows.Count}.");
                await Task.Run(() => Taskbar.PutBack(readd));
            }
        }
        finally
        {
            _lastApply = DateTime.UtcNow;
            _busy = false;
        }
        RefreshLayout();
    }

    private bool _readLayoutAgain;

    // Counts the changes made to the layout without reading it (a thumbnail dropped): a read begun before one is out of date.
    private int _layoutChanges;

    /// <summary>The DLL in Explorer, when it's there, for the order a combined button's thumbnails are really in.</summary>
    public Func<TaskbarHook?>? Hook { get; set; }

    private async Task RefreshLayoutAsync()
    {
        // Asked while it's being read: read again once that's done, as what changed may have been read already.
        if (_readingLayout)
        {
            _readLayoutAgain = true;
            return;
        }
        _readingLayout = true;
        try
        {
            do
            {
                _readLayoutAgain = false;
                var windows = _open.Where(w => _map.ContainsKey(w.Handle) && !w.Elsewhere).ToList();
                await ReadLayoutAsync(windows);
            }
            while (_readLayoutAgain);
        }
        finally
        {
            _readingLayout = false;
        }
    }

    private async Task<TaskbarLayout> ReadLayoutAsync(List<AppWindow> windows)
    {
        // In their saved order, which is the order of a combined button's thumbnails once the buttons are put in it.
        var inOrder = Ordering.InSavedOrder(windows, _state.Entries, _map).ToList();
        var changes = _layoutChanges;
        var (layout, read, buttons) = await Task.Run(() =>
        {
            try
            {
                // Windows 11's buttons are apps', which only UI Automation lists.
                if (TaskbarDiagnostics.IsWindows11)
                {
                    var apps = Windows11Taskbar.GetButtons();
                    var byApp = TaskbarLayout.BuildByApp(inOrder, apps, GroupOf, AppNames.Of, w => NativeMethods.PackagedAppIdOf(w.Handle));
                    return (byApp, Windows11Taskbar.LastRead, apps.Count);
                }
                var hook = Hook?.Invoke();
                var found = Taskbar.GetButtons();
                var built = TaskbarLayout.Build(inOrder, found, GroupOf,
                    hook is null ? null : group => hook.Order(group[0], TimeSpan.FromSeconds(1)));
                return (built, Taskbar.LastRead, found.Count);
            }
            catch (Exception ex)
            {
                var read = TaskbarDiagnostics.IsWindows11 ? Windows11Taskbar.LastRead : Taskbar.LastRead;
                return (TaskbarLayout.Failed($"{ex.GetType().Name}: {ex.Message}"), read, 0);
            }
        });
        if (changes == _layoutChanges)
            _layout = layout;
        LogLayout(layout, read, buttons, windows.Count);
        return layout;
    }

    private string? _lastLayoutSummary;

    /// <summary>
    /// Says in the log what reading the taskbar found, when that changes: how many buttons, how many of them were
    /// matched to windows, and why not. When none was found with windows open, it also lists the taskbars' windows, to
    /// see how this Windows builds its taskbar.
    /// </summary>
    private void LogLayout(TaskbarLayout layout, string read, int buttons, int windows)
    {
        var problem = layout.Problem is { } p ? $"; {p} ({layout.Detail})" : layout.Detail is { } d ? $"; {d}" : "";
        var matched = TaskbarDiagnostics.IsWindows11
            ? $"{layout.Groups.Count} of them matched to apps with {layout.Groups.Sum(g => g.Windows.Count)} of the"
            : $"{layout.Buttons.Count(b => b.IsWindow)} of them matched to the";
        var summary = $"Read the taskbar: {buttons} buttons, {matched} {windows} windows open{problem}. Found: {read}.";
        if (summary == _lastLayoutSummary)
            return;
        _lastLayoutSummary = summary;
        Log.Info(summary);
        if (buttons == 0 && windows > 0)
        {
            Log.Info("No taskbar buttons found. The taskbar's windows:" + Environment.NewLine + TaskbarDiagnostics.DescribeTaskbars());
            LogAutomationOnce();
        }
    }

    private bool _automationLogged;

    /// <summary>
    /// On Windows 11, once a run, says in the log how UI Automation shows the taskbar, where Windows 11 lists its buttons,
    /// to learn how to read them there.
    /// </summary>
    private void LogAutomationOnce()
    {
        if (_automationLogged || !TaskbarDiagnostics.IsWindows11)
            return;
        _automationLogged = true;
        Log.Start(() => Task.Run(() =>
            Log.Info("The taskbar as UI Automation shows it:" + Environment.NewLine + TaskbarDiagnostics.DescribeTaskbarAutomation())),
            "Describing the taskbar through UI Automation");
    }

    /// <summary>What the taskbar groups the window's button under: the AppUserModelID it set, or else its app.</summary>
    private static string GroupOf(AppWindow window) => NativeMethods.AppIdOf(window.Handle) ?? window.ExePath;

    private void Save() => _store.Save(_state);

    private static string Describe(AppWindow window) =>
        $"{Path.GetFileName(window.ExePath)} \"{window.Title}\" ({window.ClassName})";

    public void Dispose()
    {
        _events?.Dispose();
        _syncTimer.Dispose();
        _learnTimer.Dispose();
    }
}
