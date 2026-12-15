using static AppWindowManager.Tests.TestWindows;

namespace AppWindowManager.Tests;

public class TaskbarTests
{
    [Fact]
    public void MatchesButtonsByTitleInTaskbarOrder()
    {
        var windows = new[] { Window(1, Notepad, "a - Notepad"), Window(2, Code, "b - Code") };

        IReadOnlyList<AppWindow>? order = Taskbar.MatchButtons(windows,
            ["Pinned app", "b - Code", "a - Notepad"], out string? problem, out _);

        Assert.Null(problem);
        Assert.Equal([2, 1], order!.Select(w => (int)w.Handle));
    }

    [Fact]
    public void ALooseMatchCantTakeAnExactMatchsButton()
    {
        var windows = new[] { Window(1, Notepad, "Notes"), Window(2, Notepad, "Notes - draft") };

        IReadOnlyList<AppWindow>? order = Taskbar.MatchButtons(windows,
            ["Notes - draft - 2 running windows", "Notes"], out _, out _);

        Assert.Equal([2, 1], order!.Select(w => (int)w.Handle));
    }

    [Fact]
    public void CombinedButtonsMakeTheOrderUnknown()
    {
        var windows = new[] { Window(1, Notepad, "a - Notepad"), Window(2, Notepad, "b - Notepad") };

        IReadOnlyList<AppWindow>? order = Taskbar.MatchButtons(windows, ["Notepad - 2 running windows"], out string? problem, out _);

        Assert.Null(order);
        Assert.NotNull(problem);
    }

    [Fact]
    public void TwoButtonsWithTheSameTitleAreAmbiguous()
    {
        var windows = new[] { Window(1, Explorer, "Documents") };

        Assert.Null(Taskbar.MatchButtons(windows, ["Documents - File Explorer", "Documents - Folder"], out _, out _));
    }

    [Theory]
    [InlineData(new[] { 1, 2, 3 }, new[] { 1, 2, 3 }, true)]
    [InlineData(new[] { 9, 1, 8, 2, 3 }, new[] { 1, 2, 3 }, true)]
    [InlineData(new[] { 2, 1, 3 }, new[] { 1, 2, 3 }, false)]
    [InlineData(new[] { 1, 3 }, new[] { 1, 2, 3 }, true)] // a window without a readable button is left out
    public void InOrder(int[] current, int[] desired, bool expected)
    {
        Assert.Equal(expected, Taskbar.InOrder(
            current.Select(i => new IntPtr(i)).ToList(), desired.Select(i => new IntPtr(i)).ToList()));
    }
}

public class KeptPrefixTests
{
    private static List<IntPtr> H(params int[] handles) => handles.Select(h => new IntPtr(h)).ToList();

    [Theory]
    [InlineData(new[] { 1, 2, 3, 4 }, new[] { 1, 3, 2, 4 }, 1)] // 3 dragged before 2: 1 stays, the rest are re-added
    [InlineData(new[] { 9, 1, 8, 2, 3 }, new[] { 1, 2, 3 }, 3)] // other buttons don't count
    [InlineData(new[] { 2, 1 }, new[] { 1, 2 }, 0)]
    [InlineData(new[] { 1, 2 }, new[] { 1, 2, 3 }, 2)] // one not on the taskbar yet goes after
    public void KeepsTheButtonsAlreadyInPlace(int[] current, int[] desired, int kept)
    {
        Assert.Equal(kept, Taskbar.KeptPrefix(H(current), H(desired)));
    }
}
