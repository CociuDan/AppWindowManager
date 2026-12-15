using System.Drawing;
using System.Runtime.InteropServices;
using Xunit.Abstractions;

namespace AppWindowManager.Tests;

/// <summary>
/// Runs only with AWM_LIVE=1: loads AppWindowManager.Taskbar.dll into Explorer and asks it to describe the lists each
/// combined button's windows are in, changing nothing; for the first, with its preview open (the mouse is moved over
/// its button). The DLL must be next to the test assembly.
/// </summary>
public class LiveProbe(ITestOutputHelper output)
{
    [Fact]
    public void DescribeTaskbarLists()
    {
        if (Environment.GetEnvironmentVariable("AWM_LIVE") != "1")
            return;

        IReadOnlyList<AppWindow> windows = AppWindows.Enumerate();
        TaskbarLayout layout = TaskbarLayout.Build(windows, Taskbar.GetButtons(), w => NativeMethods.AppIdOf(w.Handle) ?? w.ExePath);
        using var hook = TaskbarHook.TryStart(out var problem) ?? throw new InvalidOperationException(problem);

        foreach (ButtonGroup group in layout.Groups)
        {
            output.WriteLine($"=== {group.Button.Name}: {string.Join(",", group.Windows.Select(h => h.ToString("X")))}");
            output.WriteLine(hook.Describe(group.Windows[0], TimeSpan.FromSeconds(10)) ?? "(no answer)");
        }

        ButtonGroup first = layout.Groups[0];
        GetCursorPos(out var old);
        try
        {
            var at = new Point(first.Button.Bounds.Left + first.Button.Bounds.Width / 2, first.Button.Bounds.Top + first.Button.Bounds.Height / 2);
            for (var i = 10; i >= 0; i--)
            {
                MoveTo(at.X - i * 2, at.Y - i);
                Thread.Sleep(20);
            }
            Thread.Sleep(1500);
            output.WriteLine($"=== {first.Button.Name}, preview open: {Taskbar.OpenPreview()}");
            output.WriteLine(hook.Describe(first.Windows[0], TimeSpan.FromSeconds(10)) ?? "(no answer)");
        }
        finally { MoveTo(old.X, old.Y); }
    }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativeMethods.POINT p);

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);

    static void MoveTo(int x, int y)
    {
        var input = new NativeMethods.INPUT { type = 0, mouse = { flags = 0x8001,
            dx = (int)Math.Round(x * 65535.0 / (GetSystemMetrics(0) - 1)), dy = (int)Math.Round(y * 65535.0 / (GetSystemMetrics(1) - 1)) } };
        NativeMethods.SendInput(1, [input], Marshal.SizeOf<NativeMethods.INPUT>());
    }
}
