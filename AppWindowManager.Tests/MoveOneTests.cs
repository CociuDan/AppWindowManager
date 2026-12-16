namespace AppWindowManager.Tests;

public class MoveOneTests
{
    // Windows 1-2 are Notepad's, 3-5 Code's, 6 Paint's.
    private static readonly Dictionary<IntPtr, string> Apps = new()
    {
        [1] = "notepad", [2] = "notepad", [3] = "code", [4] = "code", [5] = "code", [6] = "paint",
    };

    private static readonly List<IntPtr> Grouped = [1, 2, 3, 4, 5, 6];

    [Fact]
    public void AWindowMovesWithinItsApp()
    {
        Assert.Equal([1, 2, 4, 3, 5, 6], Move(Grouped, 4, -1));
        Assert.Equal([1, 2, 3, 5, 4, 6], Move(Grouped, 4, 1));
    }

    [Fact]
    public void TheFirstWindowTakesItsAppPastTheAppBefore()
    {
        Assert.Equal([3, 4, 5, 1, 2, 6], Move(Grouped, 3, -1));
    }

    [Fact]
    public void TheLastWindowTakesItsAppPastTheAppAfter()
    {
        Assert.Equal([1, 2, 6, 3, 4, 5], Move(Grouped, 5, 1));
        Assert.Equal([3, 4, 5, 1, 2, 6], Move(Grouped, 2, 1));
    }

    [Fact]
    public void WithoutGroupingAWindowChangesPlacesWithItsNeighbour()
    {
        List<IntPtr> mixed = [1, 3, 2, 4, 5, 6];

        Assert.Equal([3, 1, 2, 4, 5, 6], Move(mixed, 3, -1));
        Assert.Equal([1, 3, 4, 2, 5, 6], Move(mixed, 2, 1));
    }

    [Fact]
    public void NothingMovesPastEitherEnd()
    {
        Assert.Null(Ordering.MoveOne(Grouped, 1, -1, h => Apps[h]));
        Assert.Null(Ordering.MoveOne(Grouped, 6, 1, h => Apps[h]));
        Assert.Null(Ordering.MoveOne(Grouped, 9, 1, h => Apps[h]));
    }

    private static List<IntPtr> Move(List<IntPtr> order, IntPtr window, int step) =>
        Ordering.MoveOne(order, window, step, h => Apps[h])!;
}

public class SwitcherSearchTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("budget", true)]
    [InlineData("BUDGET word", true)]
    [InlineData("budget excel", false)]
    [InlineData("  report  ", false)]
    public void EveryWordIsInTheTitleOrTheAppsName(string query, bool matches)
    {
        Assert.Equal(matches, WindowSwitcher.Matches(query, "Budget.docx - Word", "Microsoft Word"));
    }
}
