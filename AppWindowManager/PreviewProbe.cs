using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace AppWindowManager;

/// <summary>
/// For a while after the app starts on Windows 11, reads the preview over an app's taskbar button in every way UI
/// Automation allows whenever the pointer is on it, and writes what each way finds to preview-probe.log, next to the
/// app's log. It's there to find out why the preview's thumbnails can't be read. Each read runs on a thread of its
/// own, so the app never waits for one.
/// </summary>
internal sealed partial class PreviewProbe : IDisposable
{
    private const string HostClass = "XamlExplorerHostIslandWindow";
    private const string ThumbnailClass = "NamedContainerAutomationPeer";
    private const string TaskbarButtonClass = "Taskbar.TaskListButtonAutomationPeer";

    private const int ProcessIdProperty = 30002;
    private const int NativeWindowProperty = 30020;
    private const int OffscreenProperty = 30022;
    private const int FrameworkProperty = 30024;

    private const int EveryMs = 250;
    private const int ReadTimeoutMs = 8_000;
    private const int MaxElements = 400;
    private const int MaxDepth = 12;
    private const int MaxTreesOnEntry = 5; // the first visits whose whole tree is written
    private const int MaxTreesFound = 3; // the first times thumbnails are found, with the whole tree
    private const long MaxBytes = 3_000_000;
    private const int MaxExtrasVisits = 4; // the first visits whose Explorer windows are all read, and searched for
    private const int ListenFromVisit = 3; // from this visit on, UI Automation event listeners are registered
    private const int ToolTipOpenedEvent = 20000;
    private const int WindowOpenedEvent = 20016;

    private static readonly TimeSpan RunFor = TimeSpan.FromMinutes(30);

    private readonly Func<string> _state;
    private readonly CancellationTokenSource _stop = new();
    private long _written;
    private IUIAutomation? _listening; // holds the event listeners, once registered
    private int _events; // how many UI Automation events the listeners heard

    /// <param name="state">What the app's mouse options are now, written with each read.</param>
    public PreviewProbe(Func<string> state)
    {
        _state = state;
        var thread = new Thread(Run) { IsBackground = true, Name = "Preview probe" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    /// <summary>Where it writes: preview-probe.log, next to app.log. Started afresh each time the app starts.</summary>
    public static string FilePath { get; } = Path.Combine(AppPaths.DataFolder, "preview-probe.log");

    private void Run()
    {
        try
        {
            File.WriteAllText(FilePath, "");
            Log.Info($"The preview probe watches the pointer for {RunFor.TotalMinutes:0} minutes and writes to {FilePath}.");
            Write(Header());
            try
            {
                Watch();
            }
            finally
            {
                _listening?.RemoveAllEventHandlers();
            }
            Write($"{DateTime.Now:HH:mm:ss.fff} Stopped.");
        }
        catch (Exception ex)
        {
            Log.Error($"The preview probe stopped: {ex}");
        }
    }

    private void Watch()
    {
        var started = Stopwatch.StartNew();
        var lastOver = IntPtr.Zero;
        var enteredAt = 0L;
        var visits = 0;
        var treesFound = 0;
        var treeThisVisit = false;
        var extrasThisVisit = false;
        var lastKey = "";
        var repeats = 0;

        while (!_stop.IsCancellationRequested && started.Elapsed < RunFor && _written < MaxBytes)
        {
            var now = started.ElapsedMilliseconds;
            var point = Cursor.Position;
            var root = NativeMethods.GetAncestor(
                NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = point.X, Y = point.Y }), NativeMethods.GA_ROOT);
            var onPreview = NativeMethods.ClassNameOf(root) == HostClass;

            if (root != lastOver)
            {
                if (repeats > 0)
                    Write($"  … the same {repeats} more times");
                repeats = 0;
                lastKey = "";
                lastOver = root;
                if (onPreview)
                {
                    visits++;
                    enteredAt = now;
                    treeThisVisit = false;
                    extrasThisVisit = false;
                    if (visits == ListenFromVisit)
                        Listen(root);
                    Write($"{Environment.NewLine}{DateTime.Now:HH:mm:ss.fff} Visit {visits}: the pointer at {point.X},{point.Y} " +
                          $"went onto the preview, {DescribeWindow(root)}; {_state()}.{Environment.NewLine}" +
                          $"The preview's windows:{Environment.NewLine}{WindowTree(root)}");
                }
            }

            if (onPreview)
            {
                var (text, found) = Sample(root, point);
                var key = $"{_state()}|{_listening is null}|{TimingPattern().Replace(text, "")}";
                if (key == lastKey)
                {
                    repeats++;
                }
                else
                {
                    if (repeats > 0)
                        Write($"  … the same {repeats} more times");
                    repeats = 0;
                    lastKey = key;
                    Write($"{DateTime.Now:HH:mm:ss.fff} {now - enteredAt} ms on the preview, pointer at {point.X},{point.Y}; " +
                          $"{_state()}; {Listening()}; thumbnails found: {(found ? "yes" : "no")}{Environment.NewLine}{text}");
                }

                if (!extrasThisVisit && visits <= MaxExtrasVisits)
                {
                    extrasThisVisit = true;
                    Write(ExplorerXamlWindows(root));
                    NativeMethods.GetWindowThreadProcessId(root, out var explorer);
                    var search = RunOn(ApartmentState.MTA, false, a => SearchExplorer(a, explorer));
                    Write($"  {"Search from the desktop's root",-40}{search.Text}");
                }

                var treeOnEntry = !treeThisVisit && visits <= MaxTreesOnEntry;
                var treeFound = found && treesFound < MaxTreesFound;
                if (treeOnEntry || treeFound)
                {
                    treeThisVisit = true;
                    if (treeFound)
                        treesFound++;
                    var tree = RunOn(ApartmentState.MTA, false, automation => WalkFrom(automation, root, true, true));
                    Write($"  The whole tree{(treeFound ? ", with thumbnails found" : "")}: {tree.Text}");
                }
            }

            _stop.Token.WaitHandle.WaitOne(EveryMs);
        }
        if (repeats > 0)
            Write($"  … the same {repeats} more times");
    }

    private string Header()
    {
        var tray = NativeMethods.FindWindow("Shell_TrayWnd", null);
        NativeMethods.GetWindowThreadProcessId(tray, out var explorer);
        var taskbar = RunOn(ApartmentState.MTA, false, automation => Count(automation, tray, TaskbarButtonClass));
        return $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} App Window Manager {Application.ProductVersion} on Windows " +
               $"{Environment.OSVersion.Version}{Environment.NewLine}" +
               $"This app: pid {Environment.ProcessId}, {TokenInfo((uint)Environment.ProcessId)}{Environment.NewLine}" +
               $"Explorer: pid {explorer}, {TokenInfo(explorer)}{Environment.NewLine}" +
               $"Now: {_state()}{Environment.NewLine}" +
               $"The taskbar's buttons, read the same way, to compare: {taskbar.Text}{Environment.NewLine}" +
               $"Preview windows:{Environment.NewLine}{WindowsOfClass(HostClass)}{Environment.NewLine}" +
               "Each read: how it was made, then what it found and how long it took. Reads that find the same as the " +
               "last one are counted, not written again.";
    }

    /// <summary>
    /// Registers UI Automation event listeners, as tools like Narrator and Inspect do: XAML may only build the
    /// elements it shows to UI Automation once a client is listening.
    /// </summary>
    private void Listen(IntPtr host)
    {
        try
        {
            var automation = UiAutomation.Create();
            var listener = new Listener(() => Interlocked.Increment(ref _events));
            automation.AddFocusChangedEventHandler(null, listener);
            automation.AddStructureChangedEventHandler(automation.ElementFromHandle(host), UiAutomation.ScopeSubtree, null, listener);
            automation.AddAutomationEventHandler(WindowOpenedEvent, automation.GetRootElement(), UiAutomation.ScopeSubtree, null, listener);
            automation.AddAutomationEventHandler(ToolTipOpenedEvent, automation.GetRootElement(), UiAutomation.ScopeSubtree, null, listener);
            _listening = automation;
            Write($"{DateTime.Now:HH:mm:ss.fff} From now on, UI Automation event listeners are registered: focus changes, " +
                  "changes under the preview's window, and windows and tooltips opening anywhere.");
        }
        catch (Exception ex)
        {
            Write($"{DateTime.Now:HH:mm:ss.fff} The UI Automation event listeners couldn't be registered: {ex.GetType().Name}: {ex.Message.Trim()}");
        }
    }

    private string Listening() =>
        _listening is null ? "no event listeners" : $"event listeners on, {Volatile.Read(ref _events)} events heard";

    /// <summary>Each of Explorer's windows that hosts XAML content, read: the thumbnails may be in another one.</summary>
    private static string ExplorerXamlWindows(IntPtr preview)
    {
        NativeMethods.GetWindowThreadProcessId(preview, out var explorer);
        var windows = new List<IntPtr>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == explorer && (NativeMethods.ClassNameOf(hwnd).Contains("Xaml", StringComparison.OrdinalIgnoreCase)
                || ChildWindows(hwnd).Any(c => NativeMethods.ClassNameOf(c) == "Windows.UI.Composition.DesktopWindowContentBridge")))
                windows.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        if (!windows.Contains(preview))
            windows.Add(preview);

        var lines = new List<string> { $"  Explorer's windows with XAML content ({windows.Count}):" };
        foreach (var hwnd in windows)
        {
            var read = RunOn(ApartmentState.MTA, false, a => WalkFrom(a, hwnd, true, false));
            lines.Add($"    {DescribeWindow(hwnd)}: {read.Text}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// The thumbnails in Explorer's windows, found by going from the desktop's root, the way Inspect does, rather than
    /// from a window. Only Explorer's XAML windows, such as the preview's: a search of every app's window, or of some
    /// of Explorer's own, can hang for minutes.
    /// </summary>
    private static Result SearchExplorer(IUIAutomation automation, uint explorer)
    {
        var condition = automation.CreatePropertyCondition(UiAutomation.ClassNameProperty, ThumbnailClass);
        var walker = automation.GetRawViewWalker();
        var windows = 0;
        var lines = new List<string>();
        for (var top = walker.GetFirstChildElement(automation.GetRootElement()); top is not null; top = walker.GetNextSiblingElement(top))
        {
            if (top.GetCurrentPropertyValue(ProcessIdProperty) is not int pid || pid != explorer)
                continue;
            if (!UiAutomation.Text(top.GetCurrentPropertyValue(UiAutomation.ClassNameProperty)).Contains("Xaml", StringComparison.OrdinalIgnoreCase))
                continue;
            windows++;
            var found = top.FindAll(UiAutomation.ScopeDescendants, condition);
            for (var i = 0; i < found.GetLength(); i++)
                lines.Add($"    {Describe(found.GetElement(i), 0)}");
        }
        var text = $"{windows} of Explorer's XAML windows searched, thumbnails: {lines.Count}";
        if (lines.Count > 0)
            text += Environment.NewLine + string.Join(Environment.NewLine, lines);
        return new Result(text, lines.Count);
    }

    /// <summary>Every way of reading the preview, once each.</summary>
    private static (string Text, bool Found) Sample(IntPtr host, Point point)
    {
        var lines = new List<string>();
        var found = false;

        Add("COM raw walk from window, MTA", RunOn(ApartmentState.MTA, false, a => WalkFrom(a, host, true, false)));
        Add("COM raw walk from window, STA", RunOn(ApartmentState.STA, false, a => WalkFrom(a, host, true, false)));
        Add("COM8 raw walk from window, MTA", RunOn(ApartmentState.MTA, true, a => WalkFrom(a, host, true, false)));
        Add("App's own UI Automation, raw walk", Timed(() => WalkFrom(UiAutomation.Automation, host, true, false)));
        Add("COM control walk from window, MTA", RunOn(ApartmentState.MTA, false, a => WalkFrom(a, host, false, false)));
        Add("COM FindAll from window, MTA", RunOn(ApartmentState.MTA, false, a => FindAll(a, host)));
        Add("COM from pointer, MTA", RunOn(ApartmentState.MTA, false, a => FromPoint(a, point)));
        Add("COM from pointer, STA", RunOn(ApartmentState.STA, false, a => FromPoint(a, point)));
        Add("COM8 from pointer, MTA", RunOn(ApartmentState.MTA, true, a => FromPoint(a, point)));
        foreach (var child in ChildWindows(host))
            Add($"COM raw walk from {ShortClass(child)}", RunOn(ApartmentState.MTA, false, a => WalkFrom(a, child, true, false)));
        return (string.Join(Environment.NewLine, lines), found);

        void Add(string what, Result result)
        {
            found |= result.Thumbnails > 0;
            lines.Add($"  {what,-40}{result.Text}");
        }
    }

    /// <summary>
    /// Reads on a new thread of the apartment with a new UI Automation, so no read reuses what an earlier one learned.
    /// </summary>
    private static Result RunOn(ApartmentState apartment, bool windows8, Func<IUIAutomation, Result> read)
    {
        Result? result = null;
        var watch = Stopwatch.StartNew();
        var thread = new Thread(() =>
        {
            IUIAutomation? automation = null;
            try
            {
                automation = windows8 ? UiAutomation.CreateWindows8() : UiAutomation.Create();
                result = read(automation);
            }
            catch (Exception ex)
            {
                result = new Result($"failed: {ex.GetType().Name}: {ex.Message.Trim()}", 0);
            }
            finally
            {
                if (automation is not null)
                    Marshal.FinalReleaseComObject(automation);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(apartment);
        thread.Start();
        if (!thread.Join(ReadTimeoutMs))
            return new Result($"timed out after {ReadTimeoutMs / 1000} s", 0);
        return result! with { Text = $"{result!.Text} ({watch.ElapsedMilliseconds} ms)" };
    }

    private static Result Timed(Func<Result> read)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var result = read();
            return result with { Text = $"{result.Text} ({watch.ElapsedMilliseconds} ms)" };
        }
        catch (Exception ex)
        {
            return new Result($"failed: {ex.GetType().Name}: {ex.Message.Trim()}", 0);
        }
    }

    private static Result WalkFrom(IUIAutomation automation, IntPtr hwnd, bool raw, bool tree)
    {
        var walker = raw ? automation.GetRawViewWalker() : automation.GetControlViewWalker();
        var root = automation.ElementFromHandle(hwnd);
        var walk = new Walk(ThumbnailClass, tree ? [$"    {Describe(root, 0)}"] : null);
        WalkTree(walker, root, 0, walk);
        var text = $"{walk.Count} elements, thumbnails: {walk.Matches}, deepest level {walk.Depth} ({walk.Deepest})";
        if (walk.Lines is not null)
            text += Environment.NewLine + string.Join(Environment.NewLine, walk.Lines);
        return new Result(text, walk.Matches);
    }

    private static Result Count(IUIAutomation automation, IntPtr hwnd, string className)
    {
        var walk = new Walk(className, null);
        WalkTree(automation.GetRawViewWalker(), automation.ElementFromHandle(hwnd), 0, walk);
        return new Result($"{walk.Count} elements, {walk.Matches} of class {className}", 0);
    }

    private static void WalkTree(IUIAutomationTreeWalker walker, IUIAutomationElement element, int depth, Walk walk)
    {
        for (var child = walker.GetFirstChildElement(element); child is not null && walk.Count < MaxElements; child = walker.GetNextSiblingElement(child))
        {
            walk.Count++;
            var className = UiAutomation.Text(child.GetCurrentPropertyValue(UiAutomation.ClassNameProperty));
            if (className == walk.Match)
                walk.Matches++;
            if (depth + 1 > walk.Depth)
            {
                walk.Depth = depth + 1;
                walk.Deepest = className.Length == 0 ? TypeOf(child) : className;
            }
            walk.Lines?.Add($"    {Describe(child, depth + 1)}");
            if (depth < MaxDepth)
                WalkTree(walker, child, depth + 1, walk);
        }
    }

    private static Result FindAll(IUIAutomation automation, IntPtr hwnd)
    {
        var all = automation.ElementFromHandle(hwnd).FindAll(UiAutomation.ScopeDescendants, automation.CreateTrueCondition());
        var thumbnails = 0;
        for (var i = 0; i < all.GetLength(); i++)
        {
            if (UiAutomation.Text(all.GetElement(i).GetCurrentPropertyValue(UiAutomation.ClassNameProperty)) == ThumbnailClass)
                thumbnails++;
        }
        return new Result($"{all.GetLength()} elements, thumbnails: {thumbnails}", thumbnails);
    }

    /// <summary>The element under the pointer and those it's in, up to the desktop, and the thumbnails beside it.</summary>
    private static Result FromPoint(IUIAutomation automation, Point point)
    {
        var walker = automation.GetRawViewWalker();
        var chain = new List<string>();
        IUIAutomationElement? thumbnail = null;
        var element = automation.ElementFromPoint(new NativeMethods.POINT { X = point.X, Y = point.Y });
        for (var level = 0; element is not null && level < MaxDepth; level++)
        {
            var className = UiAutomation.Text(element.GetCurrentPropertyValue(UiAutomation.ClassNameProperty));
            if (className == ThumbnailClass)
                thumbnail ??= element;
            chain.Add($"{(className.Length == 0 ? TypeOf(element) : className)} [pid {element.GetCurrentPropertyValue(ProcessIdProperty)}]");
            element = walker.GetParentElement(element);
        }
        if (thumbnail is null || walker.GetParentElement(thumbnail) is not { } strip)
            return new Result(string.Join(" < ", chain), 0);

        var walk = new Walk(ThumbnailClass, null);
        WalkTree(walker, strip, MaxDepth, walk);
        return new Result($"{string.Join(" < ", chain)}; thumbnails beside it: {walk.Matches}", walk.Matches);
    }

    private static string Describe(IUIAutomationElement element, int depth)
    {
        var bounds = UiAutomation.Bounds(element.GetCurrentPropertyValue(UiAutomation.BoundingRectangleProperty));
        var where = bounds.IsEmpty ? "no bounds" : $"at {bounds.X},{bounds.Y} size {bounds.Width}x{bounds.Height}";
        var id = UiAutomation.Text(element.GetCurrentPropertyValue(UiAutomation.AutomationIdProperty));
        var name = UiAutomation.Text(element.GetCurrentPropertyValue(UiAutomation.NameProperty)).ReplaceLineEndings(" ");
        var className = UiAutomation.Text(element.GetCurrentPropertyValue(UiAutomation.ClassNameProperty));
        var framework = UiAutomation.Text(element.GetCurrentPropertyValue(FrameworkProperty));
        var hwnd = element.GetCurrentPropertyValue(NativeWindowProperty) is int handle && handle != 0 ? $" hwnd 0x{handle:X}" : "";
        var offscreen = element.GetCurrentPropertyValue(OffscreenProperty) is true ? " offscreen" : "";
        return $"{new string(' ', depth * 2)}{TypeOf(element)} \"{name}\" class \"{className}\"" +
               $"{(id.Length == 0 ? "" : $" id \"{id}\"")} framework \"{framework}\" " +
               $"pid {element.GetCurrentPropertyValue(ProcessIdProperty)}{hwnd}{offscreen} {where}";
    }

    private static string TypeOf(IUIAutomationElement element) =>
        UiAutomation.ControlTypeName(element.GetCurrentPropertyValue(UiAutomation.ControlTypeProperty));

    private static List<IntPtr> ChildWindows(IntPtr hwnd)
    {
        var children = new List<IntPtr>();
        NativeMethods.EnumChildWindows(hwnd, (child, _) =>
        {
            children.Add(child);
            return true;
        }, IntPtr.Zero);
        return children;
    }

    private static string WindowTree(IntPtr hwnd)
    {
        var lines = new List<string>();
        Add(hwnd, 0);
        return string.Join(Environment.NewLine, lines);

        void Add(IntPtr window, int depth)
        {
            lines.Add($"  {new string(' ', depth * 2)}{DescribeWindow(window)}");
            foreach (var child in ChildWindows(window).Where(c => NativeMethods.GetAncestor(c, NativeMethods.GA_PARENT) == window))
                Add(child, depth + 1);
        }
    }

    private static string WindowsOfClass(string className)
    {
        var lines = new List<string>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (NativeMethods.ClassNameOf(hwnd) == className)
                lines.Add($"  {DescribeWindow(hwnd)}");
            return true;
        }, IntPtr.Zero);
        return lines.Count == 0 ? "  none" : string.Join(Environment.NewLine, lines);
    }

    private static string DescribeWindow(IntPtr hwnd)
    {
        var rect = NativeMethods.RectOf(hwnd);
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        var shown = NativeMethods.IsWindowVisible(hwnd) ? "shown" : "hidden";
        return $"{NativeMethods.ClassNameOf(hwnd)} 0x{hwnd:X} pid {pid} {shown} at {rect.Left},{rect.Top} " +
               $"size {rect.Right - rect.Left}x{rect.Bottom - rect.Top} dpi {NativeMethods.GetDpiForWindow(hwnd)}";
    }

    private static string ShortClass(IntPtr hwnd)
    {
        var name = NativeMethods.ClassNameOf(hwnd);
        return name[(name.LastIndexOf('.') + 1)..];
    }

    /// <summary>A process's token: its integrity level, whether elevated, UIAccess and session.</summary>
    private static string TokenInfo(uint pid)
    {
        var process = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero)
            return $"can't be opened (error {Marshal.GetLastWin32Error()})";
        try
        {
            if (!NativeMethods.OpenProcessToken(process, NativeMethods.TOKEN_QUERY, out var token))
                return $"token can't be read (error {Marshal.GetLastWin32Error()}): it most likely runs elevated";
            try
            {
                return $"integrity {Integrity(token)}, elevated {Dword(token, NativeMethods.TokenElevation)}, " +
                       $"UIAccess {Dword(token, NativeMethods.TokenUIAccess)}, session {Dword(token, NativeMethods.TokenSessionId)}";
            }
            finally
            {
                NativeMethods.CloseHandle(token);
            }
        }
        finally
        {
            NativeMethods.CloseHandle(process);
        }
    }

    private static string Dword(IntPtr token, int infoClass)
    {
        var buffer = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            return NativeMethods.GetTokenInformation(token, infoClass, buffer, sizeof(int), out _)
                ? Marshal.ReadInt32(buffer).ToString()
                : "?";
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string Integrity(IntPtr token)
    {
        NativeMethods.GetTokenInformation(token, NativeMethods.TokenIntegrityLevel, IntPtr.Zero, 0, out var length);
        if (length <= 0)
            return "?";
        var buffer = Marshal.AllocHGlobal(length);
        try
        {
            if (!NativeMethods.GetTokenInformation(token, NativeMethods.TokenIntegrityLevel, buffer, length, out _))
                return "?";
            var sid = Marshal.ReadIntPtr(buffer);
            var count = Marshal.ReadByte(NativeMethods.GetSidSubAuthorityCount(sid));
            var level = Marshal.ReadInt32(NativeMethods.GetSidSubAuthority(sid, (uint)(count - 1)));
            return level switch
            {
                0x1000 => "low",
                0x2000 => "medium",
                0x2100 => "medium plus",
                0x3000 => "high",
                0x4000 => "system",
                _ => $"0x{level:X}",
            };
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private void Write(string text)
    {
        try
        {
            var line = text + Environment.NewLine;
            File.AppendAllText(FilePath, line);
            _written += line.Length;
            if (_written >= MaxBytes)
                File.AppendAllText(FilePath, $"Stopped: the file is full.{Environment.NewLine}");
        }
        catch (IOException)
        {
            // The probe must never stop the app.
        }
    }

    [GeneratedRegex(@" \(\d+ ms\)")]
    private static partial Regex TimingPattern();

    public void Dispose() => _stop.Cancel();

    private sealed record Result(string Text, int Thumbnails);

    /// <summary>Hears UI Automation events and only counts them: what matters is that a client is listening.</summary>
    private sealed class Listener(Action heard)
        : IUIAutomationEventHandler, IUIAutomationStructureChangedEventHandler, IUIAutomationFocusChangedEventHandler
    {
        public void HandleAutomationEvent(IUIAutomationElement sender, int eventId) => heard();

        public void HandleStructureChangedEvent(IUIAutomationElement sender, int changeType, int[]? runtimeId) => heard();

        public void HandleFocusChangedEvent(IUIAutomationElement sender) => heard();
    }

    private sealed class Walk(string match, List<string>? lines)
    {
        public string Match { get; } = match;
        public List<string>? Lines { get; } = lines;
        public int Count { get; set; }
        public int Matches { get; set; }
        public int Depth { get; set; }
        public string Deepest { get; set; } = "";
    }
}
