using System.Runtime.InteropServices;

namespace AppWindowManager;

/// <summary>Windows' icons, as their taskbar buttons show them.</summary>
internal static class WindowIcons
{
    private const uint AskTimeoutMs = 50;

    /// <summary>
    /// The window's own small icon, or its class's, or else its exe's; null when there's none. A window that doesn't
    /// answer in time is skipped rather than waited for.
    /// </summary>
    public static Bitmap? Of(IntPtr hwnd, string exePath)
    {
        var handle = Ask(hwnd, NativeMethods.ICON_SMALL2);
        if (handle == IntPtr.Zero)
            handle = Ask(hwnd, NativeMethods.ICON_SMALL);
        if (handle == IntPtr.Zero)
            handle = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICONSM);
        if (handle == IntPtr.Zero)
            handle = Ask(hwnd, NativeMethods.ICON_BIG);
        if (handle == IntPtr.Zero)
            handle = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICON);
        try
        {
            if (handle != IntPtr.Zero)
            {
                // The window keeps its icon: this only borrows it.
                using var borrowed = Icon.FromHandle(handle);
                return borrowed.ToBitmap();
            }
            using var own = Icon.ExtractAssociatedIcon(exePath);
            return own?.ToBitmap();
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IntPtr Ask(IntPtr hwnd, int which) =>
        NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_GETICON, which, IntPtr.Zero,
            NativeMethods.SMTO_ABORTIFHUNG, AskTimeoutMs, out var icon) == IntPtr.Zero
            ? IntPtr.Zero
            : icon;
}
