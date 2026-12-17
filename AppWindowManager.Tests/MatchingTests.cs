using static AppWindowManager.Tests.TestWindows;

namespace AppWindowManager.Tests;

public class MatchingTests
{
    [Fact]
    public void WindowsOfAnotherAppNeverMatch()
    {
        var windows = new[] { Window(1, Notepad, "notes.txt - Notepad") };
        var entries = new[] { Entry("a", Code, "notes.txt - Notepad") };

        Assert.Empty(Matching.MatchWindowsToEntries(windows, entries));
    }

    [Fact]
    public void ExePathsAreComparedWithoutCase()
    {
        var windows = new[] { Window(1, Notepad.ToUpperInvariant(), "x") };
        var entries = new[] { Entry("a", Notepad, "y") };

        Assert.Equal("a", Matching.MatchWindowsToEntries(windows, entries)[new IntPtr(1)]);
    }

    [Fact]
    public void EachWindowGetsTheSlotWithItsTitle()
    {
        var windows = new[] { Window(1, Code, "b.cs - Project"), Window(2, Code, "a.cs - Project") };
        var entries = new[] { Entry("a", Code, "a.cs - Project"), Entry("b", Code, "b.cs - Project") };

        var map = Matching.MatchWindowsToEntries(windows, entries);

        Assert.Equal("b", map[new IntPtr(1)]);
        Assert.Equal("a", map[new IntPtr(2)]);
    }

    [Fact]
    public void ASimilarTitleWinsOverAnotherWindowsPlace()
    {
        var windows = new[] { Window(1, Code, "Program.cs - Alpha - Visual Studio Code", left: 900) };
        var entries = new[]
        {
            Entry("alpha", Code, "README.md - Alpha - Visual Studio Code", left: 0),
            Entry("beta", Code, "main.ts - Beta", left: 900),
        };

        Assert.Equal("alpha", Matching.MatchWindowsToEntries(windows, entries)[new IntPtr(1)]);
    }

    [Fact]
    public void WithTheSameTitlesThePlaceDecides()
    {
        var windows = new[] { Window(1, Explorer, "Documents", left: 1000), Window(2, Explorer, "Documents", left: 0) };
        var entries = new[] { Entry("left", Explorer, "Documents", left: 0), Entry("right", Explorer, "Documents", left: 1000) };

        var map = Matching.MatchWindowsToEntries(windows, entries);

        Assert.Equal("right", map[new IntPtr(1)]);
        Assert.Equal("left", map[new IntPtr(2)]);
    }

    [Fact]
    public void AWindowWithANewTitleStillTakesItsAppsFreeSlot()
    {
        var windows = new[] { Window(1, Notepad, "Untitled - Notepad") };
        var entries = new[] { Entry("a", Notepad, "shopping.txt - Notepad") };

        Assert.Equal("a", Matching.MatchWindowsToEntries(windows, entries)[new IntPtr(1)]);
    }

    [Fact]
    public void EachSlotIsUsedOnce()
    {
        var windows = new[] { Window(1, Notepad, "a"), Window(2, Notepad, "b") };
        var entries = new[] { Entry("only", Notepad, "a") };

        var map = Matching.MatchWindowsToEntries(windows, entries);

        Assert.Single(map);
        Assert.Equal("only", map[new IntPtr(1)]);
    }

    [Theory]
    [InlineData("a b c", "a b c", 1.0)]
    [InlineData("A B", "a b", 1.0)]
    [InlineData("a b", "c d", 0.0)]
    [InlineData("a b c d", "a b", 0.5)]
    [InlineData("notes - Notepad", "todo - Notepad", 0.0)] // the app's name is left out
    [InlineData("Report.docx - Word", "Report [AutoRecovered] - Word", 1.0)] // a recovered document is the same one
    [InlineData("Report.docx - Word", "Report.docx [Compatibility Mode] - Word", 1.0)]
    [InlineData("Report.docx - Word", "Budget.docx - Word", 0.0)]
    [InlineData("Word", "Report.docx - Word", 0.0)] // the start screen is like no document
    [InlineData("Q3 Report.docx - Word", "Report.docx - Word", 0.5)]
    [InlineData("a.cs - Alpha - Visual Studio Code", "b.cs - Alpha - Visual Studio Code", 1.0 / 3)]
    [InlineData("", "", 0.0)]
    public void WordSimilarity(string a, string b, double expected)
    {
        Assert.Equal(expected, Matching.WordSimilarity(a, b), 6);
    }

    [Fact]
    public void AWindowWithANewTitleTakesTheSlotOpenMostRecently()
    {
        var windows = new[] { Window(1, Code, "Restored page - Brave") };
        var old = Entry("old", Code, "Closed days ago - Brave");
        old.LastSeen = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);
        var recent = Entry("recent", Code, "Open before the restart - Brave");
        recent.LastSeen = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal("recent", Matching.MatchWindowsToEntries(windows, [old, recent])[new IntPtr(1)]);
    }
}
