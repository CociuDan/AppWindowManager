using System.ComponentModel;
using System.Diagnostics;
using AppWindowManager.Shared;

namespace AppWindowManager;

/// <summary>
/// The notification-area icon, the app's only sight: a menu with the settings, updates, the log and Exit. Like 7+
/// Taskbar Tweaker, the order is set by dragging buttons on the taskbar itself. Owns the order manager and the updater's
/// client.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private const string Name = "App Window Manager";
    private const string HowTo = "Drag app icons on the taskbar to set their order; it's kept when apps and Windows restart.";

    private readonly OrderManager _manager = new(Store.Default);
    private readonly NotifyIcon _tray;
    private readonly Icon _icon = AppIcon.Load(SystemInformation.SmallIconSize);
    private readonly TaskbarWatcher _taskbarWatcher;
    private TaskbarDrag? _drag;
    private readonly PreviewProbe? _probe; // on Windows 11, finds out how its taskbar preview can be read
    private volatile TaskbarHook? _hook; // the DLL in Explorer, for live thumbnail drags; null when it couldn't be set
    private readonly System.Windows.Forms.Timer _hookCheck = new() { Interval = 5000 };
    private string? _hookProblem;
    private volatile TaskbarMouseOptions _mouse = new(false, false, false); // read by the mouse hook's thread
    private readonly HotKeys _hotKeys = new();
    private readonly FocusMode _focus = new();
    private WindowSwitcher? _switcher;

    // The keyboard shortcuts: Win+Alt with a key Windows 10 doesn't use. One another app has taken is marked in the menu.
    private const uint WinAlt = NativeMethods.MOD_WIN | NativeMethods.MOD_ALT;
    private static readonly HotKey MoveBackKey = new(WinAlt, Keys.Left, "Win+Alt+Left", Repeats: true);
    private static readonly HotKey MoveOnKey = new(WinAlt, Keys.Right, "Win+Alt+Right", Repeats: true);
    private static readonly HotKey PutBackKey = new(WinAlt, Keys.O, "Win+Alt+O");
    private static readonly HotKey FindKey = new(WinAlt, Keys.Space, "Win+Alt+Space");
    private static readonly HotKey FocusKey = new(WinAlt, Keys.H, "Win+Alt+H");

    /// <summary>The shortcuts as the menu lists them: the keys as written, what they do, and the shortcuts themselves.</summary>
    private static readonly (string Keys, string Does, HotKey[] HotKeys)[] ShortcutList =
    [
        ($"{MoveBackKey.Text} / Right", "Move the app icon of the window in front", [MoveBackKey, MoveOnKey]),
        (PutBackKey.Text, "Put the app icons back in order", [PutBackKey]),
        (FindKey.Text, "Find a window", [FindKey]),
        (FocusKey.Text, "Focus on the app in front, or stop", [FocusKey]),
    ];

    private readonly List<(ToolStripMenuItem Item, string Does, HotKey[] HotKeys)> _shortcutItems = [];

    private readonly RegisteredWaitHandle _announceWait;
    private readonly SynchronizationContext _ui;

    private readonly AppUpdater _updater = new();
    private readonly ToolStripMenuItem _updateItem;
    private readonly ToolStripMenuItem _skipItem;
    private readonly ToolStripSeparator _updateSeparator;
    private readonly Font _updateFont;
    private string? _readyVersion;
    private bool _balloonIsUpdate; // whether clicking the notification showing installs the update
    private bool _installing;

    // Check for updates, which says how far a check has got, as BluetoothAudioManager's Check now button does: the
    // app has no window to show it in otherwise.
    private const string CheckText = "Check for updates";
    private const string CheckingText = "Checking…";
    private const string PreparingText = "Preparing for install…";
    private static readonly TimeSpan StageCheckEvery = TimeSpan.FromMilliseconds(500);
    private ToolStripMenuItem? _checkItem;
    private bool _checking;
    private bool _keepMenuOpen;

    /// <param name="announceRequests">Set when it's opened again while running, to say it's running already.</param>
    public TrayContext(EventWaitHandle announceRequests)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        var startWithWindows = new ToolStripMenuItem("Start with Windows") { Checked = Startup.IsEnabled, CheckOnClick = true };
        startWithWindows.CheckedChanged += (_, _) => SetStartWithWindows(startWithWindows.Checked);

        // The settings, which once took editing order.json with the app closed.
        var drag = new ToolStripMenuItem("Drag to reorder") { CheckOnClick = true };
        drag.Click += (_, _) => ChangeMouse(s => s.DragToReorder = drag.Checked, $"dragging buttons {OnOff(drag.Checked)}");
        var scroll = new ToolStripMenuItem("Scroll to switch windows") { CheckOnClick = true };
        scroll.Click += (_, _) => ChangeMouse(s => s.ScrollToSwitch = scroll.Checked, $"scrolling over buttons {OnOff(scroll.Checked)}");
        var middle = new ToolStripMenuItem("Middle-click to close") { CheckOnClick = true };
        middle.Click += (_, _) => ChangeMouse(s => s.MiddleClickToClose = middle.Checked, $"middle-click to close {OnOff(middle.Checked)}");
        var shortcutsOn = new ToolStripMenuItem("Use keyboard shortcuts") { CheckOnClick = true };
        shortcutsOn.Click += (_, _) =>
        {
            _manager.ChangeSetting(s => s.KeyboardShortcuts = shortcutsOn.Checked, $"keyboard shortcuts {OnOff(shortcutsOn.Checked)}");
            ApplyShortcuts();
        };
        var shortcuts = new ToolStripMenuItem("Keyboard shortcuts");
        shortcuts.DropDownItems.Add(shortcutsOn);
        shortcuts.DropDownItems.Add(new ToolStripSeparator());
        foreach (var (keys, does, hotKeys) in ShortcutList)
        {
            var item = new ToolStripMenuItem(does) { ShortcutKeyDisplayString = keys, Enabled = false };
            shortcuts.DropDownItems.Add(item);
            _shortcutItems.Add((item, does, hotKeys));
        }
        var dontReorder = new ToolStripMenuItem("Don't reorder");
        dontReorder.DropDownItems.Add(new ToolStripMenuItem("…")); // filled in as it opens; one item shows the arrow
        dontReorder.DropDownOpening += (_, _) => FillDontReorder(dontReorder);

        // For when something's wrong: the log, and the other way of moving taskbar buttons, should the usual one not.
        var hideShow = new ToolStripMenuItem("App icons don't move: hide and show windows instead (flickers)")
        {
            CheckOnClick = true,
        };
        hideShow.Click += (_, _) =>
            _manager.SetReorderMethod(hideShow.Checked ? ReorderMethod.HideShow : ReorderMethod.TaskbarList);
        var troubleshooting = new ToolStripMenuItem("Troubleshooting");
        troubleshooting.DropDownItems.Add("Open log", null, (_, _) => OpenLog());
        troubleshooting.DropDownItems.Add(hideShow);

        var menu = new ContextMenuStrip();

        // Hidden until the updater has an update downloaded and ready.
        _updateFont = new Font(menu.Font, FontStyle.Bold);
        _updateItem = new ToolStripMenuItem { Font = _updateFont, Visible = false };
        _updateItem.Click += (_, _) => Log.Start(InstallUpdateAsync, "Installing the update");
        _skipItem = new ToolStripMenuItem("Skip this version") { Visible = false };
        _skipItem.Click += (_, _) => Log.Start(DismissUpdateAsync, "Skipping the update");
        _updateSeparator = new ToolStripSeparator { Visible = false };
        menu.Items.Add(_updateItem);
        menu.Items.Add(_skipItem);
        menu.Items.Add(_updateSeparator);

        menu.Items.Add("Put the app icons back in order", null, (_, _) => PutButtonsBack());
        menu.Items.Add("Find a window…", null, (_, _) => FindWindow());
        menu.Items.Add(new ToolStripSeparator());
        // Windows 11 drags app buttons itself, and has no window's own button to middle-click; its thumbnails are dragged.
        middle.Visible = !TaskbarDiagnostics.IsWindows11;
        menu.Items.Add(drag);
        menu.Items.Add(scroll);
        menu.Items.Add(middle);
        menu.Items.Add(shortcuts);
        menu.Items.Add(dontReorder);
        menu.Items.Add(startWithWindows);
        menu.Items.Add(new ToolStripSeparator());

        // Only the installed app has the updater to ask.
        ToolStripMenuItem? automatic = null;
        if (_updater.CurrentVersion is { } version)
        {
            _checkItem = new ToolStripMenuItem(CheckText);
            _checkItem.Click += (_, _) => Log.Start(CheckForUpdatesAsync, "Checking for updates");
            menu.Items.Add(_checkItem);
            automatic = new ToolStripMenuItem("Check for updates automatically") { CheckOnClick = true };
            automatic.Click += (_, _) => Log.Start(() => SetAutomaticAsync(automatic), "Changing automatic update checks");
            menu.Items.Add(automatic);
            menu.Items.Add(new ToolStripMenuItem($"Version {version}") { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());
        }

        menu.Items.Add(troubleshooting);
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        // Clicking Check for updates leaves the menu open, so it shows how the check is going.
        menu.ItemClicked += (_, e) => _keepMenuOpen = e.ClickedItem == _checkItem;
        menu.Closing += (_, e) =>
        {
            if (_keepMenuOpen && e.CloseReason == ToolStripDropDownCloseReason.ItemClicked)
                e.Cancel = true;
            _keepMenuOpen = false;
        };
        menu.Opening += (_, _) =>
        {
            startWithWindows.Checked = Startup.IsEnabled;
            drag.Checked = _manager.Settings.DragToReorder;
            scroll.Checked = _manager.Settings.ScrollToSwitch;
            middle.Checked = _manager.Settings.MiddleClickToClose;
            shortcutsOn.Checked = _manager.Settings.KeyboardShortcuts;
            hideShow.Checked = _manager.Settings.ReorderMethod == ReorderMethod.HideShow;
            Log.Start(FollowWorkInProgressAsync, "Following the updater's work");
            if (automatic is not null)
                Log.Start(() => ShowAutomaticAsync(automatic), "Asking the updater about automatic checks");
        };

        _tray = new NotifyIcon
        {
            Icon = _icon,
            Text = Name,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.BalloonTipClicked += (_, _) =>
        {
            if (_balloonIsUpdate)
                Log.Start(InstallUpdateAsync, "Installing the update");
        };
        _tray.BalloonTipClosed += (_, _) => _balloonIsUpdate = false;

        _taskbarWatcher = new TaskbarWatcher(() =>
        {
            Log.Start(_manager.OnTaskbarRecreatedAsync, "Putting the buttons back after Explorer restarted");
            if (_manager.Settings.DragToReorder)
                StartHook();
        });
        _announceWait = ThreadPool.RegisterWaitForSingleObject(announceRequests,
            (_, _) => _ui.Post(_ => Announce(), null), null, Timeout.Infinite, executeOnlyOnce: false);

        Startup.Refresh();
        Log.Info("The taskbar's windows:" + Environment.NewLine + TaskbarDiagnostics.DescribeTaskbars());
        _manager.Start();
        _hookCheck.Tick += (_, _) =>
        {
            if (_hook is not { IsAlive: true })
                StartHook();
        };
        ApplyMouse();
        ApplyShortcuts();
        if (TaskbarDiagnostics.IsWindows11)
            _probe = new PreviewProbe(DescribeMouse);

        // A downloaded update only installs when it's chosen, never by itself.
        _updater.UpdateReady += OnUpdateReady;
        _updater.Start();
    }

    protected override void ExitThreadCore()
    {
        _tray.Visible = false;
        base.ExitThreadCore();
    }

    private void OnUpdateReady(string version)
    {
        _readyVersion = version;
        _updateItem.Text = $"Update to {version}";
        _updateItem.Visible = _skipItem.Visible = _updateSeparator.Visible = true;
        Log.Info($"Version {version} is ready to install.");
        ShowNotification("Update ready",
            $"Version {version} is downloaded. Click here, or Update to {version} in the menu, to install it. The window order stays as it is.",
            isUpdate: true);
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_checking)
            return;
        _checking = true;
        ShowStage(new UpdateStatus(UpdateState.None));

        // The check answers once a new version is prepared for install, so meanwhile the item says how far it got.
        var check = _updater.CheckNowAsync();
        while (await Task.WhenAny(check, Task.Delay(StageCheckEvery)) != check)
            ShowStage(await _updater.StatusNowAsync());
        var status = await check;
        FinishChecking();

        // A new version is announced as usual. Finding none needs no notification: the item going back to Check for
        // updates says the check is over.
        if (status.State == UpdateState.Failed)
            ShowNotification("Couldn't check for updates", "GitHub didn't give the latest version. Try again later.");
    }

    // It's for everyone on the PC, so another person may have changed it.
    private async Task ShowAutomaticAsync(ToolStripMenuItem automatic)
    {
        if (await _updater.IsAutomaticAsync() is { } on)
            automatic.Checked = on;
    }

    // A version the updater started preparing by itself shows the same way when the menu opens, until it's ready.
    private async Task FollowWorkInProgressAsync()
    {
        if (_checkItem is null || _checking)
            return;
        var status = await _updater.StatusNowAsync();
        if (status.State != UpdateState.Preparing || _checking)
            return;

        _checking = true;
        while (status.State == UpdateState.Preparing)
        {
            ShowStage(status);
            await Task.Delay(StageCheckEvery);
            status = await _updater.StatusNowAsync();
        }
        // Announced by the app's regular look at the updater, as it found it by itself.
        FinishChecking();
    }

    private void ShowStage(UpdateStatus status)
    {
        if (_checkItem is null)
            return;
        _checkItem.Text = status.State == UpdateState.Preparing ? PreparingText : CheckingText;
        _checkItem.Enabled = false;
    }

    private void FinishChecking()
    {
        if (_checkItem is not null)
        {
            _checkItem.Text = CheckText;
            _checkItem.Enabled = true;
        }
        _checking = false;
    }

    private async Task SetAutomaticAsync(ToolStripMenuItem item)
    {
        var wanted = item.Checked;
        if (!await _updater.SetAutomaticAsync(wanted))
        {
            item.Checked = !wanted;
            ShowNotification("Couldn't change it", "The updater didn't respond. Try again in a moment.");
        }
    }

    /// <summary>
    /// Asks the updater to install the downloaded version, then closes, and the updater opens the app again. The
    /// saved order is kept, and the taskbar buttons stay where they are meanwhile.
    /// </summary>
    private async Task InstallUpdateAsync()
    {
        if (_installing || _readyVersion is null)
            return;
        _installing = true;

        // Shown while the updater checks the download, which can take a few seconds.
        var version = _readyVersion;
        _updateItem.Text = $"Installing {version}…";
        _updateItem.Enabled = false;
        Log.Info($"Installing version {version}.");
        if (await _updater.InstallAsync())
        {
            Log.Info("The updater took the update, so the app closes.");
            ExitThread();
            return;
        }

        _installing = false;
        _updateItem.Text = $"Update to {version}";
        _updateItem.Enabled = true;
        Log.Info($"The updater didn't take version {version}.");
        ShowNotification("Couldn't update", "The updater didn't respond. Try again in a moment.");
    }

    // The menu stops offering it straight away. If the updater couldn't be reached, the files stay, and the update is
    // offered again on its next look at the updater, within a minute.
    private async Task DismissUpdateAsync()
    {
        if (_readyVersion is not { } version)
            return;
        _readyVersion = null;
        _updateItem.Visible = _skipItem.Visible = _updateSeparator.Visible = false;
        if (!await _updater.DismissAsync(version))
            Log.Info($"The updater didn't confirm skipping version {version}.");
    }

    private static string OnOff(bool on) => on ? "on" : "off";

    private void PutButtonsBack() =>
        Log.Start(() => _manager.ApplyAsync("asked for"), "Putting the buttons back in order");

    private void FindWindow()
    {
        _switcher ??= new WindowSwitcher();
        _switcher.Open();
    }

    private void ChangeMouse(Action<Settings> change, string what)
    {
        _manager.ChangeSetting(change, what);
        ApplyMouse();
    }

    /// <summary>
    /// Watches the mouse on the taskbar while any of its actions is on, and sets the DLL in Explorer, which moves
    /// thumbnails, while dragging is on. Each comes off when it's not needed, so the taskbar is Windows' own again.
    /// </summary>
    private void ApplyMouse()
    {
        var settings = _manager.Settings;
        // Windows 11 has no window's own button to middle-click; dragging there is only its preview's thumbnails.
        var drag = settings.DragToReorder;
        _mouse = new TaskbarMouseOptions(drag, settings.ScrollToSwitch, settings.MiddleClickToClose && !TaskbarDiagnostics.IsWindows11);

        if (drag && !_hookCheck.Enabled)
        {
            StartHook();
            _hookCheck.Start();
            _manager.Hook = () => _hook is { IsAlive: true } hook ? hook : null;
        }
        else if (!drag && _hookCheck.Enabled)
        {
            _hookCheck.Stop();
            _manager.Hook = null;
            _hook?.Dispose();
            _hook = null;
            _hookProblem = null;
        }

        var needed = _mouse.Drag || _mouse.Scroll || _mouse.MiddleClose;
        if (needed && _drag is null)
        {
            _drag = new TaskbarDrag(() => _manager.Layout, () => _mouse, _manager.RefreshLayout, _manager.OnDropped, _ui,
                () => _hook is { IsAlive: true } hook ? hook : null);
        }
        else if (!needed && _drag is not null)
        {
            _drag.Dispose();
            _drag = null;
        }
    }

    /// <summary>The mouse options now, and whether the mouse is watched, for the preview probe.</summary>
    private string DescribeMouse()
    {
        var mouse = _mouse;
        return $"drag to reorder {(mouse.Drag ? "on" : "off")}, scroll to switch {(mouse.Scroll ? "on" : "off")}, " +
               $"mouse {(_drag is null ? "not watched" : "watched")}";
    }

    /// <summary>
    /// Takes the keyboard shortcuts while they're on, and gives them back while they're off. The menu marks any that
    /// another app has taken.
    /// </summary>
    private void ApplyShortcuts()
    {
        _hotKeys.Clear();
        var taken = new HashSet<HotKey>();
        if (_manager.Settings.KeyboardShortcuts)
        {
            Take(MoveBackKey, () => _manager.MoveActive(-1));
            Take(MoveOnKey, () => _manager.MoveActive(1));
            Take(PutBackKey, PutButtonsBack);
            Take(FindKey, FindWindow);
            Take(FocusKey, _focus.Toggle);
        }
        foreach (var (item, does, hotKeys) in _shortcutItems)
            item.Text = hotKeys.Any(taken.Contains) ? $"{does} (taken by another app)" : does;

        void Take(HotKey hotKey, Action action)
        {
            if (!_hotKeys.Add(hotKey, action))
                taken.Add(hotKey);
        }
    }

    /// <summary>
    /// Lists the apps with windows open, and any not reordered that aren't, each ticked when its taskbar buttons aren't
    /// reordered. Clicking one changes it.
    /// </summary>
    private void FillDontReorder(ToolStripMenuItem menu)
    {
        var settings = _manager.Settings;
        var apps = AppWindows.Enumerate().Select(w => w.ExePath)
            .Concat(settings.IgnoredApps)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => (Path: path, Name: AppNames.Of(path)))
            .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        menu.DropDownItems.Clear();
        foreach (var (path, name) in apps)
        {
            var item = new ToolStripMenuItem(name) { Checked = settings.IsIgnored(path), ToolTipText = path };
            item.Click += (_, _) => _manager.SetIgnored(path, !settings.IsIgnored(path));
            menu.DropDownItems.Add(item);
        }
        if (apps.Count == 0)
            menu.DropDownItems.Add(new ToolStripMenuItem("No apps have windows open") { Enabled = false });
    }

    /// <summary>Opens the log in the app Windows opens .log files with, or in Notepad when there's none.</summary>
    private static void OpenLog()
    {
        Log.Info("Log opened from the menu.");
        try
        {
            Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception)
        {
            Process.Start("notepad.exe", $"\"{Log.FilePath}\"")?.Dispose();
        }
    }

    private void ShowNotification(string title, string message, bool isUpdate = false)
    {
        _balloonIsUpdate = isUpdate;
        _tray.ShowBalloonTip(5000, title, message, ToolTipIcon.None);
    }

    /// <summary>
    /// Sets the DLL in Explorer, again after Explorer restarts. Without it, dragging thumbnails still works, with a
    /// picture of them making way rather than the thumbnails themselves.
    /// </summary>
    private void StartHook()
    {
        _hook?.Dispose();
        _hook = TaskbarHook.TryStart(out var problem);
        if (_hook is not null)
        {
            _hook.Moved += reply =>
            {
                var failed = reply.StartsWith("error=", StringComparison.Ordinal);
                if (failed)
                    _drag?.LiveMoveFailed();
                if (failed || reply.Contains("thumbnails=layout") || reply.Contains("thumbnails=unreadable") || reply.Contains("thumbnails=other"))
                    Log.Info("Moving a thumbnail in Explorer: " + reply.Replace('\n', ' '));
            };
            Log.Info("Thumbnails are moved in Explorer while dragged.");
            _hookProblem = null;
        }
        else if (problem != _hookProblem)
        {
            Log.Info($"Thumbnails are moved in a picture of them while dragged, as the DLL couldn't be set in Explorer: {problem}");
            _hookProblem = problem;
        }
    }

    /// <summary>A notification that it's running and how it's used, as it has no window to show.</summary>
    private void Announce() => ShowNotification($"{Name} is running", HowTo);

    private static void SetStartWithWindows(bool enabled)
    {
        try
        {
            if (Startup.IsEnabled != enabled)
                Startup.Set(enabled);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not change Start with Windows: {ex.Message}");
            MessageBox.Show($"Couldn't change Start with Windows: {ex.Message}", "App Window Manager",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _announceWait.Unregister(null);
            _updater.Dispose();
            _updateFont.Dispose();
            _drag?.Dispose();
            _probe?.Dispose();
            _hotKeys.Dispose();
            _switcher?.Dispose();
            _hookCheck.Dispose();
            _hook?.Dispose();
            _taskbarWatcher.DestroyHandle();
            _manager.Dispose();
            _tray.Dispose();
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>A hidden window that hears the "TaskbarCreated" broadcast Explorer sends when it (re)starts.</summary>
    private sealed class TaskbarWatcher : NativeWindow
    {
        private readonly uint _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        private readonly Action _onRecreated;

        public TaskbarWatcher(Action onRecreated)
        {
            _onRecreated = onRecreated;
            CreateHandle(new CreateParams()); // a top-level window, never shown: broadcasts reach it
        }

        protected override void WndProc(ref Message m)
        {
            if (_taskbarCreated != 0 && (uint)m.Msg == _taskbarCreated)
                _onRecreated();
            base.WndProc(ref m);
        }
    }
}

/// <summary>The app's icon (Assets/AppIcon.ico): a white window in front of a gray one, with a white round arrow over the top and a gray one under the bottom swapping them.</summary>
internal static class AppIcon
{
    /// <summary>The icon at the given size, picked from the sizes the .ico holds.</summary>
    public static Icon Load(Size size)
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("AppIcon.ico")
            ?? throw new InvalidOperationException("The app icon is missing from the build.");
        return new Icon(stream, size);
    }
}
