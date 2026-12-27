using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Xunit.Abstractions;

namespace AppWindowManager.Tests;

/// <summary>
/// Runs only with AWM_LIVE=1: drags the first combined button's thumbnails through the app's own drag code, with
/// made-up mouse input, twice in a row without the preview closing, saving screenshots, then puts the order back.
/// </summary>
public class LiveDragProbe(ITestOutputHelper output)
{
    static readonly string Dir = Path.Combine(Path.GetTempPath(), "AppWindowManager.LiveDragProbe") + Path.DirectorySeparatorChar;
    [Fact]
    public void TwoDragsInARow()
    {
        if (Environment.GetEnvironmentVariable("AWM_LIVE") != "1")
            return;
        Directory.CreateDirectory(Dir);

        using var hook = TaskbarHook.TryStart(out var problem) ?? throw new InvalidOperationException(problem);
        hook.Moved += text => output.WriteLine("  moved: " + text.Replace("\n", " | "));

        TaskbarLayout Read()
        {
            var windows = AppWindows.Enumerate();
            return TaskbarLayout.Build(windows, Taskbar.GetButtons(), w => NativeMethods.AppIdOf(w.Handle) ?? w.ExePath,
                group => hook.Order(group[0], TimeSpan.FromSeconds(1)));
        }

        var layout = Read();
        string Show(IReadOnlyList<IntPtr> order) => string.Join(",", order.Select(h => h.ToString("X")));
        var group = layout.Groups[0];
        output.WriteLine($"{group.Button.Name}: {Show(group.Windows)}");

        var ui = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(ui);
        TaskbarDrag.AcceptInjected = true;
        using var drag = new TaskbarDrag(() => layout, () => new TaskbarMouseOptions(true, false, false),
            () => output.WriteLine("  pressed"),
            (order, applied) =>
            {
                output.WriteLine($"  dropped, applied={applied}: {Show(order)}");
                layout = layout.WithOrder(order);
                output.WriteLine($"  layout now: {Show(layout.Groups[0].Windows)}");
            }, ui, () => hook);

        GetCursorPos(out var old);
        try
        {
            var button = new Point(group.Button.Bounds.Left + group.Button.Bounds.Width / 2, group.Button.Bounds.Top + group.Button.Bounds.Height / 2);
            for (var i = 10; i >= 0; i--)
            {
                Send(0, button.X - i * 2, button.Y - i);
                Pump(20);
            }
            Pump(1500);
            var strip = Taskbar.OpenPreview() ?? throw new InvalidOperationException("no preview");
            output.WriteLine("preview: " + strip);
            // Asked with another app's window, as the DLL must find the preview's windows whichever button it's of.
            var other = layout.SavedOrder.First(w => !group.Windows.Contains(w));
            output.WriteLine("explorer's preview: " + Show(hook.Preview(other, TimeSpan.FromSeconds(1))?.Windows ?? []));
            var slot = strip.Width / group.Windows.Count;
            var y = strip.Top + strip.Height / 2;
            Point Slot(int i) => new(strip.Left + slot * i + slot / 2, y);
            Shot("drag0.png");

            output.WriteLine("drag 1: first to last");
            Drag(Slot(0), Slot(group.Windows.Count - 1));
            Shot("drag1.png");
            output.WriteLine("explorer: " + Show(hook.Order(group.Windows[0], TimeSpan.FromSeconds(2))!));

            output.WriteLine("drag 2: the same one, last back to first");
            Drag(Slot(group.Windows.Count - 1), Slot(0));
            Shot("drag2.png");
            output.WriteLine("explorer: " + Show(hook.Order(group.Windows[0], TimeSpan.FromSeconds(2))!));
            output.WriteLine("preview still open: " + Taskbar.OpenPreview());
        }
        finally
        {
            TaskbarDrag.AcceptInjected = false;
            Send(0, old.X, old.Y);
        }
    }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativeMethods.POINT p);

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);

    static void Send(uint flags, int x, int y)
    {
        var input = new NativeMethods.INPUT { type = 0, mouse = { flags = flags | 0x8001,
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
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
    }

    // Presses at `from`, moves to `to` in steps, lets go.
    static void Drag(Point from, Point to)
    {
        Send(0, from.X, from.Y);
        Pump(100);
        Send(0x0002, from.X, from.Y);
        Pump(100);
        for (var i = 1; i <= 20; i++)
        {
            Send(0, from.X + (to.X - from.X) * i / 20, from.Y + (to.Y - from.Y) * i / 20);
            Pump(25);
        }
        Pump(200);
        Send(0x0004, to.X, to.Y);
        Pump(500);
    }
}
