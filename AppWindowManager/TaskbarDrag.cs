using System.Runtime.InteropServices;

namespace AppWindowManager;

/// <summary>Which of the mouse's actions on taskbar buttons are on.</summary>
internal sealed record TaskbarMouseOptions(bool Drag, bool Scroll, bool MiddleClose);

/// <summary>
/// The mouse on the taskbar's window buttons, as in 7+ Taskbar Tweaker. Scrolling over a button brings up its app's
/// windows in turn, middle-clicking a button closes its window, and buttons can be dragged.
/// <para>
/// Drag and drop: press a window's button, drag it along the taskbar, and a line shows where it will go; let go and
/// it's moved there and the order is saved. A right-click while dragging, or letting go off the taskbar, cancels.
/// </para>
/// <para>
/// A low-level mouse hook sees the left button pressed on a window's button first, and holds the press back from the
/// taskbar until it knows what it is. Let go without moving: the click is passed on, so the window comes up or
/// minimises as usual. Moved across the taskbar (up, on a bottom taskbar): the press is passed on, so Windows' own
/// gesture opens the jump list. Moved along the taskbar: it's a drag. Presses anywhere else, pinned apps' buttons
/// included, are never held back.
/// </para>
/// <para>
/// The hook runs on a thread of its own with nothing else to do: Windows unhooks a mouse hook that's ever slow to
/// answer, and the app's own thread can be busy saving or reading the taskbar.
/// </para>
/// </summary>
internal sealed class TaskbarDrag : IDisposable
{
    private static readonly Color Accent = Color.FromArgb(0x60, 0xCD, 0xFF);

    // How long a press on a thumbnail waits for Explorer to say whose thumbnails they are. The mouse waits meanwhile.
    private static readonly TimeSpan PreviewWait = TimeSpan.FromMilliseconds(150);

    private readonly Func<TaskbarLayout> _layout;
    private readonly Func<TaskbarMouseOptions> _options;
    private readonly Action _pressed;
    private readonly Action<IReadOnlyList<IntPtr>, bool> _dropped;
    private readonly ButtonMover _mover = new();
    private readonly Func<TaskbarHook?> _explorer;
    private readonly SynchronizationContext _ui;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();

    // Only touched on the hook's thread.
    private SynchronizationContext? _own;
    private NativeMethods.LowLevelMouseProc? _callback; // kept referenced, or the GC would free it under Windows
    private IntPtr _hook;
    private DropMarker? _line;
    private DropMarker? _shade;
    private ThumbnailOverlay? _overlay;
    private ButtonGroup? _hovered;
    private ThumbnailDrag? _thumbnail;
    private TaskbarHook? _live; // the DLL in Explorer moving the dragged thumbnail as it goes, or null for the picture
    private volatile bool _liveFailed; // whether the DLL couldn't make one of this drag's moves
    private IntPtr _window;
    private Point _origin;
    private bool _horizontal;
    private bool _dragging;
    private bool _swallowRightUp;
    private IntPtr _middle; // the window whose button the middle button went down on

    /// <param name="layout">The latest taskbar layout; called on the hook's thread, so it must only read a field.</param>
    /// <param name="options">The actions that are on; called on the hook's thread, so it must only read fields.</param>
    /// <param name="pressed">Run on the UI thread when a window's button is pressed, to read the layout afresh.</param>
    /// <param name="dropped">
    /// Run on the UI thread with the windows' new order when a button is dropped somewhere new, and whether the buttons
    /// are being put in it already (a thumbnail's are, when it's let go).
    /// </param>
    /// <param name="ui">The UI thread.</param>
    /// <param name="hook">The DLL in Explorer, when it's there: thumbnails are then moved live, as in 7+.</param>
    public TaskbarDrag(Func<TaskbarLayout> layout, Func<TaskbarMouseOptions> options, Action pressed,
        Action<IReadOnlyList<IntPtr>, bool> dropped, SynchronizationContext ui, Func<TaskbarHook?> hook)
    {
        _layout = layout;
        _options = options;
        _explorer = hook;
        _pressed = pressed;
        _dropped = dropped;
        _ui = ui;
        _thread = new Thread(Run) { IsBackground = true, Name = "Taskbar drag" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// The DLL couldn't make a move of the drag going on: what Explorer shows can't be relied on, so when it's let go,
    /// the buttons are put in the order shown by being taken off and put back, as without the DLL.
    /// </summary>
    public void LiveMoveFailed() => _liveFailed = true;

    /// <summary>
    /// The bounds of the row of thumbnails at the point, or null when there's none there. The preview
    /// (TaskListThumbnailWnd) is as wide as the screen; the thumbnails are in a window it owns that's just their size
    /// (TaskListOverlayWnd), which is the one under the pointer.
    /// </summary>
    internal static Rectangle? ThumbnailsAt(Point point)
    {
        var hwnd = NativeMethods.GetAncestor(
            NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = point.X, Y = point.Y }), NativeMethods.GA_ROOT);
        if (hwnd == IntPtr.Zero)
            return null;

        var className = NativeMethods.ClassNameOf(hwnd);
        if (className == "TaskListThumbnailWnd")
        {
            // The one it owns; or, as Explorer sometimes stops owning it while it's still shown (after a drag), the
            // visible one under the point.
            var preview = hwnd;
            IntPtr owned = IntPtr.Zero, under = IntPtr.Zero;
            foreach (var h in NativeMethods.WindowsOfClass("TaskListOverlayWnd"))
            {
                if (!NativeMethods.IsWindowVisible(h))
                    continue;
                if (NativeMethods.GetWindow(h, NativeMethods.GW_OWNER) == preview)
                {
                    owned = h;
                    break;
                }
                var o = NativeMethods.RectOf(h);
                if (under == IntPtr.Zero && Rectangle.FromLTRB(o.Left, o.Top, o.Right, o.Bottom).Contains(point))
                    under = h;
            }
            hwnd = owned != IntPtr.Zero ? owned : under;
            if (hwnd == IntPtr.Zero)
                return null;
        }
        else if (className != "TaskListOverlayWnd")
            return null;

        var r = NativeMethods.RectOf(hwnd);
        var bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        return bounds.Contains(point) ? bounds : null;
    }

    /// <summary>For tests that drag with made-up input: the app itself never sets it, as its replayed clicks are injected too.</summary>
    internal static bool AcceptInjected { get; set; }

    private void Run()
    {
        _own = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(_own);
        _line = new DropMarker(Accent, 0.95);
        _shade = new DropMarker(Accent, 0.3);
        _overlay = new ThumbnailOverlay();

        _callback = OnMouse;
        _hook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _callback, NativeMethods.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            Log.Error($"Could not watch the mouse, so taskbar buttons can't be dragged, scrolled over or middle-clicked (error {Marshal.GetLastWin32Error()}).");
        else
            Log.Info("Watching the mouse on the taskbar.");
        _ready.Set();

        Application.Run(); // this thread's message loop, which the hook's calls come through
        if (_hook != IntPtr.Zero)
            NativeMethods.UnhookWindowsHookEx(_hook);
        _line.Dispose();
        _shade.Dispose();
        _overlay.Dispose();
    }

    /// <summary>
    /// The preview's thumbnails as Explorer has them, through the DLL: whose they are and in what order. Better than the
    /// layout's guess, which goes by the button the pointer was last over, as last read: two apps with as many windows,
    /// or buttons that moved since, could have it take one app's preview for another's, and drag the wrong windows.
    /// Null without the DLL, or when it can't say in time.
    /// </summary>
    private ThumbnailStrip? ShownStrip(TaskbarLayout layout, Rectangle bounds)
    {
        if (_explorer() is not { } explorer)
            return null;
        var any = _hovered?.Windows.FirstOrDefault() ?? layout.SavedOrder.FirstOrDefault();
        if (any == IntPtr.Zero)
            return null;
        if (explorer.Preview(any, PreviewWait) is not { Windows.Count: >= 2 } preview)
            return null;
        var shown = preview.Windows;

        // The button only names the preview, for the picture of it shown should the DLL fail to move a thumbnail.
        var button = layout.Groups.FirstOrDefault(g => g.Windows.Intersect(shown).Any())?.Button
            ?? _hovered?.Button
            ?? new TaskbarButton(string.Empty, 0, Rectangle.Empty, bounds.Width >= bounds.Height);
        var places = preview.Places?.Select(p => p with { X = p.X + bounds.X, Y = p.Y + bounds.Y }).ToList();
        return new ThumbnailStrip(new ButtonGroup(button, shown), bounds, places);
    }

    private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
            // Injected input, this class's own replayed clicks included, goes straight through.
            if ((info.flags & NativeMethods.LLMHF_INJECTED) == 0 || AcceptInjected)
            {
                bool swallow;
                try
                {
                    var point = new Point(info.pt.X, info.pt.Y);
                    swallow = (int)wParam switch
                    {
                        NativeMethods.WM_MOUSEWHEEL => Scroll(point, (short)(info.mouseData >> 16)),
                        NativeMethods.WM_MBUTTONDOWN or NativeMethods.WM_MBUTTONUP => Middle((int)wParam, point),
                        _ => Handle((int)wParam, point),
                    };
                }
                catch (Exception ex)
                {
                    Log.Error($"Taskbar drag failed: {ex}");
                    Reset();
                    swallow = false;
                }
                if (swallow)
                    return 1;
            }
        }
        return NativeMethods.CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>
    /// Scrolling over a window's button, or a combined one, brings up its app's windows in turn: the next one in taskbar
    /// order scrolling down, the one before scrolling up, starting from the one in front if it's one of them. Returns
    /// whether to hold the scroll back from Windows, which does nothing with it there.
    /// </summary>
    private bool Scroll(Point point, int delta)
    {
        if (!_options().Scroll || _window != IntPtr.Zero || delta == 0)
            return false;
        var layout = _layout();
        var windows = layout.GroupAt(point)?.Windows;
        var over = layout.WindowAt(point);
        if (windows is null && over == IntPtr.Zero)
            return false;

        // Which of the windows are the app's is worked out after the hook has answered: it takes asking Windows.
        var bar = layout.Buttons.Where(b => b.IsWindow).Select(b => b.Window).ToList();
        _own!.Post(_ =>
        {
            var cycle = windows ?? SameApp(over, bar);
            var active = NativeMethods.ForegroundAppWindow();
            var at = cycle.ToList().IndexOf(active);
            var step = delta < 0 ? 1 : -1;
            var next = at < 0
                ? (step > 0 ? cycle[0] : cycle[^1])
                : cycle[(at + step + cycle.Count) % cycle.Count];
            if (NativeMethods.IsWindow(next))
                NativeMethods.SwitchToThisWindow(next, true);
        }, null);
        return true;
    }

    /// <summary>The windows whose buttons are grouped with the window's on the taskbar, in taskbar order, it included.</summary>
    private static List<IntPtr> SameApp(IntPtr window, List<IntPtr> bar)
    {
        var app = GroupOf(window);
        return bar.Where(h => h == window || GroupOf(h) == app).ToList();
    }

    /// <summary>What the taskbar groups the window's button under: the AppUserModelID it set, or else its exe.</summary>
    private static string GroupOf(IntPtr window)
    {
        NativeMethods.GetWindowThreadProcessId(window, out var pid);
        return NativeMethods.AppIdOf(window) ?? NativeMethods.ExePathOf(pid);
    }

    /// <summary>
    /// Middle-clicking a window's own button closes the window, as its Close window does, rather than opening another
    /// of its app. A combined button's middle-click is Windows' own. Returns whether to hold the click back from Windows.
    /// </summary>
    private bool Middle(int message, Point point)
    {
        if (message == NativeMethods.WM_MBUTTONDOWN)
        {
            _middle = IntPtr.Zero;
            if (!_options().MiddleClose || _window != IntPtr.Zero)
                return false;
            var layout = _layout();
            if (layout.GroupAt(point) is not null)
                return false;
            var button = layout.Buttons.FirstOrDefault(b => b.IsWindow && b.Button.Bounds.Contains(point));
            if (button is null)
                return false;
            _middle = button.Window;
            return true;
        }

        if (_middle == IntPtr.Zero)
            return false;
        var window = _middle;
        _middle = IntPtr.Zero;
        var released = _layout().Buttons.FirstOrDefault(b => b.Window == window && b.Button.Bounds.Contains(point));
        if (released is null)
            return true; // let go off the button: nothing, as with a click

        // The layout is read every few seconds: only the window still titled as its button was is closed.
        var name = released.Button.Name;
        _own!.Post(_ =>
        {
            if (NativeMethods.IsWindow(window) && NativeMethods.TitleOf(window) == name)
                NativeMethods.PostMessage(window, NativeMethods.WM_SYSCOMMAND, NativeMethods.SC_CLOSE, IntPtr.Zero);
        }, null);
        return true;
    }

    /// <summary>Follows a press on a window's button. Returns whether to hold the mouse message back from Windows.</summary>
    private const int MaxPressesNoted = 20;
    private const int MaxPreviewNotes = 15;
    private const int PreviewReadEveryMs = 200; // while the pointer is over Windows 11's preview
    private const int PreviewSettleMs = 400; // how long Windows 11's preview gets to fill in before it's first read
    private const long PreviewReadForMs = 30_000; // the longest Windows 11's preview is read for in one go

    private int _pressesNoted;
    private int _previewNotes;
    private string? _lastPreviewNote;
    private IntPtr _overPreview; // Windows 11's preview window the pointer is over, or zero
    private int _previewVisit; // counts the times the pointer went onto Windows 11's preview, so a read from an earlier one is dropped

    private volatile ThumbnailStrip? _preview; // Windows 11's preview's thumbnails, as last read
    private readonly object _noteLock = new();

    /// <summary>
    /// Says in the log that a press on the taskbar wasn't on a button it knows, with the nearest one, so a taskbar read
    /// wrongly, or not at all, shows. Only the first few, and written off the hook's thread so the mouse doesn't wait.
    /// </summary>
    private void NotePress(Point point, TaskbarLayout layout)
    {
        if (_pressesNoted >= MaxPressesNoted || !TaskbarDiagnostics.IsOnTaskbar(point))
            return;
        _pressesNoted++;
        var nearest = layout.Buttons
            .Select(b => b.Button)
            .Where(b => !b.Hidden)
            .MinBy(b => Math.Abs(b.Bounds.Left + b.Bounds.Width / 2 - point.X) + Math.Abs(b.Bounds.Top + b.Bounds.Height / 2 - point.Y));
        var near = nearest is null
            ? ""
            : $"; the nearest, \"{nearest.Name}\", is at {nearest.Bounds.X},{nearest.Bounds.Y} size {nearest.Bounds.Width}x{nearest.Bounds.Height}";
        var problem = layout.Problem is { } p ? $" ({p})" : "";
        var last = _pressesNoted == MaxPressesNoted ? " Further ones aren't logged." : "";
        var message = $"A press on the taskbar at {point.X},{point.Y} isn't on a window's button it knows: " +
                      $"{layout.Buttons.Count} known{problem}{near}.{last}";
        ThreadPool.QueueUserWorkItem(_ => Log.Info(message));
    }

    /// <summary>
    /// On Windows 11, when the pointer goes onto the thumbnail preview over an app's button, reads its thumbnails off
    /// the hook's thread, so a press on one can start dragging it at once. Asking Explorer takes too long to do while
    /// the mouse waits.
    /// </summary>
    private void WatchPreview(Point point)
    {
        if (!TaskbarDiagnostics.IsWindows11 || !_options().Drag)
            return;
        var host = Windows11Taskbar.PreviewHostAt(point);
        if (host == _overPreview)
            return;
        _overPreview = host;
        var visit = Interlocked.Increment(ref _previewVisit);
        _preview = null;
        if (host == IntPtr.Zero)
            return;

        // Read it over and over while the pointer is on it, moving or not: it opens before it has thumbnails, slides
        // up, and changes as the pointer goes from one app's button to another's, all in the same window. The pointer
        // usually stops on a thumbnail before it's filled in, and a press must find it read by then.
        var layout = _layout();
        // Not read at once: the only time its thumbnails were found, it was read once, after a moment. Read before its
        // content is in, it was never found later on, as if UI Automation kept what it first saw; so each time the
        // pointer comes onto it, it's read with a UI Automation of its own.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Thread.Sleep(PreviewSettleMs);
            var automation = UiAutomation.Create();
            try
            {
                var until = Environment.TickCount64 + PreviewReadForMs;
                while (visit == Volatile.Read(ref _previewVisit) && Environment.TickCount64 < until)
                {
                    var strip = ReadPreview(automation, host, Cursor.Position, layout);
                    if (visit == Volatile.Read(ref _previewVisit))
                        _preview = strip;
                    Thread.Sleep(PreviewReadEveryMs);
                }
            }
            finally
            {
                Marshal.FinalReleaseComObject(automation);
            }
        });
    }

    /// <summary>Windows 11's preview's thumbnails, matched to their windows, or null when they can't all be.</summary>
    private ThumbnailStrip? ReadPreview(IUIAutomation automation, IntPtr host, Point pointer, TaskbarLayout layout)
    {
        try
        {
            var thumbnails = Windows11Taskbar.GetPreviewThumbnails(automation, host, pointer, out var found);
            if (thumbnails.Count == 0)
            {
                NotePreview($"The preview shows no thumbnails yet ({found}).");
                return null;
            }
            var windows = layout.Groups
                .SelectMany(g => g.Windows)
                .Distinct()
                .Select(h => (Handle: h, Title: AppWindows.TryDescribe(h)?.Title ?? ""))
                .ToList();
            var strip = Windows11Taskbar.PreviewStrip(thumbnails, windows, layout.Groups);
            var at = thumbnails.Select(t => t.Bounds).Aggregate(Rectangle.Union);
            var where = $"at {at.X},{at.Y} size {at.Width}x{at.Height}";
            where += $", found {found}";
            if (strip is not null)
                NotePreview($"The preview shows {thumbnails.Count} thumbnails {where}, each matched to its window, so they can be dragged.");
            else if (thumbnails.Count == 1)
                NotePreview($"The preview shows 1 thumbnail {where}: nothing to drag.");
            else
                NotePreview($"The preview shows {thumbnails.Count} thumbnails {where}, but they can't be dragged, as not each one's title is exactly one open window's.");
            return strip;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            NotePreview($"The preview's thumbnails couldn't be read: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Says in the log how a drag in Windows 11's preview goes, the first few times, skipping a note just like the last.
    /// Call it off the hook's thread, or it writes from the thread pool.
    /// </summary>
    private void NotePreview(string note)
    {
        lock (_noteLock)
        {
            if (note == _lastPreviewNote || _previewNotes >= MaxPreviewNotes)
                return;
            _lastPreviewNote = note;
            _previewNotes++;
            if (_previewNotes == MaxPreviewNotes)
                note += " Further ones aren't logged.";
        }
        ThreadPool.QueueUserWorkItem(_ => Log.Info(note));
    }

    /// <summary>Starts following a press on a thumbnail: a click, or the start of dragging it.</summary>
    private bool PressThumbnail(ThumbnailStrip strip, IntPtr thumbnail, Point point)
    {
        _thumbnail = new ThumbnailDrag(strip, thumbnail);
        _window = thumbnail;
        _origin = point;
        _dragging = false;
        _ui.Post(_ => _pressed(), null);
        return true;
    }

    private bool Handle(int message, Point point)
    {
        switch (message)
        {
            case NativeMethods.WM_LBUTTONDOWN:
            {
                if (!_options().Drag)
                    return false;

                // Windows 11: only the preview's thumbnails, read as the pointer went onto it. Windows drags the apps'
                // buttons itself.
                if (TaskbarDiagnostics.IsWindows11)
                {
                    if (Windows11Taskbar.PreviewHostAt(point) == IntPtr.Zero)
                        return false;
                    var shown = _preview;
                    if (shown is null || !shown.Bounds.Contains(point))
                    {
                        var known = shown is null ? "none read that can be dragged" : $"as last read, at {shown.Bounds.X},{shown.Bounds.Y} size {shown.Bounds.Width}x{shown.Bounds.Height}";
                        NotePreview($"A press on the preview at {point.X},{point.Y} isn't on a thumbnail it knows (thumbnails: {known}), so it's left to Windows.");
                        return false;
                    }
                    var pressed = shown.WindowAt(point);
                    return pressed != IntPtr.Zero && PressThumbnail(shown, pressed, point);
                }

                var layout = _layout();
                // A thumbnail in the preview of a combined button.
                if (ThumbnailsAt(point) is { } previewBounds)
                {
                    var strip = ShownStrip(layout, previewBounds) ?? layout.Strip(previewBounds, _hovered);
                    var thumbnail = strip?.WindowAt(point) ?? IntPtr.Zero;
                    return thumbnail != IntPtr.Zero && PressThumbnail(strip!, thumbnail, point);
                }

                var window = layout.WindowAt(point);
                if (window == IntPtr.Zero)
                {
                    NotePress(point, layout);
                    return false;
                }
                _thumbnail = null;
                _window = window;
                _origin = point;
                _horizontal = layout.Buttons.First(b => b.Window == window).Button.Horizontal;
                _dragging = false;
                _ui.Post(_ => _pressed(), null);
                return true;
            }

            case NativeMethods.WM_MOUSEMOVE:
                if (_window == IntPtr.Zero)
                {
                    WatchPreview(point);
                    // Which combined button a preview that opens belongs to.
                    var layout = _layout();
                    if (layout.GroupAt(point) is { } group)
                        _hovered = group;
                    else if (layout.Buttons.Any(b => b.Button.Bounds.Contains(point)))
                        _hovered = null;
                    return false;
                }
                if (!_dragging)
                {
                    var along = Math.Abs(_horizontal ? point.X - _origin.X : point.Y - _origin.Y);
                    var across = Math.Abs(_horizontal ? point.Y - _origin.Y : point.X - _origin.X);
                    var slop = SystemInformation.DragSize;
                    if (along < slop.Width && across < slop.Height)
                        return false;
                    if (_thumbnail is null && across > along)
                    {
                        // Windows' own gesture: dragging off the taskbar opens the jump list.
                        _window = IntPtr.Zero;
                        Inject(NativeMethods.MOUSEEVENTF_LEFTDOWN);
                        return false;
                    }
                    _dragging = true;
                    if (_thumbnail is not null)
                    {
                        // With the DLL in Explorer, the real thumbnails make way as it goes; else a picture of them does.
                        _live = _explorer();
                        _liveFailed = false;
                        if (_live is not null)
                            _live.Dragging(true);
                        else
                        {
                            var started = _thumbnail;
                            var grabbed = _origin;
                            _own!.Post(_ =>
                            {
                                if (_thumbnail == started)
                                    _overlay!.Begin(started, grabbed);
                            }, null);
                        }
                    }
                }
                ShowMarkers(point);
                return false; // the pointer itself must keep moving

            case NativeMethods.WM_LBUTTONUP:
            {
                if (_window == IntPtr.Zero)
                    return false;
                var dragged = _window;
                var wasDragging = _dragging;
                var thumbnail = _thumbnail;
                var live = _live;
                var offPreview = thumbnail is not null && thumbnail.Strip.SlotAt(point) is null;
                if (live is not null && offPreview)
                    CancelLive();
                Reset();
                if (!wasDragging)
                {
                    Inject(NativeMethods.MOUSEEVENTF_LEFTDOWN, NativeMethods.MOUSEEVENTF_LEFTUP); // a plain click
                    return true;
                }
                var layout = _layout();
                if (thumbnail is not null && live is not null)
                {
                    // The thumbnails are where they go already; the order is saved. Should a move have failed, every
                    // one of the group's buttons is put back in the order shown.
                    if (!offPreview && thumbnail.Changed)
                    {
                        if (_liveFailed)
                        {
                            var strip = thumbnail.Strip;
                            var length = Math.Max(strip.Bounds.Width, strip.Bounds.Height);
                            _mover.Readd(thumbnail.Live.ToList(),
                                new Preview(strip.Group.Button.Name, strip.Group.Windows.Count, length / (double)strip.Group.Windows.Count));
                        }
                        var order = thumbnail.FullOrder(layout.SavedOrder);
                        _ui.Post(_ => _dropped(order, true), null);
                    }
                    return true;
                }
                if (thumbnail is not null)
                {
                    // Let go on the preview, somewhere new: the buttons are put in the order shown, and the preview,
                    // which closes when they change, is opened again (on Windows 10; Windows 11's opens as the pointer
                    // goes back over the app's button). Off the preview: nothing changes.
                    if (!offPreview && thumbnail.Changed)
                    {
                        var strip = thumbnail.Strip;
                        var length = Math.Max(strip.Bounds.Width, strip.Bounds.Height);
                        var reopen = TaskbarDiagnostics.IsWindows11
                            ? null
                            : new Preview(strip.Group.Button.Name, strip.Group.Windows.Count, length / (double)strip.Group.Windows.Count);
                        _preview = null;
                        if (TaskbarDiagnostics.IsWindows11)
                            NotePreview($"A thumbnail was dragged in the preview: its {strip.Group.Windows.Count} windows are put in the order shown.");
                        _mover.Readd(thumbnail.ToReadd(), reopen);
                        var order = thumbnail.FullOrder(layout.SavedOrder);
                        _ui.Post(_ => _dropped(order, true), null);
                    }
                    return true;
                }
                if (layout.Drop(dragged, point) is { Changes: true } target)
                {
                    var order = target.Order;
                    _ui.Post(_ => _dropped(order, false), null);
                }
                return true;
            }

            case NativeMethods.WM_RBUTTONDOWN:
                if (!_dragging)
                    return false;
                CancelLive();
                Reset();
                _swallowRightUp = true;
                return true;

            case NativeMethods.WM_RBUTTONUP:
                if (!_swallowRightUp)
                    return false;
                _swallowRightUp = false;
                return true;
        }
        return false;
    }

    private void ShowMarkers(Point point)
    {
        var layout = _layout();
        if (_thumbnail is not null && _live is not null)
        {
            // The thumbnails make way: the DLL moves the dragged one in Explorer's lists, to before the one now after it.
            if (_thumbnail.MoveTo(point))
                _live.Move(_thumbnail.Dragged, _thumbnail.LiveNext);
            return;
        }
        if (_thumbnail is not null)
        {
            // The thumbnails make way, in the picture laid over them; the taskbar itself is changed when it's let go.
            _thumbnail.MoveTo(point);
            _overlay!.MoveTo(point);
            return;
        }
        if (layout.Buttons.FirstOrDefault(b => b.Window == _window) is { } source)
            _shade!.ShowAt(source.Button.Bounds);
        if (layout.Drop(_window, point) is { } target)
            _line!.ShowAt(target.Marker);
        else
        {
            _line!.HideNow(); // off the taskbar: letting go cancels
        }
    }

    /// <summary>A live thumbnail drag was cancelled: the dragged one goes back where it was.</summary>
    private void CancelLive()
    {
        if (_live is null || _thumbnail is null)
            return;
        if (_thumbnail.Changed)
            _live.Move(_thumbnail.Dragged, _thumbnail.OriginalNext);
    }

    private void Reset()
    {
        if (_live is not null)
            _live.Dragging(false);
        else if (_thumbnail is not null)
            _own?.Post(_ => _overlay?.End(), null);
        _live = null;
        _thumbnail = null;
        _window = IntPtr.Zero;
        _overPreview = IntPtr.Zero; // Windows 11's preview is read again once the pointer moves, as it may have changed
        _dragging = false;
        _line?.HideNow();
        _shade?.HideNow();
    }

    /// <summary>Sends mouse buttons as if pressed, after the hook has answered, at the pointer's current place.</summary>
    private void Inject(params uint[] buttons) => _own!.Post(_ =>
    {
        var inputs = buttons
            .Select(b => new NativeMethods.INPUT { type = NativeMethods.INPUT_MOUSE, mouse = { flags = b } })
            .ToArray();
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }, null);

    public void Dispose()
    {
        _own?.Post(_ => Application.ExitThread(), null);
        _thread.Join(TimeSpan.FromSeconds(2));
        _ready.Dispose();
        _mover.Dispose();
    }

    /// <summary>A combined button's preview: the button's name, how many thumbnails, and how long each is.</summary>
    private sealed record Preview(string Name, int Count, double Thumbnail);

    /// <summary>
    /// Puts buttons back on the taskbar, in the order asked, on a thread of its own: each takes a call into Explorer,
    /// which the mouse hook mustn't wait for.
    /// </summary>
    private sealed class ButtonMover : IDisposable
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(List<IntPtr>, Preview?)> _work = [];
        private readonly Thread _thread;

        public ButtonMover()
        {
            _thread = new Thread(() =>
            {
                foreach ((var handles, var reopen) in _work.GetConsumingEnumerable())
                {
                    try
                    {
                        Taskbar.ReaddEach(handles);
                        if (reopen is { } preview)
                            Taskbar.ShowAllThumbnails(preview.Name, preview.Count, preview.Thumbnail);
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"Moving taskbar buttons failed: {ex.Message}");
                    }
                }
            }) { IsBackground = true, Name = "Taskbar buttons" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        /// <param name="handles">The windows whose buttons to put back, in order.</param>
        /// <param name="reopen">The combined button whose preview to show again afterwards, with all its thumbnails.</param>
        public void Readd(List<IntPtr> handles, Preview? reopen = null)
        {
            if (handles.Count > 0 && !_work.IsAddingCompleted)
                _work.Add((handles, reopen));
        }

        public void Dispose()
        {
            _work.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(2));
        }
    }

    /// <summary>
    /// A plain coloured rectangle above the taskbar that clicks pass through and that never takes the focus: the
    /// insertion line, and the shade over the button being dragged.
    /// </summary>
    private sealed class DropMarker : Form
    {
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        public DropMarker(Color color, double opacity)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = color;
            Opacity = opacity; // below 1, so Windows Forms makes it a layered window, which is what lets clicks through
            _ = Handle;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        public void ShowAt(Rectangle bounds) =>
            NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, bounds.X, bounds.Y, bounds.Width, bounds.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);

        public void HideNow() => NativeMethods.ShowWindow(Handle, NativeMethods.SW_HIDE);
    }
}
