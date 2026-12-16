namespace AppWindowManager;

/// <summary>A keyboard shortcut: the modifier keys (<c>NativeMethods.MOD_*</c>), the key, and how it's written.</summary>
internal sealed record HotKey(uint Modifiers, Keys Key, string Text, bool Repeats = false);

/// <summary>
/// Keyboard shortcuts for the whole desktop, through Windows' RegisterHotKey, which tells this app when one is pressed
/// whatever has the focus, and lets it bring a window of its own to the front then. Runs on the UI thread.
/// </summary>
internal sealed class HotKeys : NativeWindow, IDisposable
{
    private readonly Dictionary<int, Action> _actions = [];
    private int _nextId = 1;

    public HotKeys() => CreateHandle(new CreateParams());

    /// <summary>
    /// Takes the shortcut, to run the action when it's pressed. Returns false when another app has it already, which
    /// is logged.
    /// </summary>
    public bool Add(HotKey hotKey, Action action)
    {
        var id = _nextId++;
        var modifiers = hotKey.Modifiers | (hotKey.Repeats ? 0 : NativeMethods.MOD_NOREPEAT);
        if (!NativeMethods.RegisterHotKey(Handle, id, modifiers, (uint)hotKey.Key))
        {
            Log.Error($"The shortcut {hotKey.Text} is taken by another app, so it does nothing here.");
            return false;
        }
        _actions[id] = action;
        return true;
    }

    /// <summary>Gives every shortcut back.</summary>
    public void Clear()
    {
        foreach (var id in _actions.Keys)
            NativeMethods.UnregisterHotKey(Handle, id);
        _actions.Clear();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_HOTKEY && _actions.TryGetValue((int)m.WParam, out var action))
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error($"A keyboard shortcut failed: {ex}");
            }
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        Clear();
        DestroyHandle();
    }
}
