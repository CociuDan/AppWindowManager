using static AppWindowManager.Tests.TestWindows;

namespace AppWindowManager.Tests;

public class OrderingTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void NewWindowsGetSlotsAtTheEnd()
    {
        var entries = new List<Entry> { Entry("a", Notepad, "a") };
        var map = new Dictionary<IntPtr, string> { [new IntPtr(1)] = "a" };
        var windows = new[] { Window(1, Notepad, "a"), Window(2, Code, "new") };

        var added = Ordering.EnsureEntries(windows, entries, map, Now);

        Assert.Equal(new IntPtr(2), Assert.Single(added).Handle);
        Assert.Equal(2, entries.Count);
        Assert.Equal("a", entries[0].Id);
        Assert.Equal(entries[1].Id, map[new IntPtr(2)]);
        Assert.Equal("new", entries[1].Title);
        Assert.Equal(Code, entries[1].ExePath);
        Assert.Equal(Now, entries[1].LastSeen);
    }

    [Fact]
    public void AWindowMappedToAMissingSlotGetsANewOne()
    {
        var entries = new List<Entry>();
        var map = new Dictionary<IntPtr, string> { [new IntPtr(1)] = "gone" };

        Ordering.EnsureEntries([Window(1, Notepad, "a")], entries, map, Now);

        Assert.Equal(Assert.Single(entries).Id, map[new IntPtr(1)]);
    }

    [Fact]
    public void RefreshUpdatesOpenWindowsSlots()
    {
        var entries = new List<Entry> { Entry("a", Notepad, "old"), Entry("b", Notepad, "closed") };
        var map = new Dictionary<IntPtr, string> { [new IntPtr(1)] = "a" };

        Ordering.RefreshFingerprints([Window(1, Notepad, "new", left: 50)], entries, map, Now);

        Assert.Equal("new", entries[0].Title);
        Assert.Equal(50, entries[0].Left);
        Assert.Equal(Now, entries[0].LastSeen);
        Assert.Equal("closed", entries[1].Title);
    }

    [Fact]
    public void ReorderingKeepsClosedWindowsSlotsInPlace()
    {
        var entries = new List<Entry>
        {
            Entry("a", Notepad, "a"), Entry("closed", Notepad, "x"), Entry("b", Notepad, "b"), Entry("c", Notepad, "c"),
        };
        var map = new Dictionary<IntPtr, string> { [new IntPtr(1)] = "a", [new IntPtr(2)] = "b", [new IntPtr(3)] = "c" };

        var result = Ordering.ReorderOpenEntries(entries, [new IntPtr(3), new IntPtr(1), new IntPtr(2)], map);

        Assert.Equal(["c", "closed", "a", "b"], result.Select(e => e.Id));
    }

    [Fact]
    public void InSavedOrderPutsUnknownWindowsLastInTheirOrder()
    {
        var entries = new List<Entry> { Entry("a", Notepad, "a"), Entry("b", Notepad, "b") };
        var map = new Dictionary<IntPtr, string> { [new IntPtr(1)] = "a", [new IntPtr(2)] = "b" };
        var windows = new[] { Window(9, Code, "x"), Window(2, Notepad, "b"), Window(8, Code, "y"), Window(1, Notepad, "a") };

        var result = Ordering.InSavedOrder(windows, entries, map);

        Assert.Equal([1, 2, 9, 8], result.Select(w => (int)w.Handle));
    }

    [Fact]
    public void DropStaleKeepsOpenAndRecentSlots()
    {
        var entries = new List<Entry>
        {
            new() { Id = "open-old", ExePath = Notepad, LastSeen = Now.AddDays(-100) },
            new() { Id = "closed-old", ExePath = Notepad, LastSeen = Now.AddDays(-100) },
            new() { Id = "closed-recent", ExePath = Notepad, LastSeen = Now.AddDays(-5) },
        };

        var dropped = Ordering.DropStale(entries, ["open-old"], Now.AddDays(-60));

        Assert.Equal(1, dropped);
        Assert.Equal(["open-old", "closed-recent"], entries.Select(e => e.Id));
    }
}

public class RematchTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
    private const string Code = TestWindows.Code;

    [Fact]
    public void WindowsWithPlaceholderTitlesFindTheirSlotsOnceTitlesLoad()
    {
        // VS Code restores two windows; both say "Visual Studio Code" until their folders load.
        var entries = new List<Entry>
        {
            TestWindows.Entry("alpha", Code, "a.cs - Alpha - Visual Studio Code", left: 0),
            TestWindows.Entry("beta", Code, "b.cs - Beta - Visual Studio Code", left: 0),
        };
        var map = new Dictionary<IntPtr, string>();
        var provisional = new HashSet<string>();
        var first = TestWindows.Window(1, Code, "Visual Studio Code");
        var second = TestWindows.Window(2, Code, "Visual Studio Code");

        Assert.True(Ordering.Rematch([first, second], entries, map, provisional, Now));
        var firstGuess = map[first.Handle];

        // The titles load the other way round from the first guess.
        var firstTitle = firstGuess == "alpha" ? "b.cs - Beta - Visual Studio Code" : "a.cs - Alpha - Visual Studio Code";
        var secondTitle = firstGuess == "alpha" ? "a.cs - Alpha - Visual Studio Code" : "b.cs - Beta - Visual Studio Code";
        var changed = Ordering.Rematch(
            [first with { Title = firstTitle }, second with { Title = secondTitle }], entries, map, provisional, Now);

        Assert.True(changed);
        Assert.Equal(firstGuess == "alpha" ? "beta" : "alpha", map[first.Handle]);
        Assert.Equal(2, entries.Count);
        Assert.Empty(provisional);
    }

    [Fact]
    public void AnExtraWindowGetsAProvisionalSlotThatGoesIfItFindsARealOne()
    {
        var entries = new List<Entry> { TestWindows.Entry("alpha", Code, "Alpha - Visual Studio Code") };
        var map = new Dictionary<IntPtr, string> { [new IntPtr(9)] = "alpha" }; // held by another, settled window
        var provisional = new HashSet<string>();
        var window = TestWindows.Window(1, Code, "Visual Studio Code");

        Ordering.Rematch([window], entries, map, provisional, Now);

        var made = Assert.Single(provisional);
        Assert.Equal(made, map[window.Handle]);
        Assert.Equal(2, entries.Count);
        Assert.Equal(made, entries[1].Id); // new slots go last

        // Rematched with no change, it keeps the same provisional slot.
        Assert.False(Ordering.Rematch([window], entries, map, provisional, Now));
        Assert.Equal(made, map[window.Handle]);

        // The other window closes, freeing "alpha", and this one's title turns out to be that one's.
        map.Remove(new IntPtr(9));
        Assert.True(Ordering.Rematch([window with { Title = "Alpha - Visual Studio Code" }], entries, map, provisional, Now));

        Assert.Equal("alpha", map[window.Handle]);
        Assert.Equal(["alpha"], entries.Select(e => e.Id));
        Assert.Empty(provisional);
    }

    [Fact]
    public void ANewWindowOfARunningAppGoesLast()
    {
        // Brave has a window open; another one closed earlier left its slot free. A new window, still on its new tab
        // page, isn't that one.
        const string brave = @"C:\Apps\brave.exe";
        var entries = new List<Entry>
        {
            TestWindows.Entry("open", brave, "Mail - Brave"),
            TestWindows.Entry("closed", brave, "News - Brave"),
            TestWindows.Entry("other", Code, "Alpha - Visual Studio Code"),
        };
        var map = new Dictionary<IntPtr, string> { [new IntPtr(9)] = "open" };
        var provisional = new HashSet<string>();
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { brave };
        var window = TestWindows.Window(1, brave, "New Tab - Brave");

        // Windows already put its button last, so nothing needs moving.
        Assert.False(Ordering.Rematch([window], entries, map, provisional, Now, running));

        Assert.Equal(map[window.Handle], entries[^1].Id);
        Assert.Contains(map[window.Handle], provisional);

        // Its page loads and it's the closed window's, brought back: it takes that slot.
        Assert.True(Ordering.Rematch([window with { Title = "News - Brave" }], entries, map, provisional, Now, running));

        Assert.Equal("closed", map[window.Handle]);
    }

    [Fact]
    public void ANewEmptyWindowGoesLastEvenWhereAnEmptyWindowClosed()
    {
        // An empty Brave window in the middle closed; its slot is still titled like any empty window.
        const string brave = @"C:\Apps\brave.exe";
        var entries = new List<Entry>
        {
            TestWindows.Entry("first", brave, "Mail - Brave"),
            TestWindows.Entry("empty", brave, "New Tab - Brave"),
            TestWindows.Entry("last", brave, "News - Brave"),
        };
        var map = new Dictionary<IntPtr, string> { [new IntPtr(8)] = "first", [new IntPtr(9)] = "last" };
        var provisional = new HashSet<string>();
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { brave };
        var window = TestWindows.Window(1, brave, "New Tab - Brave");

        Assert.False(Ordering.Rematch([window], entries, map, provisional, Now, running));

        Assert.Equal(map[window.Handle], entries[^1].Id);
        Assert.NotEqual("empty", map[window.Handle]);
    }

    [Theory]
    [InlineData("New Tab - Brave", true)]
    [InlineData("New Private Tab - Brave", true)]
    [InlineData("Visual Studio Code", true)]
    [InlineData("Mail - Brave", false)]
    [InlineData("New tab ideas - Brave", false)]
    [InlineData("Alpha - Visual Studio Code", false)]
    public void KnowsATitleAnyEmptyWindowHas(string title, bool placeholder)
    {
        Assert.Equal(placeholder, Matching.IsPlaceholder(title, "Visual Studio Code"));
    }
    [Fact]
    public void AnAppStartingTakesItsSlotsWhateverTheTitles()
    {
        const string brave = @"C:\Apps\brave.exe";
        var entries = new List<Entry> { TestWindows.Entry("closed", brave, "News - Brave") };
        var map = new Dictionary<IntPtr, string>();
        var provisional = new HashSet<string>();
        var window = TestWindows.Window(1, brave, "New Tab - Brave");

        Ordering.Rematch([window], entries, map, provisional, Now, new HashSet<string>());

        Assert.Equal("closed", map[window.Handle]);
    }
    [Fact]
    public void ASingleWindowAppTakesItsSlotWhateverItsTitle()
    {
        const string notepad = TestWindows.Notepad;
        var entries = new List<Entry> { TestWindows.Entry("notes", notepad, "shopping.txt - Notepad") };
        var map = new Dictionary<IntPtr, string>();
        var provisional = new HashSet<string>();

        Ordering.Rematch([TestWindows.Window(1, notepad, "Untitled - Notepad")], entries, map, provisional, Now);

        Assert.Equal("notes", map[new IntPtr(1)]);
        Assert.Empty(provisional);
    }
}

public class LateMoveTests
{
    private const string Word = @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE";
    private static readonly DateTime Now = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TheStartScreenIsntConfirmedInTheSlotItTook()
    {
        var entries = WordSlots();
        var map = new Dictionary<IntPtr, string> { [new IntPtr(1)] = "report" };

        Assert.False(Ordering.IsConfirmed(TestWindows.Window(1, Word, "Word"), entries, map, new HashSet<string>()));
        Assert.True(Ordering.IsConfirmed(TestWindows.Window(1, Word, "Report.docx - Word"), entries, map, new HashSet<string>()));
        Assert.True(Ordering.IsConfirmed(TestWindows.Window(1, Word, "Report [AutoRecovered] - Word"), entries, map, new HashSet<string>()));
    }

    [Fact]
    public void ADocumentOpenedFromTheStartScreenMovesToItsOwnSlot()
    {
        var entries = WordSlots();
        var map = new Dictionary<IntPtr, string> { [new IntPtr(1)] = "report" }; // the start screen took Report's slot

        Assert.True(Ordering.MoveToBetterSlot(TestWindows.Window(1, Word, "Budget.docx - Word"), entries, map));

        Assert.Equal("budget", map[new IntPtr(1)]);
        Assert.Equal("Report.docx - Word", entries[0].Title); // the slot it left still knows its document
    }

    [Fact]
    public void ARecoveredDocumentFindsItsSlot()
    {
        var entries = WordSlots();
        var map = new Dictionary<IntPtr, string> { [new IntPtr(1)] = "report" };

        Assert.True(Ordering.MoveToBetterSlot(TestWindows.Window(1, Word, "Budget [AutoRecovered] - Word"), entries, map));
        Assert.Equal("budget", map[new IntPtr(1)]);
    }

    [Fact]
    public void ItStaysWhenItsTitleFitsItsOwnSlotOrNothingClearly()
    {
        var entries = WordSlots();
        var map = new Dictionary<IntPtr, string> { [new IntPtr(1)] = "report" };

        Assert.False(Ordering.MoveToBetterSlot(TestWindows.Window(1, Word, "Report.docx - Word"), entries, map));
        Assert.False(Ordering.MoveToBetterSlot(TestWindows.Window(1, Word, "Letter.docx - Word"), entries, map));
        Assert.Equal("report", map[new IntPtr(1)]);
    }

    [Fact]
    public void ANewTabDoesntSendAWindowToAClosedEmptyWindowsSlot()
    {
        List<Entry> entries = [TestWindows.Entry("page", Word, "Instagram - Brave"), TestWindows.Entry("empty", Word, "New Tab - Brave")];
        var map = new Dictionary<IntPtr, string> { [new IntPtr(1)] = "page" };

        Assert.False(Ordering.MoveToBetterSlot(TestWindows.Window(1, Word, "New Tab - Brave"), entries, map));
        Assert.Equal("page", map[new IntPtr(1)]);
    }

    [Fact]
    public void ItNeverTakesASlotAnotherWindowHolds()
    {
        var entries = WordSlots();
        var map = new Dictionary<IntPtr, string> { [new IntPtr(1)] = "report", [new IntPtr(2)] = "budget" };

        Assert.False(Ordering.MoveToBetterSlot(TestWindows.Window(1, Word, "Budget.docx - Word"), entries, map));
        Assert.Equal("report", map[new IntPtr(1)]);
    }

    [Fact]
    public void OnceSettledASlotIsItsWindowsWhateverPageItShows()
    {
        var entries = WordSlots();
        var map = new Dictionary<IntPtr, string> { [new IntPtr(1)] = "report" };
        bool Settled(string title) =>
            Ordering.IsConfirmed(TestWindows.Window(1, Word, title), entries, map, new HashSet<string>(), settled: true);

        Assert.True(Settled("Letter.docx - Word"));
        Assert.False(Settled("Word"));
        Assert.False(Settled("Document1 - Word"));
    }

    [Fact]
    public void WindowsThatFitEachOthersSlotsDontSwapWhenMatchedAgain()
    {
        var entries = new List<Entry> { Entry("a", Code, "Alpha - App"), Entry("b", Code, "Beta - App") };
        entries[0].LastSeen = Now;
        entries[1].LastSeen = Now.AddDays(-1);
        var map = new Dictionary<IntPtr, string>();
        var first = Window(1, Code, "One - App");
        var second = Window(2, Code, "Two - App");

        Ordering.Rematch([first, second], entries, map, [], Now);
        var before = new Dictionary<IntPtr, string>(map);
        // The other one came to the front, so it's listed first now.
        var moved = Ordering.Rematch([second, first], entries, map, [], Now);

        Assert.False(moved);
        Assert.Equal(before, map);
    }

    [Fact]
    public void OnlyTheAppWhoseWindowsWereDraggedIsRearranged()
    {
        string App(IntPtr h) => h < 10 ? "browser" : "editor";
        IntPtr[] before = [1, 2, 3, 11, 12];

        Assert.Equal([1, 2, 3], Ordering.Rearranged(before, [2, 1, 3, 11, 12], App).Order());
        Assert.Empty(Ordering.Rearranged(before, [11, 12, 1, 2, 3], App));
    }

    [Fact]
    public void ASlotInUseKeepsItsTitleButCountsAsOpen()
    {
        var entries = WordSlots();
        entries[0].LastSeen = entries[1].LastSeen = Now.AddDays(-3);

        Ordering.Touch([TestWindows.Window(1, Word, "Word")], entries, new Dictionary<IntPtr, string> { [1] = "report" }, Now);

        Assert.Equal("Report.docx - Word", entries[0].Title);
        Assert.Equal(Now, entries[0].LastSeen);
        Assert.Equal(Now.AddDays(-3), entries[1].LastSeen);
    }

    private static List<Entry> WordSlots() =>
    [
        TestWindows.Entry("report", Word, "Report.docx - Word"),
        TestWindows.Entry("budget", Word, "Budget.docx - Word"),
    ];
}
