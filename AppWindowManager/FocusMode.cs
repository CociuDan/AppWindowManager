namespace AppWindowManager;

/// <summary>
/// Focus on the app in front: its windows stay, and every other app's open window on this virtual desktop is
/// minimised. Asked again, the ones still minimised come back, in their order front to back, and the window that was
/// in front is in front again. Runs on the UI thread.
/// </summary>
internal sealed class FocusMode
{
    private List<IntPtr>? _minimized; // front to back; null when not focusing
    private IntPtr _front;

    /// <summary>Focuses on the app in front, or, when focusing already, brings the other apps' windows back.</summary>
    public void Toggle()
    {
        if (_minimized is not null)
        {
            Restore();
            return;
        }

        var front = NativeMethods.ForegroundAppWindow();
        if (AppWindows.TryDescribe(front) is not { } app)
            return; // the desktop, the taskbar or a window without a button: no app to focus on
        _minimized = AppWindows.Enumerate()
            .Where(w => !w.Minimized && !string.Equals(w.ExePath, app.ExePath, StringComparison.OrdinalIgnoreCase))
            .Select(w => w.Handle)
            .ToList();
        _front = front;
        foreach (var window in _minimized)
            NativeMethods.ShowWindowAsync(window, NativeMethods.SW_SHOWMINNOACTIVE);
        Log.Info($"Focusing on {Path.GetFileName(app.ExePath)}: minimised {_minimized.Count} other windows.");
    }

    private void Restore()
    {
        var windows = _minimized!;
        _minimized = null;
        // Back to front, as each one restored goes on top.
        var restored = 0;
        foreach (var window in Enumerable.Reverse(windows))
        {
            if (!NativeMethods.IsWindow(window) || !NativeMethods.IsIconic(window))
                continue;
            NativeMethods.ShowWindowAsync(window, NativeMethods.SW_SHOWNOACTIVATE);
            restored++;
        }
        if (NativeMethods.IsWindow(_front))
            NativeMethods.SetForegroundWindow(_front);
        Log.Info($"Stopped focusing: brought back {restored} windows.");
    }
}
