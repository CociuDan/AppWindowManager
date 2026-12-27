using System.Drawing;
using static AppWindowManager.Tests.TestWindows;

namespace AppWindowManager.Tests;

/// <summary>A taskbar that combines each app's windows into one button, as read on a real Windows 10 taskbar.</summary>
public class ThumbnailTests
{
    [Fact]
    public void AButtonIsNeverGivenAnotherAppsWindows()
    {
        // Brave's 3 windows aren't known, and VS Code has as many: its windows all say they're VS Code's, so they
        // aren't taken for Brave's.
        TaskbarButton[] buttons =
        [
            Visible("Dan - Brave - 3 running windows", 0), Hidden("Dan - Brave - 3 running windows", 0),
            Hidden("Dan - Brave - 3 running windows", 0), Hidden("Dan - Brave - 3 running windows", 0),
            .. Buttons,
        ];

        var layout = TaskbarLayout.Build([Code1, Pad1, Code2, Folder, Pad2, Code3], buttons);

        Assert.Equal(["Notepad - 2 running windows", "Visual Studio Code - 3 running windows"], layout.Groups.Select(g => g.Button.Name));
        Assert.Equal([1, 2, 3], Handles(layout.Groups[1].Windows));
    }
    [Fact]
    public void ADroppedOrderIsTakenStraightAway()
    {
        var layout = Layout().WithOrder([new IntPtr(3), new IntPtr(4), new IntPtr(1), new IntPtr(6), new IntPtr(5), new IntPtr(2)]);

        Assert.Equal([4, 5], Handles(layout.Groups[0].Windows));
        Assert.Equal([3, 1, 2], Handles(layout.Groups[1].Windows));
        Assert.Equal([3, 4, 1, 6, 5, 2], Handles(layout.SavedOrder));
    }
    [Theory]
    [InlineData(100, 1)]
    [InlineData(230, 2)]  // an equal share of the preview would still be the first's
    [InlineData(315, 2)]  // in the gap, nearer the second
    [InlineData(330, 3)]  // and here still the second's
    [InlineData(500, 3)]
    public void APressIsOnTheThumbnailThereWhateverTheirSizes(int x, int window) =>
        Assert.Equal(new IntPtr(window), Uneven().WindowAt(new Point(x, 1300)));

    [Fact]
    public void ThumbnailsOfDifferentSizesMakeWayOnce()
    {
        var drag = new ThumbnailDrag(Uneven(), new IntPtr(2)); // the narrow one

        Assert.False(drag.MoveTo(new Point(267, 1300)));
        Assert.True(drag.MoveTo(new Point(470, 1300)));
        Assert.Equal([1, 3, 2], Handles(drag.Live));
        Assert.False(drag.MoveTo(new Point(471, 1300))); // it stays there while the pointer does
        Assert.True(drag.MoveTo(new Point(20, 1300)));
        Assert.Equal([2, 1, 3], Handles(drag.Live));
    }

    [Theory]
    [InlineData("preview=1,2\nplaces=8,8,208,141;225,8,309,141", 2, true)]
    [InlineData("preview=1,2,3\nplaces=8,8,208,141;225,8,309,141", 3, false)]
    [InlineData("preview=1,2\nplaces=8,8,208;225,8,309,141", 2, false)]
    [InlineData("preview=1,2", 2, false)]
    public void ReadsThePlacesExplorerGives(string answer, int count, bool read)
    {
        var places = TaskbarHook.ParsePlaces(answer, count);

        Assert.Equal(read ? [Rectangle.FromLTRB(8, 8, 208, 141), Rectangle.FromLTRB(225, 8, 309, 141)] : null, places);
    }

    // As Windows 10 showed a wide, a narrow and another wide window.
    private static ThumbnailStrip Uneven() => new(
        new ButtonGroup(new TaskbarButton("App", 0, new Rectangle(200, 1400, 49, 40), true), [new IntPtr(1), new IntPtr(2), new IntPtr(3)]),
        new Rectangle(0, 1251, 529, 149),
        [Rectangle.FromLTRB(8, 1259, 208, 1392), Rectangle.FromLTRB(225, 1259, 309, 1392), Rectangle.FromLTRB(326, 1259, 521, 1392)]);

    [Fact]
    public void ThumbnailsInTheSavedOrderAreLeftAlone() => Assert.Empty(Layout().Misplaced());

    [Fact]
    public void AThumbnailExplorerPutLastIsFound()
    {
        var group = Layout().Groups[0];
        var windows = group.Windows.Select((h, i) => Window((int)h, Code, $"w{i}")).ToList();
        var moved = group.Windows.Skip(1).Append(group.Windows[0]).ToList();
        var name = $"Code - {windows.Count} running windows";
        var buttons = Enumerable.Range(0, windows.Count + 1)
            .Select(i => new TaskbarButton(name, 0, new Rectangle(0, 0, 50, 40), true, Hidden: i > 0))
            .ToList();

        var misplaced = Assert.Single(TaskbarLayout.Build(windows, buttons, null, _ => moved).Misplaced());

        // The first stays, and the rest go after it again.
        Assert.Equal(group.Windows.Skip(1), misplaced.Readd);
    }

    [Fact]
    public void ShownOrderReplacesTheSavedOne()
    {
        var layout = TaskbarLayout.Build([Code1, Pad1, Code2, Folder, Pad2, Code3], Buttons, null,
            group => group.Count == 3 ? [new IntPtr(2), new IntPtr(3), new IntPtr(1)] : null);

        Assert.Equal([4, 5], Handles(layout.Groups[0].Windows));
        Assert.Equal([2, 3, 1], Handles(layout.Groups[1].Windows));
    }

    private static readonly AppWindow Code1 = Window(1, Code, "One - Visual Studio Code");
    private static readonly AppWindow Code2 = Window(2, Code, "Two - Visual Studio Code");
    private static readonly AppWindow Code3 = Window(3, Code, "Three - Visual Studio Code");
    private static readonly AppWindow Pad1 = Window(4, Notepad, "a - Notepad");
    private static readonly AppWindow Pad2 = Window(5, Notepad, "b - Notepad");
    private static readonly AppWindow Folder = Window(6, Explorer, "This PC");

    // A combined button comes before its windows' invisible entries; a lone window's invisible entry before its button.
    private static readonly TaskbarButton[] Buttons =
    [
        Visible("Notepad - 2 running windows", 147), Hidden("Notepad - 2 running windows", 147), Hidden("Notepad - 2 running windows", 147),
        HiddenEmpty("File Explorer - 1 running window"), Visible("File Explorer - 1 running window", 196),
        Visible("Plex", 245),
        Visible("Visual Studio Code - 3 running windows", 294), Hidden("Visual Studio Code - 3 running windows", 294),
        Hidden("Visual Studio Code - 3 running windows", 294), Hidden("Visual Studio Code - 3 running windows", 294),
    ];

    [Fact]
    public void ACombinedButtonGetsItsAppsWindowsInSavedOrder()
    {
        var layout = Layout();

        Assert.Equal(2, layout.Groups.Count);
        Assert.Equal([4, 5], Handles(layout.Groups[0].Windows));
        Assert.Equal([1, 2, 3], Handles(layout.Groups[1].Windows));
        Assert.Equal(layout.Groups[1], layout.GroupAt(new Point(300, 1410)));
        // Combined buttons and invisible entries aren't anyone's own button.
        Assert.Equal(["File Explorer - 1 running window", "Plex"], layout.Buttons.Select(b => b.Button.Name));
    }

    [Fact]
    public void TwoAppsWithAsManyWindowsAreToldApartByName()
    {
        var pad3 = Window(7, Notepad, "c - Notepad");
        var layout = TaskbarLayout.Build([Code1, Pad1, Code2, Pad2, Code3, pad3],
        [
            Visible("Visual Studio Code - 3 running windows", 0), Hidden("Visual Studio Code - 3 running windows", 0),
            Hidden("Visual Studio Code - 3 running windows", 0), Hidden("Visual Studio Code - 3 running windows", 0),
            Visible("Notepad - 3 running windows", 49), Hidden("Notepad - 3 running windows", 49),
            Hidden("Notepad - 3 running windows", 49), Hidden("Notepad - 3 running windows", 49),
        ]);

        Assert.Equal([1, 2, 3], Handles(layout.Groups[0].Windows));
        Assert.Equal([4, 5, 7], Handles(layout.Groups[1].Windows));
    }

    [Fact]
    public void ThePreviewBelongsToTheButtonLastHovered()
    {
        var layout = Layout();
        // Pushed in from the screen's edge, the preview's middle is nearer Code's button than Notepad's.
        var bounds = new Rectangle(0, 1251, 600, 149);

        Assert.Equal([4, 5], Handles(layout.Strip(bounds, layout.Groups[0])!.Group.Windows));
        Assert.Equal([1, 2, 3], Handles(layout.Strip(bounds)!.Group.Windows));
    }

    private static TaskbarButton Visible(string name, int left) => new(name, 0, new Rectangle(left, 1400, 49, 40), true);

    private static TaskbarButton Hidden(string name, int left) => new(name, 0, new Rectangle(left, 1400, 49, 40), true, Hidden: true);

    private static TaskbarButton HiddenEmpty(string name) => new(name, 0, Rectangle.Empty, true, Hidden: true);

    private static TaskbarLayout Layout() => TaskbarLayout.Build([Code1, Pad1, Code2, Folder, Pad2, Code3], Buttons);

    private static int[] Handles(IEnumerable<IntPtr> handles) => handles.Select(h => (int)h).ToArray();

}
public class ThumbnailDragTests
{
    [Fact]
    public void TheThumbnailsMakeWayAsItGoes()
    {
        var drag = Drag();

        Assert.False(drag.MoveTo(new Point(500, 1300))); // still over its own place
        Assert.False(drag.Changed);
        Assert.Empty(drag.ToReadd());

        Assert.True(drag.MoveTo(new Point(100, 1300))); // over the first: 3 goes first
        Assert.Equal([3, 1, 2, 4, 5], Handles(drag.Live));
        Assert.Equal(new Rectangle(0, 1251, 216, 149), drag.DraggedBounds);

        Assert.True(drag.MoveTo(new Point(700, 1300))); // on to the fourth place
        Assert.Equal([1, 2, 4, 3, 5], Handles(drag.Live));
        Assert.True(drag.Changed);
        // Only once let go: 1, 2 and 4 stay, 3 and 5 are put back after them.
        Assert.Equal([3, 5], Handles(drag.ToReadd()));
    }

    [Fact]
    public void OffThePreviewNothingMoves()
    {
        var drag = Drag();
        drag.MoveTo(new Point(1000, 1300));

        Assert.False(drag.MoveTo(new Point(1000, 800)));
        Assert.Equal([1, 2, 4, 5, 3], Handles(drag.Live));
        Assert.Equal([3], Handles(drag.ToReadd()));
    }

    [Fact]
    public void TheNewOrderKeepsTheGroupsPlacesAmongTheOtherWindows()
    {
        var drag = Drag();
        drag.MoveTo(new Point(100, 1300));

        Assert.Equal([3, 9, 1, 2, 8, 4, 5], Handles(drag.FullOrder(new[] { 1, 9, 2, 3, 8, 4, 5 }.Select(h => new IntPtr(h)).ToList())));
    }

    [Theory]
    [InlineData(new[] { 1, 2, 3, 4, 5 }, new[] { 1, 4, 2, 3, 5 }, new[] { 2, 3, 5 })]
    [InlineData(new[] { 1, 2, 3 }, new[] { 1, 2, 3 }, new int[0])]
    [InlineData(new[] { 1, 2, 3 }, new[] { 3, 2, 1 }, new[] { 2, 1 })]
    [InlineData(new[] { 1, 2, 3 }, new[] { 2, 3, 1 }, new[] { 1 })]
    public void PutsBackOnlyWhatsOutOfOrder(int[] current, int[] desired, int[] readd)
    {
        Assert.Equal(readd, Handles(Taskbar.ToReadd(current.Select(h => new IntPtr(h)).ToList(), desired.Select(h => new IntPtr(h)).ToList())));
    }

    private static int[] Handles(IEnumerable<IntPtr> handles) => handles.Select(h => (int)h).ToArray();

    // Five thumbnails, 216 pixels each, as for five Brave windows; the third (3) is picked up.
    private static ThumbnailDrag Drag()
    {
        var group = new ButtonGroup(new TaskbarButton("Brave - 5 running windows", 0, new Rectangle(147, 1400, 49, 40), true),
            [new IntPtr(1), new IntPtr(2), new IntPtr(3), new IntPtr(4), new IntPtr(5)]);
        return new ThumbnailDrag(new ThumbnailStrip(group, new Rectangle(0, 1251, 1080, 149)), new IntPtr(3));
    }
}
