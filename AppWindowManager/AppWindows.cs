using System.Runtime.InteropServices;

namespace AppWindowManager;

/// <summary>An open window that has a taskbar button.</summary>
internal sealed record AppWindow(
    IntPtr Handle, string ExePath, string ClassName, string Title, int Left, int Top, int Width, int Height, bool Minimized);

internal static class AppWindows
{
    private const string StoreAppFrameClass = "ApplicationFrameWindow";
    private const string StoreAppCoreClass = "Windows.UI.Core.CoreWindow";

    /// <summary>The windows that get a taskbar button, in z-order, leaving out this app's own.</summary>
    public static IReadOnlyList<AppWindow> Enumerate()
    {
        var result = new List<AppWindow>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (TryDescribe(hwnd) is { } window)
                result.Add(window);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>The window, if it gets a taskbar button; otherwise null.</summary>
    public static AppWindow? TryDescribe(IntPtr hwnd)
    {
        if (!HasTaskbarButton(hwnd))
            return null;

        var title = NativeMethods.TitleOf(hwnd);
        if (title.Length == 0)
        {
            return null; // buttons are matched to windows by title
        }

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
            rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, minimized);
    }

    /// <summary>
    /// The taskbar's own rule: a visible top-level window gets a button if it asks for one (WS_EX_APPWINDOW), or if it
    /// has no owner and isn't a tool window. Cloaked windows (suspended Store apps, other virtual desktops) are left out.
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

        return !NativeMethods.IsCloaked(hwnd);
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
