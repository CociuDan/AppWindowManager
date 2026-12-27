using System.Runtime.InteropServices;

namespace AppWindowManager;

/// <summary>
/// The open thumbnail preview, as Explorer has it: its windows in order, and each one's thumbnail's place, measured from
/// the preview's corner, or null when that couldn't be read.
/// </summary>
internal sealed record ShownPreview(IReadOnlyList<IntPtr> Windows, IReadOnlyList<Rectangle>? Places);

/// <summary>
/// AppWindowManager.Taskbar.dll, the C++ part that runs inside Explorer: it's loaded there by hooking the taskbar's
/// thread (WH_GETMESSAGE), and asked things by posting messages to the task list window, which it answers with
/// WM_COPYDATA to this class's own window. Keep in step with Protocol.h.
/// <para>Only when the hook is set is the DLL in Explorer; disposing of this takes it out.</para>
/// </summary>
internal sealed class TaskbarHook : IDisposable
{
    public const string DllName = "AppWindowManager.Taskbar.dll";

    private const int WH_GETMESSAGE = 3;
    private const int WM_COPYDATA = 0x004A;
    private const nuint ReplyDescribe = 0x41574D01;
    private const nuint ReplyMove = 0x41574D02;
    private const nuint ReplyOrder = 0x41574D03;
    private const nuint ReplyPreview = 0x41574D04;

    private static readonly uint DescribeMessage = RegisterWindowMessage("AppWindowManager.Taskbar.Describe");
    private static readonly uint ConnectMessage = RegisterWindowMessage("AppWindowManager.Taskbar.Connect");
    private static readonly uint MoveMessage = RegisterWindowMessage("AppWindowManager.Taskbar.Move");
    private static readonly uint DragMessage = RegisterWindowMessage("AppWindowManager.Taskbar.Drag");
    private static readonly uint OrderMessage = RegisterWindowMessage("AppWindowManager.Taskbar.Order");
    private static readonly uint PreviewMessage = RegisterWindowMessage("AppWindowManager.Taskbar.Preview");
    private readonly object _asking = new(); // one question at a time, as answers aren't told apart but by kind

    private readonly IntPtr _module;
    private readonly IntPtr _hook;
    private readonly IntPtr _taskList;
    private readonly ReplyWindow _replies = new();

    private TaskbarHook(IntPtr module, IntPtr hook, IntPtr taskList)
    {
        _module = module;
        _hook = hook;
        _taskList = taskList;
    }

    /// <summary>Loads the DLL into Explorer, or returns null with the reason in <paramref name="problem"/>.</summary>
    public static TaskbarHook? TryStart(out string? problem)
    {
        problem = null;
        // It finds Windows 10's taskbar objects in Explorer's memory. Windows 11's taskbar has none of them, so it stays
        // out of Explorer there rather than risk the taskbar.
        if (TaskbarDiagnostics.IsWindows11)
        {
            problem = "Windows 11's taskbar is built differently, so the DLL stays out of Explorer";
            return null;
        }
        var path = Path.Combine(AppContext.BaseDirectory, DllName);
        if (!File.Exists(path))
        {
            problem = $"{DllName} isn't next to the app";
            return null;
        }

        var taskList = FindTaskList();
        var thread = taskList == IntPtr.Zero ? 0 : GetWindowThreadProcessId(taskList, out _);
        if (thread == 0)
        {
            problem = "the taskbar wasn't found";
            return null;
        }

        var module = LoadLibrary(path);
        if (module == IntPtr.Zero)
        {
            problem = $"{DllName} didn't load (error {Marshal.GetLastWin32Error()})";
            return null;
        }
        var proc = GetProcAddress(module, "GetMsgProc");
        var hook = proc == IntPtr.Zero ? IntPtr.Zero : SetWindowsHookEx(WH_GETMESSAGE, proc, module, thread);
        if (hook == IntPtr.Zero)
        {
            problem = $"the taskbar couldn't be hooked (error {Marshal.GetLastWin32Error()})";
            FreeLibrary(module);
            return null;
        }
        var started = new TaskbarHook(module, hook, taskList);
        PostMessage(taskList, ConnectMessage, started._replies.Handle, IntPtr.Zero);
        return started;
    }

    /// <summary>Raised on this class's thread with the DLL's answer to each <see cref="Move"/>.</summary>
    public event Action<string>? Moved
    {
        add => _replies.Moved += value;
        remove => _replies.Moved -= value;
    }

    /// <summary>
    /// Asks the DLL to move the window within its group, before <paramref name="before"/> (another of the group's
    /// windows) or last when that's zero: in Explorer's own lists, so no button leaves the taskbar and an open
    /// preview stays open. Answered through <see cref="Moved"/>.
    /// </summary>
    public bool Move(IntPtr window, IntPtr before) => PostMessage(_taskList, MoveMessage, window, before);

    /// <summary>
    /// A thumbnail is being dragged, or no longer is: meanwhile the preview gets no mouse messages, so it stays open
    /// and doesn't start Peek on the thumbnail under the pointer. Safe to call from any thread.
    /// </summary>
    public void Dragging(bool dragging) => PostMessage(_taskList, DragMessage, dragging ? 1 : 0, IntPtr.Zero);

    /// <summary>Whether the taskbar this was set up for is still there (Explorer restarts make a new one).</summary>
    public bool IsAlive => IsWindow(_taskList);

    /// <summary>
    /// Asks the DLL to find Explorer's lists the window is in and describe them, without changing anything. Waits on
    /// this thread's messages for the answer, which comes as a message to this class's window. Null when none came.
    /// </summary>
    public string? Describe(IntPtr window, TimeSpan timeout) => Ask(DescribeMessage, ReplyDescribe, window, timeout);

    /// <summary>
    /// The windows of the window's group, in the order Explorer shows their thumbnails, or null when the DLL couldn't
    /// say. From any thread but this class's, which then has to be free to take the answer; or from that one.
    /// </summary>
    public IReadOnlyList<IntPtr>? Order(IntPtr window, TimeSpan timeout)
    {
        var text = Ask(OrderMessage, ReplyOrder, window, timeout);
        return text is not null && text.StartsWith("order=", StringComparison.Ordinal) ? ParseOrder(text) : null;
    }

    /// <summary>
    /// The windows the open thumbnail preview shows, in its order, whichever button it's of; null when none is open or
    /// the DLL couldn't say in time. <paramref name="anyWindow"/> is any window with a taskbar button. Gives up at once
    /// when another question is waiting for its answer, as it's asked from the mouse hook, which mustn't keep the mouse
    /// waiting.
    /// </summary>
    public ShownPreview? Preview(IntPtr anyWindow, TimeSpan timeout)
    {
        var text = Ask(PreviewMessage, ReplyPreview, anyWindow, timeout, wait: false);
        return text is not null && ParseOrder(text, "preview=") is { } windows ? new ShownPreview(windows, ParsePlaces(text, windows.Count)) : null;
    }

    /// <summary>
    /// The rectangles in an answer's "places=" line, or null when there's none, or not <paramref name="count"/> of them.
    /// </summary>
    public static IReadOnlyList<Rectangle>? ParsePlaces(string text, int count)
    {
        const string key = "places=";
        if (text.Split('\n').FirstOrDefault(l => l.StartsWith(key, StringComparison.Ordinal)) is not { } line)
            return null;
        var places = new List<Rectangle>();
        foreach (var place in line[key.Length..].Split(';'))
        {
            var edges = place.Split(',').Select(e => int.TryParse(e, out var edge) ? edge : -1).ToList();
            if (edges.Count != 4 || edges.Contains(-1))
                return null;
            places.Add(Rectangle.FromLTRB(edges[0], edges[1], edges[2], edges[3]));
        }
        return places.Count == count ? places : null;
    }

    /// <summary>The order in a "key=value" answer's "order=" line, or null when there's none.</summary>
    public static IReadOnlyList<IntPtr>? ParseOrder(string text) => ParseOrder(text, "order=");

    // The windows in the answer's line starting with the key, or null when there's none or it isn't a list of windows.
    private static IReadOnlyList<IntPtr>? ParseOrder(string text, string key)
    {
        var line = text.Split('\n').FirstOrDefault(l => l.StartsWith(key, StringComparison.Ordinal));
        if (line is null || line.Length == key.Length)
            return null;
        var order = new List<IntPtr>();
        foreach (var hex in line[key.Length..].Split(','))
        {
            if (!long.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var handle))
                return null;
            order.Add(new IntPtr(handle));
        }
        return order;
    }

    /// <param name="wait">Whether to wait for a question being asked from another thread to be answered first.</param>
    private string? Ask(uint message, nuint reply, IntPtr window, TimeSpan timeout, bool wait = true)
    {
        var own = _replies.IsOwnThread;
        if (!wait && !Monitor.TryEnter(_asking))
            return null;
        if (wait)
            Monitor.Enter(_asking);
        try
        {
            _replies.Take(reply);
            if (!PostMessage(_taskList, message, _replies.Handle, window))
                return null;
            var until = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < until)
            {
                if (own)
                    Application.DoEvents();
                if (_replies.Take(reply) is { } text)
                    return text;
                Thread.Sleep(own ? 10 : 2);
            }
            return null;
        }
        finally
        {
            Monitor.Exit(_asking);
        }
    }

    private static IntPtr FindTaskList()
    {
        var tray = NativeMethods.FindWindow("Shell_TrayWnd", null);
        var found = IntPtr.Zero;
        if (tray == IntPtr.Zero)
            return found;
        NativeMethods.EnumChildWindows(tray, (h, _) =>
        {
            if (NativeMethods.ClassNameOf(h) != "MSTaskListWClass")
                return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    /// <summary>A message-only window the DLL sends its answers to.</summary>
    private sealed class ReplyWindow : NativeWindow, IDisposable
    {
        private static readonly IntPtr HWND_MESSAGE = new(-3);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<nuint, string> _received = [];
        private readonly int _thread = Environment.CurrentManagedThreadId;

        public event Action<string>? Moved;

        public ReplyWindow() => CreateHandle(new CreateParams { Parent = HWND_MESSAGE });

        public bool IsOwnThread => Environment.CurrentManagedThreadId == _thread;

        public string? Take(nuint kind) => _received.TryRemove(kind, out var text) ? text : null;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_COPYDATA)
            {
                var data = Marshal.PtrToStructure<COPYDATASTRUCT>(m.LParam);
                if (data.lpData != IntPtr.Zero && data.cbData >= 2)
                {
                    var text = Marshal.PtrToStringUni(data.lpData, (int)(data.cbData / 2) - 1);
                    if (data.dwData == ReplyMove)
                        Moved?.Invoke(text);
                    else
                        _received[data.dwData] = text;
                }
                m.Result = 1;
                return;
            }
            base.WndProc(ref m);
        }

        public void Dispose() => DestroyHandle();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public nuint dwData;
        public uint cbData;
        public IntPtr lpData;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int hook, IntPtr proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(IntPtr module);

    public void Dispose()
    {
        UnhookWindowsHookEx(_hook);
        // Explorer lets go of the DLL as its taskbar thread next takes a message.
        PostMessage(_taskList, 0, IntPtr.Zero, IntPtr.Zero);
        FreeLibrary(_module);
        _replies.Dispose();
    }
}
