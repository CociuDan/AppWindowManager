using System.Runtime.InteropServices;

namespace AppWindowManager;

/// <summary>
/// An open window that has a taskbar button, or would have on the virtual desktop it's on (<paramref name="Elsewhere"/>).
/// </summary>
internal sealed record AppWindow(
    IntPtr Handle, string ExePath, string ClassName, string Title, int Left, int Top, int Width, int Height, bool Minimized,
    bool Elsewhere = false);

internal static class AppWindows
{
    private const string StoreAppFrameClass = "ApplicationFrameWindow";
    private const string StoreAppCoreClass = "Windows.UI.Core.CoreWindow";

    /// <summary>
    /// The windows that get a taskbar button, in z-order, leaving out this app's own; with
    /// <paramref name="otherDesktops"/>, those on other virtual desktops too.
    /// </summary>
    public static IReadOnlyList<AppWindow> Enumerate(bool otherDesktops = false)
    {
        var result = new List<AppWindow>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (TryDescribe(hwnd, otherDesktops) is { } window)
                result.Add(window);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>
    /// The window, if it gets a taskbar button, or with <paramref name="otherDesktops"/>, would on its own virtual
    /// desktop; otherwise null.
    /// </summary>
    public static AppWindow? TryDescribe(IntPtr hwnd, bool otherDesktops = false)
    {
        if (!HasTaskbarButton(hwnd))
            return null;

        // Cloaked: a suspended Store app, which has no button, or a window on another virtual desktop.
        var elsewhere = false;
        if (NativeMethods.IsCloaked(hwnd))
        {
            if (!otherDesktops || !VirtualDesktops.IsOnOtherDesktop(hwnd))
                return null;
            elsewhere = true;
        }

        var title = NativeMethods.TitleOf(hwnd);
        if (title.Length == 0)
            return null; // buttons are matched to windows by title

        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Environment.ProcessId)
            return null;

        var className = NativeMethods.ClassNameOf(hwnd);
        var exePath = className == StoreAppFrameClass ? StoreAppExe(hwnd) ?? NativeMethods.ExePathOf(pid)
                                                         : NativeMethods.ExePathOf(pid);
        if (exePath.Length == 0)
            return null;

        var minimized = NativeMethods.IsIconic(hwnd);
        NativeMethods.RECT rect;
        if (minimized)
        {
            var placement = new NativeMethods.WINDOWPLACEMENT { length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>() };
            NativeMethods.GetWindowPlacement(hwnd, ref placement);
            rect = placement.rcNormalPosition;
        }
        else
            rect = NativeMethods.RectOf(hwnd);

        return new AppWindow(hwnd, exePath, className, title,
            rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, minimized, elsewhere);
    }

    /// <summary>Whether the window's app started at most that long ago; false when Windows won't say.</summary>
    public static bool StartedWithin(IntPtr hwnd, TimeSpan time)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return DateTime.Now - process.StartTime <= time;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false; // it's gone, or runs as administrator
        }
    }

    /// <summary>
    /// The taskbar's own rule: a visible top-level window gets a button if it asks for one (WS_EX_APPWINDOW), or if it
    /// has no owner and isn't a tool window. Whether it's cloaked is up to the caller.
    /// </summary>
    private static bool HasTaskbarButton(IntPtr hwnd)
    {
        if (!NativeMethods.IsWindowVisible(hwnd))
            return false;
        if ((NativeMethods.StyleOf(hwnd) & NativeMethods.WS_CHILD) != 0)
            return false;

        var exStyle = NativeMethods.ExStyleOf(hwnd);
        var appWindow = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;
        if (!appWindow)
        {
            if ((exStyle & (NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)) != 0)
                return false;
            if (NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER) != IntPtr.Zero)
                return false;
        }

        return true;
    }

    /// <summary>
    /// A Store app's window belongs to ApplicationFrameHost.exe; the app itself owns the CoreWindow inside it. Null when
    /// that child isn't there (it can be detached while the app is minimized).
    /// </summary>
    private static string? StoreAppExe(IntPtr frame)
    {
        NativeMethods.GetWindowThreadProcessId(frame, out var framePid);
        string? found = null;
        NativeMethods.EnumChildWindows(frame, (child, _) =>
        {
            if (NativeMethods.ClassNameOf(child) != StoreAppCoreClass)
                return true;
            NativeMethods.GetWindowThreadProcessId(child, out var pid);
            if (pid == framePid)
                return true;
            var path = NativeMethods.ExePathOf(pid);
            if (path.Length == 0)
                return true;
            found = path;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
