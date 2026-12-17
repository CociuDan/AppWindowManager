using System.Runtime.InteropServices;

using Microsoft.Win32;

namespace AppWindowManager;

/// <summary>
/// What the log says about Windows and its taskbars, to tell why the taskbar can't be read or a press on it isn't taken,
/// as on a Windows whose taskbar is built differently.
/// </summary>
internal static class TaskbarDiagnostics
{
    private const int MaxDepth = 6;
    private const int MaxLines = 80;
    private const int MaxAutomationDepth = 10;
    private const int MaxAutomationLines = 200;

    /// <summary>Whether this is Windows 11 (build 22000 or later), whose taskbar is built differently from Windows 10's.</summary>
    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>Windows' name, version and build, such as "Windows 11 24H2 (build 26100.2605)".</summary>
    public static string WindowsVersion()
    {
        var version = Environment.OSVersion.Version;
        var name = version.Build >= 22000 ? "Windows 11" : "Windows 10";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var display = key?.GetValue("DisplayVersion") as string;
            var revision = key?.GetValue("UBR") is int ubr ? $".{ubr}" : "";
            return $"{name} {display} (build {version.Build}{revision})".Replace("  ", " ");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return $"{name} (build {version.Build})";
        }
    }

    /// <summary>The taskbars' windows, each with its class, whether it's shown, and where, indented by depth.</summary>
    public static string DescribeTaskbars()
    {
        var lines = new List<string>();
        foreach (var tray in Trays())
            Describe(tray, 0, lines);
        if (lines.Count == 0)
            return "  no taskbar window (Shell_TrayWnd) found";
        if (lines.Count > MaxLines)
            lines = [.. lines.Take(MaxLines), $"  … and {lines.Count - MaxLines} more"];
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// The taskbars' elements as UI Automation, the accessibility interface, shows them: each one's type, name, class,
    /// ID and where it is, indented by depth. Windows 11 lists its taskbar's buttons there. Takes a moment: call it off
    /// the UI thread.
    /// </summary>
    public static string DescribeTaskbarAutomation()
    {
        var lines = new List<string>();
        foreach (var tray in Trays())
        {
            try
            {
                var automation = UiAutomation.Automation;
                // The raw view: every element, as the control view leaves some of the taskbar's out.
                DescribeAutomation(automation.ElementFromHandle(tray), automation.GetRawViewWalker(), 0, lines);
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                lines.Add($"  {NativeMethods.ClassNameOf(tray)} 0x{tray:X}: couldn't be read ({ex.GetType().Name}: {ex.Message})");
            }
        }
        if (lines.Count == 0)
            return "  no taskbar window (Shell_TrayWnd) found";
        if (lines.Count > MaxAutomationLines)
            lines = [.. lines.Take(MaxAutomationLines), $"  … and more"];
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Whether the point is on a taskbar, by the taskbars' bounds.</summary>
    public static bool IsOnTaskbar(Point point) =>
        Trays().Any(tray => ToRectangle(NativeMethods.RectOf(tray)).Contains(point));

    /// <summary>The main taskbar, then the other screens' ones.</summary>
    public static List<IntPtr> Trays()
    {
        var trays = new List<IntPtr>();
        var primary = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero)
            trays.Add(primary);
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (NativeMethods.ClassNameOf(hwnd) == "Shell_SecondaryTrayWnd")
                trays.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return trays;
    }

    /// <summary>
    /// The window of Explorer's at the point that isn't a taskbar, the desktop or a folder's window, such as the
    /// thumbnail preview over an app's button; or zero when there's none there.
    /// </summary>
    public static IntPtr ExplorerPopupAt(Point point)
    {
        var root = NativeMethods.GetAncestor(
            NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = point.X, Y = point.Y }), NativeMethods.GA_ROOT);
        var tray = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (root == IntPtr.Zero || tray == IntPtr.Zero)
            return IntPtr.Zero;
        NativeMethods.GetWindowThreadProcessId(tray, out var explorer);
        NativeMethods.GetWindowThreadProcessId(root, out var owner);
        var className = NativeMethods.ClassNameOf(root);
        var isPopup = owner == explorer
            && className is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "CabinetWClass");
        return isPopup ? root : IntPtr.Zero;
    }

    /// <summary>
    /// A window of Explorer's, such as the thumbnail preview, as its windows and as UI Automation show it, for the log.
    /// Takes a moment: call it off the UI thread and the mouse hook's.
    /// </summary>
    public static string DescribeExplorerWindow(IntPtr hwnd)
    {
        var lines = new List<string>();
        Describe(hwnd, 0, lines);
        lines.Add("  As UI Automation shows it:");
        try
        {
            var automation = UiAutomation.Automation;
            DescribeAutomation(automation.ElementFromHandle(hwnd), automation.GetRawViewWalker(), 0, lines);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            lines.Add($"  couldn't be read ({ex.GetType().Name}: {ex.Message})");
        }
        if (lines.Count > MaxAutomationLines)
            lines = [.. lines.Take(MaxAutomationLines), "  … and more"];
        return string.Join(Environment.NewLine, lines);
    }

    private static void Describe(IntPtr hwnd, int depth, List<string> lines)
    {
        if (lines.Count > MaxLines)
            return;
        var rect = ToRectangle(NativeMethods.RectOf(hwnd));
        var shown = NativeMethods.IsWindowVisible(hwnd) ? "shown" : "hidden";
        lines.Add($"  {new string(' ', depth * 2)}{NativeMethods.ClassNameOf(hwnd)} 0x{hwnd:X} {shown} " +
                  $"at {rect.X},{rect.Y} size {rect.Width}x{rect.Height}");
        if (depth >= MaxDepth)
            return;

        // EnumChildWindows goes through all descendants: only the direct children are described here.
        var children = new List<IntPtr>();
        NativeMethods.EnumChildWindows(hwnd, (child, _) =>
        {
            if (NativeMethods.GetAncestor(child, NativeMethods.GA_PARENT) == hwnd)
                children.Add(child);
            return true;
        }, IntPtr.Zero);
        foreach (var child in children)
            Describe(child, depth + 1, lines);
    }

    private static void DescribeAutomation(
        IUIAutomationElement element, IUIAutomationTreeWalker walker, int depth, List<string> lines)
    {
        if (lines.Count > MaxAutomationLines)
            return;
        var bounds = UiAutomation.Bounds(element.GetCurrentPropertyValue(UiAutomation.BoundingRectangleProperty));
        var where = bounds.IsEmpty ? "no bounds" : $"at {bounds.X},{bounds.Y} size {bounds.Width}x{bounds.Height}";
        var automationId = UiAutomation.Text(element.GetCurrentPropertyValue(UiAutomation.AutomationIdProperty));
        var id = automationId.Length == 0 ? "" : $" id \"{automationId}\"";
        var type = UiAutomation.ControlTypeName(element.GetCurrentPropertyValue(UiAutomation.ControlTypeProperty));
        var name = UiAutomation.Text(element.GetCurrentPropertyValue(UiAutomation.NameProperty));
        var className = UiAutomation.Text(element.GetCurrentPropertyValue(UiAutomation.ClassNameProperty));
        lines.Add($"  {new string(' ', depth * 2)}{type} \"{name}\" class \"{className}\"{id} {where}");
        if (depth >= MaxAutomationDepth)
            return;

        for (var child = walker.GetFirstChildElement(element); child is not null && lines.Count <= MaxAutomationLines; child = walker.GetNextSiblingElement(child))
            DescribeAutomation(child, walker, depth + 1, lines);
    }

    private static Rectangle ToRectangle(NativeMethods.RECT rect) =>
        Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
}
