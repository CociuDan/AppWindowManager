using static AppWindowManager.Tests.TestWindows;

namespace AppWindowManager.Tests;

public sealed class StoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "AppWindowManager.Tests", Guid.NewGuid().ToString("N"));

    public StoreTests()
    {
        Log.FilePath = Path.Combine(_folder, "test.log");
    }

    [Fact]
    public void AMissingFileGivesAnEmptyState()
    {
        SavedState state = new Store(Path.Combine(_folder, "none.json")).Load();

        Assert.Empty(state.Entries);
        Assert.Equal(ReorderMethod.TaskbarList, state.Settings.ReorderMethod);
    }

    [Fact]
    public void SavesAndLoadsTheOrderAndSettings()
    {
        var store = new Store(Path.Combine(_folder, "order.json"));
        var state = new SavedState
        {
            Entries = [Entry("a", Notepad, "a", left: 10), Entry("b", Code, "b")],
            Settings = new Settings { ReorderMethod = ReorderMethod.HideShow, IgnoredApps = [Explorer] },
        };

        store.Save(state);
        SavedState loaded = store.Load();

        Assert.Equal(["a", "b"], loaded.Entries.Select(e => e.Id));
        Assert.Equal(10, loaded.Entries[0].Left);
        Assert.Equal(ReorderMethod.HideShow, loaded.Settings.ReorderMethod);
        Assert.Equal([Explorer], loaded.Settings.IgnoredApps);
    }

    [Fact]
    public void ABrokenFileGivesAnEmptyState()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "broken.json");
        File.WriteAllText(path, "{ not json");

        Assert.Empty(new Store(path).Load().Entries);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public sealed class StoreBackupTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "AppWindowManager.Tests", Guid.NewGuid().ToString("N"));

    public StoreBackupTests()
    {
        Log.FilePath = Path.Combine(_folder, "test.log");
        Directory.CreateDirectory(_folder);
    }

    [Fact]
    public void SavingKeepsThePreviousOrderAsTheBackup()
    {
        var store = new Store(Path.Combine(_folder, "order.json"));

        store.Save(WithEntry("first"));
        store.Save(WithEntry("second"));

        Assert.Equal("second", Assert.Single(store.Load().Entries).Id);
        Assert.Contains("first", File.ReadAllText(store.BackupPath));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Theory]
    [InlineData("")]               // the power went before anything was written
    [InlineData("\0\0\0\0")]       // written as far as its size, not its contents
    [InlineData("{ \"Entries\": [")] // cut short
    public void ADamagedFileFallsBackToTheBackup(string damaged)
    {
        var store = new Store(Path.Combine(_folder, "order.json"));
        store.Save(WithEntry("good"));
        store.Save(WithEntry("newer"));
        File.WriteAllText(store.FilePath, damaged);

        Assert.Equal("good", Assert.Single(store.Load().Entries).Id);
    }

    [Fact]
    public void AMissingFileFallsBackToTheBackup()
    {
        var store = new Store(Path.Combine(_folder, "order.json"));
        store.Save(WithEntry("good"));
        store.Save(WithEntry("newer"));
        File.Delete(store.FilePath);

        Assert.Equal("good", Assert.Single(store.Load().Entries).Id);
    }

    private static SavedState WithEntry(string id) =>
        new() { Entries = [TestWindows.Entry(id, TestWindows.Notepad, id)] };

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
