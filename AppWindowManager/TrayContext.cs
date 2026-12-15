using AppWindowManager.Shared;

namespace AppWindowManager;

/// <summary>
/// The notification-area icon, the app's only sight: a menu with Start with Windows, updates and Exit. Like 7+ Taskbar
/// Tweaker, the order is set by dragging buttons on the taskbar itself. Owns the order manager and the updater's client.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private const string Name = "App Window Manager";
    private const string HowTo = "Drag buttons on the taskbar to set their order; it's kept when apps and Windows restart.";

    private readonly OrderManager _manager = new(Store.Default);
    private readonly NotifyIcon _tray;
    private readonly Icon _icon = AppIcon.Load(SystemInformation.SmallIconSize);
    private readonly TaskbarWatcher _taskbarWatcher;
    private TaskbarDrag? _drag;
    private volatile TaskbarHook? _hook; // the DLL in Explorer, for live thumbnail drags; null when it couldn't be set
    private readonly System.Windows.Forms.Timer _hookCheck = new() { Interval = 5000 };
    private string? _hookProblem;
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

    /// <param name="announce">Whether to say it's running, as when opened by hand rather than with Windows.</param>
    /// <param name="announceRequests">Set when it's opened again while running.</param>
    public TrayContext(bool announce, EventWaitHandle announceRequests)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        var startWithWindows = new ToolStripMenuItem("Start with Windows") { Checked = Startup.IsEnabled, CheckOnClick = true };
        startWithWindows.CheckedChanged += (_, _) => SetStartWithWindows(startWithWindows.Checked);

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

        menu.Items.Add("Put the buttons back in order", null,
            (_, _) => Log.Start(() => _manager.ApplyAsync("asked from the menu"), "Putting the buttons back in order"));
        menu.Items.Add(new ToolStripSeparator());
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
            StartHook();
        });
        _announceWait = ThreadPool.RegisterWaitForSingleObject(announceRequests,
            (_, _) => _ui.Post(_ => Announce(), null), null, Timeout.Infinite, executeOnlyOnce: false);

        Startup.Refresh();
        _manager.Start();
        if (_manager.Settings.DragToReorder)
        {
            StartHook();
            _hookCheck.Tick += (_, _) =>
            {
                if (_hook is not { IsAlive: true })
                    StartHook();
            };
            _hookCheck.Start();
            _manager.Hook = () => _hook is { IsAlive: true } hook ? hook : null;
            _drag = new TaskbarDrag(() => _manager.Layout, _manager.RefreshLayout, _manager.OnDropped, _ui,
                () => _hook is { IsAlive: true } hook ? hook : null);
        }
        if (announce)
            Announce();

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
        Task<UpdateStatus> check = _updater.CheckNowAsync();
        while (await Task.WhenAny(check, Task.Delay(StageCheckEvery)) != check)
            ShowStage(await _updater.StatusNowAsync());
        UpdateStatus status = await check;
        FinishChecking();

        // A new version is announced as usual.
        switch (status.State)
        {
            case UpdateState.None:
                ShowNotification("No update", $"Version {_updater.CurrentVersion} is the latest.");
                break;
            case UpdateState.Failed:
                ShowNotification("Couldn't check for updates", "Check your internet connection and try again later.");
                break;
        }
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
        UpdateStatus status = await _updater.StatusNowAsync();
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

        Log.Info($"Installing version {_readyVersion}.");
        if (await _updater.InstallAsync())
        {
            Log.Info("The updater took the update, so the app closes.");
            ExitThread();
            return;
        }

        _installing = false;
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
