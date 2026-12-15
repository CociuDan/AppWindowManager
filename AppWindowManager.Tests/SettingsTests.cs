namespace AppWindowManager.Tests;

public class SettingsTests
{
    private const string Word = @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE";

    [Fact]
    public void LeavingAnAppAloneAddsItOnce()
    {
        var settings = new Settings();

        Assert.True(settings.SetIgnored(Word, true));
        Assert.False(settings.SetIgnored(Word.ToLowerInvariant(), true));

        Assert.Equal([Word], settings.IgnoredApps);
        Assert.True(settings.IsIgnored(Word.ToUpperInvariant()));
    }

    [Fact]
    public void TakingAnAppBackRemovesItWhateverItsCase()
    {
        var settings = new Settings { IgnoredApps = [Word, @"C:\Tools\other.exe"] };

        Assert.True(settings.SetIgnored(Word.ToLowerInvariant(), false));
        Assert.False(settings.SetIgnored(Word, false));

        Assert.Equal([@"C:\Tools\other.exe"], settings.IgnoredApps);
        Assert.False(settings.IsIgnored(Word));
    }
}

public class AppNamesTests
{
    [Fact]
    public void AnAppIsNamedByItsDescription()
    {
        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");

        Assert.Equal("Notepad", AppNames.Of(notepad));
    }

    [Fact]
    public void AnAppThatIsGoneIsNamedByItsFile()
    {
        Assert.Equal("Uninstalled", AppNames.Of(@"C:\Program Files\Gone\Uninstalled.exe"));
    }
}
