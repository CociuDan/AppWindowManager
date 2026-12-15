namespace AppWindowManager;

/// <summary>
/// The notification-area icon, the app's only sight: a menu with Start with Windows and Exit. Like 7+ Taskbar
/// Tweaker, the order is set by dragging buttons on the taskbar itself. Owns the order manager.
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

    /// <param name="announce">Whether to say it's running, as when opened by hand rather than with Windows.</param>
    /// <param name="announceRequests">Set when it's opened again while running.</param>
    public TrayContext(bool announce, EventWaitHandle announceRequests)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        var startWithWindows = new ToolStripMenuItem("Start with Windows") { Checked = Startup.IsEnabled, CheckOnClick = true };
        startWithWindows.CheckedChanged += (_, _) => SetStartWithWindows(startWithWindows.Checked);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Put the buttons back in order", null, async (_, _) => await _manager.ApplyAsync("asked from the menu"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(startWithWindows);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        menu.Opening += (_, _) => startWithWindows.Checked = Startup.IsEnabled;

        _tray = new NotifyIcon
        {
            Icon = _icon,
            Text = Name,
            ContextMenuStrip = menu,
            Visible = true,
        };

        _taskbarWatcher = new TaskbarWatcher(() =>
        {
            _manager.OnTaskbarRecreated();
            StartHook();
        });
        _announceWait = ThreadPool.RegisterWaitForSingleObject(announceRequests,
            (_, _) => _ui.Post(_ => Announce(), null), null, Timeout.Infinite, executeOnlyOnce: false);

        Startup.Refresh();
        _manager.Start();
        if (_manager.Settings.DragToReorder)
        {
            StartHook();
            _hookCheck.Tick += (_, _) => { if (_hook is not { IsAlive: true }) StartHook(); };
            _hookCheck.Start();
            _manager.Hook = () => _hook is { IsAlive: true } hook ? hook : null;
            _drag = new TaskbarDrag(() => _manager.Layout, _manager.RefreshLayout, _manager.OnDropped, _ui,
                () => _hook is { IsAlive: true } hook ? hook : null);
        }
        if (announce) Announce();
    }

    /// <summary>
    /// Sets the DLL in Explorer, again after Explorer restarts. Without it, dragging thumbnails still works, with a
    /// picture of them making way rather than the thumbnails themselves.
    /// </summary>
    private void StartHook()
    {
        _hook?.Dispose();
        _hook = TaskbarHook.TryStart(out string? problem);
        if (_hook is not null)
        {
            _hook.Moved += reply =>
            {
                bool failed = reply.StartsWith("error=", StringComparison.Ordinal);
                if (failed) _drag?.LiveMoveFailed();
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
    private void Announce() => _tray.ShowBalloonTip(5000, $"{Name} is running", HowTo, ToolTipIcon.None);

    private static void SetStartWithWindows(bool enabled)
    {
        try
        {
            if (Startup.IsEnabled != enabled) Startup.Set(enabled);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not change Start with Windows: {ex.Message}");
            MessageBox.Show($"Couldn't change Start with Windows: {ex.Message}", "App Window Manager",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void ExitThreadCore()
    {
        _tray.Visible = false;
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _announceWait.Unregister(null);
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
            if (_taskbarCreated != 0 && (uint)m.Msg == _taskbarCreated) _onRecreated();
            base.WndProc(ref m);
        }
    }
}

/// <summary>The app's icon (Assets/AppIcon.ico): three taskbar buttons lined up in order.</summary>
internal static class AppIcon
{
    /// <summary>The icon at the given size, picked from the sizes the .ico holds.</summary>
    public static Icon Load(Size size)
    {
        using Stream stream = typeof(AppIcon).Assembly.GetManifestResourceStream("AppIcon.ico")
            ?? throw new InvalidOperationException("The app icon is missing from the build.");
        return new Icon(stream, size);
    }
}
