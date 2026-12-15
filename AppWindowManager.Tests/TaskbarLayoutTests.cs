using System.Drawing;
using static AppWindowManager.Tests.TestWindows;

namespace AppWindowManager.Tests;

public class TaskbarLayoutTests
{
    [Fact]
    public void PairsButtonsWithWindowsAndKnowsTheOrder()
    {
        TaskbarLayout layout = Layout();

        Assert.Equal([0, 1, 2, 3], Handles(layout.Buttons.Select(b => b.Window)));
        Assert.Equal([1, 2, 3], Handles(layout.WindowOrder!));
    }

    private static readonly AppWindow A = Window(1, Notepad, "a - Notepad");
    private static readonly AppWindow B = Window(2, Code, "b - Code");
    private static readonly AppWindow C = Window(3, Explorer, "c");

    [Fact]
    public void OnlyWindowsButtonsCanBePickedUp()
    {
        TaskbarLayout layout = Layout();

        Assert.Equal(new IntPtr(2), layout.WindowAt(new Point(150, 1020)));
        Assert.Equal(IntPtr.Zero, layout.WindowAt(new Point(30, 1020))); // the pinned app's
        Assert.Equal(IntPtr.Zero, layout.WindowAt(new Point(150, 500))); // not the taskbar
    }

    [Fact]
    public void DroppingBeforeAButtonsMiddlePutsItThere()
    {
        // C dragged to just left of B's middle (150).
        DropTarget target = Layout().Drop(new IntPtr(3), new Point(140, 1020))!;

        Assert.True(target.Changes);
        Assert.Equal([1, 3, 2], Handles(target.Order));
        Assert.Equal(119, target.Marker.Left); // on B's leading edge
        Assert.Equal(new Size(3, 40), target.Marker.Size);
    }

    [Fact]
    public void DroppingPastTheLastPutsItLast()
    {
        DropTarget target = Layout().Drop(new IntPtr(1), new Point(500, 1020))!;

        Assert.Equal([2, 3, 1], Handles(target.Order));
        Assert.Equal(239, target.Marker.Left); // on C's trailing edge
    }

    [Fact]
    public void DroppingOnThePinnedAppPutsItFirstAmongTheWindows()
    {
        Assert.Equal([3, 1, 2], Handles(Layout().Drop(new IntPtr(3), new Point(10, 1020))!.Order));
    }

    [Fact]
    public void DroppingWhereItWasChangesNothing()
    {
        DropTarget target = Layout().Drop(new IntPtr(2), new Point(155, 1020))!;

        Assert.False(target.Changes);
        Assert.Equal([1, 2, 3], Handles(target.Order));
    }

    [Fact]
    public void DroppingOffTheTaskbarCancels()
    {
        Assert.Null(Layout().Drop(new IntPtr(1), new Point(150, 700)));
    }

    [Fact]
    public void AButtonOnlyMovesAlongItsOwnTaskbar()
    {
        TaskbarLayout layout = TaskbarLayout.Build([A, B, C],
            [Button("a - Notepad", 0), Button("b - Code", 60), Button("c", 3000, bar: 1)]);

        // Dropped right of everything on the main taskbar: after B, not after C on the other one.
        Assert.Equal([2, 1, 3], Handles(layout.Drop(new IntPtr(1), new Point(500, 1020))!.Order));
    }

    [Fact]
    public void CombinedButtonsStillLetTheOthersBeDragged()
    {
        AppWindow second = Window(4, Notepad, "d - Notepad");
        TaskbarLayout layout = TaskbarLayout.Build([A, second, B],
            [Button("Notepad - 2 running windows", 0), Button("b - Code", 60)]);

        Assert.Null(layout.WindowOrder); // the order can't be learned
        Assert.NotNull(layout.Problem);
        Assert.Equal(new IntPtr(2), layout.WindowAt(new Point(90, 1020)));
        Assert.Equal(IntPtr.Zero, layout.WindowAt(new Point(30, 1020)));
    }

    [Fact]
    public void AVerticalTaskbarWorksTopToBottom()
    {
        TaskbarButton Vertical(string name, int top) => new(name, 0, new Rectangle(0, top, 48, 40), Horizontal: false);
        TaskbarLayout layout = TaskbarLayout.Build([A, B], [Vertical("a - Notepad", 0), Vertical("b - Code", 40)]);

        DropTarget target = layout.Drop(new IntPtr(2), new Point(20, 5))!;

        Assert.Equal([2, 1], Handles(target.Order));
        Assert.Equal(new Rectangle(0, -1, 48, 3), target.Marker);
    }

    // A bottom taskbar: a pinned app's button, then three windows' buttons, 60 pixels wide, 40 high, at y 1000.
    private static TaskbarButton Button(string name, int left, int bar = 0) =>
        new(name, bar, new Rectangle(left, 1000, 60, 40), Horizontal: true);

    private static TaskbarLayout Layout() => TaskbarLayout.Build(
        [A, B, C], [Button("Pinned app", 0), Button("a - Notepad", 60), Button("b - Code", 120), Button("c", 180)]);

    private static int[] Handles(IEnumerable<IntPtr> handles) => handles.Select(h => (int)h).ToArray();
}
