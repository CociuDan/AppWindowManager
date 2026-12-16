using System.Runtime.InteropServices;

namespace AppWindowManager;

/// <summary>
/// Which virtual desktop windows are on, through Windows' documented IVirtualDesktopManager. A window on another
/// desktop is cloaked, as a suspended Store app is; this tells the two apart.
/// </summary>
internal static class VirtualDesktops
{
    private static readonly Lazy<IVirtualDesktopManager?> Manager = new(Create);

    /// <summary>Whether the window is on a virtual desktop other than the one shown.</summary>
    public static bool IsOnOtherDesktop(IntPtr hwnd)
    {
        if (Manager.Value is not { } manager)
            return false;
        try
        {
            return manager.IsWindowOnCurrentVirtualDesktop(hwnd, out var onCurrent) == 0 && !onCurrent
                && manager.GetWindowDesktopId(hwnd, out var desktop) == 0 && desktop != Guid.Empty;
        }
        catch (COMException)
        {
            return false;
        }
    }

    private static IVirtualDesktopManager? Create()
    {
        try
        {
            return (IVirtualDesktopManager?)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a"))!);
        }
        catch (COMException ex)
        {
            Log.Error($"Virtual desktops can't be told apart: {ex.Message}");
            return null;
        }
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b")]
    private interface IVirtualDesktopManager
    {
        [PreserveSig]
        int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);

        [PreserveSig]
        int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);

        [PreserveSig]
        int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }
}
