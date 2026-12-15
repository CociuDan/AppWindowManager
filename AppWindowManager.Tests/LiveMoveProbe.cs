using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Xunit.Abstractions;

namespace AppWindowManager.Tests;

/// <summary>
/// Runs only with AWM_LIVE=1: opens the first combined button's preview, moves its last window first through the DLL
/// in Explorer, takes screenshots, and moves it back.
/// </summary>
public class LiveMoveProbe(ITestOutputHelper output)
{
    // Where the screenshots go: move0.png before, move1.png moved, move2.png moved back.
    static readonly string Dir = Path.Combine(Path.GetTempPath(), "AppWindowManager.LiveMoveProbe") + Path.DirectorySeparatorChar;
    [Fact]
    public void MoveInsideExplorer()
    {
        if (Environment.GetEnvironmentVariable("AWM_LIVE") != "1")
            return;
        Directory.CreateDirectory(Dir);

        IReadOnlyList<AppWindow> windows = AppWindows.Enumerate();
        TaskbarLayout layout = TaskbarLayout.Build(windows, Taskbar.GetButtons(), w => NativeMethods.AppIdOf(w.Handle) ?? w.ExePath);
        using var hook = TaskbarHook.TryStart(out var problem) ?? throw new InvalidOperationException(problem);
        hook.Moved += text => output.WriteLine("moved: " + text.Replace("\n", " | "));

        foreach (ButtonGroup g in layout.Groups)
            output.WriteLine($"order of {g.Button.Name}: " + string.Join(",", hook.Order(g.Windows[0], TimeSpan.FromSeconds(5))?.Select(h => h.ToString("X")) ?? ["none"]));
        List<IntPtr> before = hook.Order(layout.Groups[0].Windows[0], TimeSpan.FromSeconds(5))!.ToList();
        output.WriteLine("before: " + string.Join(",", before.Select(h => h.ToString("X"))));

        ButtonGroup group = layout.Groups[0];
        GetCursorPos(out var old);
        try
        {
            var at = new Point(group.Button.Bounds.Left + group.Button.Bounds.Width / 2, group.Button.Bounds.Top + group.Button.Bounds.Height / 2);
            for (var i = 10; i >= 0; i--)
            {
                MoveTo(at.X - i * 2, at.Y - i);
                Thread.Sleep(20);
            }
            Pump(1500);
            Shot("move0.png");

            // As a drag does: the preview kept from the mouse while the pointer moves over it and the window is moved.
            output.WriteLine("before drag: " + Windows());
            hook.Dragging(true);
            for (var i = 0; i < 10; i++)
            {
                MoveTo(30 + i * 40, 1320);
                Thread.Sleep(20);
            }
            hook.Move(before[0], IntPtr.Zero); // first to last
            Pump(60);
            Shot("move1a.png"); // sliding
            Pump(400);
            Shot("move1.png");
            hook.Dragging(false);
            for (var i = 0; i < 5; i++)
            {
                MoveTo(300 + i * 10, 1330);
                Thread.Sleep(20);
            }
            Pump(1200);
            output.WriteLine("after the drag, the pointer moved on: " + Windows());

            hook.Move(before[0], before[1]); // back to first
            Pump(400);
            Shot("move2.png");
        }
        finally { MoveTo(old.X, old.Y); }
        output.WriteLine("after: " + string.Join(",", hook.Order(before[0], TimeSpan.FromSeconds(5))!.Select(h => h.ToString("X"))));
    }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativeMethods.POINT p);

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);

    static void MoveTo(int x, int y)
    {
        var input = new NativeMethods.INPUT { type = 0, mouse = { flags = 0x8001,
            dx = (int)Math.Round(x * 65535.0 / (GetSystemMetrics(0) - 1)), dy = (int)Math.Round(y * 65535.0 / (GetSystemMetrics(1) - 1)) } };
        NativeMethods.SendInput(1, [input], Marshal.SizeOf<NativeMethods.INPUT>());
    }

    static void Shot(string name)
    {
        var r = new Rectangle(0, 1150, 1400, 290);
        using var bmp = new Bitmap(r.Width, r.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(r.Location, Point.Empty, r.Size);
        }

        bmp.Save(Dir + name, ImageFormat.Png);
    }

    static void Pump(int milliseconds)
    {
        DateTime until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    static string Windows()
    {
        var parts = new List<string>();
        foreach (var cls in new[] { "TaskListThumbnailWnd", "TaskListOverlayWnd" })
        {
            var h = IntPtr.Zero;
            while ((h = FindWindowEx(IntPtr.Zero, h, cls, null)) != IntPtr.Zero)
            {
                NativeMethods.RECT r = NativeMethods.RectOf(h);
                parts.Add($"{cls} {h:X} visible={NativeMethods.IsWindowVisible(h)} {r.Left},{r.Top}-{r.Right},{r.Bottom}");
            }
        }
        var p = new NativeMethods.POINT { X = 300, Y = 1330 };
        var at = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(p), NativeMethods.GA_ROOT);
        parts.Add($"at 300,1330: {NativeMethods.ClassNameOf(at)}");
        return string.Join(" | ", parts);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
}
