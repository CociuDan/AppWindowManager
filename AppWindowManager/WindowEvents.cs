namespace AppWindowManager;

/// <summary>
/// Reports windows being shown, hidden, cloaked, uncloaked, renamed or destroyed anywhere on the desktop. The callbacks come on
/// the thread that created this, which must run a message loop (the UI thread).
/// </summary>
internal sealed class WindowEvents : IDisposable
{
    private const uint EVENT_OBJECT_NAMECHANGE = 0x800C;

    private readonly NativeMethods.WinEventProc _callback; // kept referenced, or the GC would free it under Windows
    private readonly List<IntPtr> _hooks = [];
    private readonly Action<IntPtr, uint> _handler;

    public WindowEvents(Action<IntPtr, uint> handler)
    {
        _handler = handler;
        _callback = OnEvent;
        const uint flags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;
        Hook(NativeMethods.EVENT_OBJECT_DESTROY, NativeMethods.EVENT_OBJECT_HIDE, flags); // destroy, show, hide
        Hook(NativeMethods.EVENT_OBJECT_CLOAKED, NativeMethods.EVENT_OBJECT_UNCLOAKED, flags); // cloaked, uncloaked
        Hook(EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE, flags);
    }

    public static bool IsNameChange(uint eventType) => eventType == EVENT_OBJECT_NAMECHANGE;

    /// <summary>Whether the window was cloaked or uncloaked, as when it leaves or joins the virtual desktop shown.</summary>
    public static bool IsCloakChange(uint eventType) =>
        eventType is NativeMethods.EVENT_OBJECT_CLOAKED or NativeMethods.EVENT_OBJECT_UNCLOAKED;

    private void Hook(uint min, uint max, uint flags)
    {
        var hook = NativeMethods.SetWinEventHook(min, max, IntPtr.Zero, _callback, 0, 0, flags);
        if (hook == IntPtr.Zero)
            Log.Error($"Could not watch window events 0x{min:X}-0x{max:X}.");
        else
            _hooks.Add(hook);
    }

    private void OnEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // Only whole windows, not the objects inside them (carets, list items...).
        if (hwnd == IntPtr.Zero || idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF)
            return;
        try
        {
            _handler(hwnd, eventType);
        }
        catch (Exception ex)
        {
            Log.Error($"Handling window event 0x{eventType:X} failed: {ex}");
        }
    }

    public void Dispose()
    {
        foreach (var hook in _hooks)
            NativeMethods.UnhookWinEvent(hook);
        _hooks.Clear();
    }
}
