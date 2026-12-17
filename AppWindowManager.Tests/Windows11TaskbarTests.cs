using System.Drawing;
using static AppWindowManager.Tests.TestWindows;

namespace AppWindowManager.Tests;

public class Windows11TaskbarTests
{
    [Theory]
    [InlineData("Visual Studio Code - 5 running windows pinned", 5, "Visual Studio Code")]
    [InlineData("Claude - 1 running window pinned", 1, "Claude")]
    [InlineData("Settings - 1 running window", 1, "Settings")]
    [InlineData("Postman pinned", 0, "Postman")]
    [InlineData("Remote Desktop Manager (RDM) - 1 running window pinned", 1, "Remote Desktop Manager (RDM)")]
    public void ReadsTheButtonsName(string name, int running, string app)
    {
        Assert.Equal(running, Windows11Taskbar.RunningWindows(name));
        Assert.Equal(app, Windows11Taskbar.AppName(name));
    }

    [Fact]
    public void AnAppIdInAKnownFolderNamesItsExe()
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);

        Assert.Equal(Path.Combine(system, "cmd.exe"),
            Windows11Taskbar.ExePathOf(@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe"), ignoreCase: true);
        Assert.Null(Windows11Taskbar.ExePathOf("Microsoft.VisualStudioCode"));
    }

    private const string Cmd = @"C:\Windows\System32\cmd.exe";
    private const string Telegram = @"C:\Apps\Telegram.exe";

    private static readonly AppWindow Code1 = Window(1, Code, "a.cs - Visual Studio Code");
    private static readonly AppWindow Code2 = Window(2, Code, "b.cs - Visual Studio Code");
    private static readonly AppWindow Prompt = Window(3, Cmd, "Command Prompt");
    private static readonly AppWindow Chat = Window(4, Telegram, "Saved Messages");

    // Code sets its own app ID; Command Prompt is known by its exe's place; Telegram only by its name.
    private static string GroupOf(AppWindow window) => window.ExePath == Code ? "Microsoft.VisualStudioCode" : window.ExePath;
    private static string AppName(string exe) => exe == Telegram ? "Telegram" : Path.GetFileNameWithoutExtension(exe);

    private static TaskbarButton Button(string name, int left, string? appId) =>
        new(name, 0, new Rectangle(left, 1392, 44, 48), true, AppId: appId);

    private static readonly TaskbarButton[] Buttons =
    [
        Button("Postman pinned", 0, "com.squirrel.Postman.Postman"),
        Button("Telegram - 1 running window", 44, "Telegram.TelegramDesktop"),
        Button("Command Prompt - 1 running window", 88, @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe"),
        Button("Visual Studio Code - 2 running windows pinned", 132, "Microsoft.VisualStudioCode"),
    ];

    [Fact]
    public void MatchesEachAppsButtonByIdExeOrName()
    {
        var layout = TaskbarLayout.BuildByApp([Code1, Code2, Prompt, Chat], Buttons, GroupOf, AppName);

        Assert.Null(layout.Problem);
        Assert.Equal([[4], [3], [1, 2]], layout.Groups.Select(g => g.Windows.Select(h => (int)h).ToArray()));
        Assert.Equal([4, 3, 1, 2], layout.WindowOrder!.Select(h => (int)h));
    }

    [Fact]
    public void ScrollingFindsTheAppAndNothingIsAWindowsOwnButton()
    {
        var layout = TaskbarLayout.BuildByApp([Code1, Code2, Prompt, Chat], Buttons, GroupOf, AppName);

        Assert.Equal([1, 2], layout.GroupAt(new Point(150, 1410))!.Windows.Select(h => (int)h));
        Assert.Null(layout.GroupAt(new Point(20, 1410))); // Postman, pinned but not running
        Assert.Equal(IntPtr.Zero, layout.WindowAt(new Point(150, 1410)));
    }

    [Fact]
    public void AnAppNotOnTheTaskbarKeepsItsPlaceAmongTheOthers()
    {
        var other = Window(5, @"C:\Apps\Other.exe", "Other");

        var layout = TaskbarLayout.BuildByApp([Code1, Code2, Prompt, Chat, other], Buttons, GroupOf, AppName);

        // Saved after Telegram's window, it stays after it.
        Assert.Null(layout.Problem);
        Assert.Equal([4, 5, 3, 1, 2], layout.WindowOrder!.Select(h => (int)h));
        Assert.Contains("Other.exe", layout.Detail);
    }

    [Fact]
    public void AStoreAppIsFoundByItsPackagesAppId()
    {
        const string outlook = @"C:\Program Files\WindowsApps\Microsoft.OutlookForWindows\olk.exe";
        const string outlookId = "Microsoft.OutlookForWindows_8wekyb3d8bbwe!Microsoft.OutlookforWindows";
        var mail = Window(6, outlook, "Inbox - Mail");
        TaskbarButton[] buttons = [Button("Outlook (new) - 1 running window pinned", 0, outlookId)];

        var layout = TaskbarLayout.BuildByApp([mail], buttons, w => w.ExePath, _ => "Microsoft Outlook",
            w => w.ExePath == outlook ? outlookId : null);

        Assert.Equal([6], layout.Groups.Single().Windows.Select(h => (int)h));
    }

    [Fact]
    public void AnAppIsFoundByItsExesNameOrANameWithTheButtonsInIt()
    {
        const string telegram = @"C:\Apps\Telegram Desktop\Telegram.exe";
        const string studio = @"C:\Program Files\Microsoft Visual Studio\devenv.exe";
        var chat = Window(7, telegram, "Saved Messages – (3473800)");
        var solution = Window(8, studio, "Shop - Microsoft Visual Studio");
        TaskbarButton[] buttons =
        [
            Button("Visual Studio - 1 running window pinned", 0, "VisualStudio.36ac1421"),
            Button("Telegram - 1 running window", 44, "Telegram.TelegramDesktop"),
        ];
        string Name(string exe) => exe == telegram ? "Telegram Desktop" : "Microsoft Visual Studio 2022";

        var layout = TaskbarLayout.BuildByApp([chat, solution], buttons, w => w.ExePath, Name);

        Assert.Null(layout.Detail);
        Assert.Equal([8, 7], layout.WindowOrder!.Select(h => (int)h));
    }

    [Theory]
    [InlineData("vbr-backup - Visual Studio Code - 5 running windows", "vbr-backup - Visual Studio Code")]
    [InlineData("Inbox - Mail - 1 running window", "Inbox - Mail")]
    [InlineData("Notes - 2 running windows draft", "Notes - 2 running windows draft")]
    public void KnowsAThumbnailsWindowTitle(string name, string title)
    {
        Assert.Equal(title, Windows11Taskbar.ThumbnailTitle(name));
    }

    [Fact]
    public void APreviewsThumbnailsAreItsWindowsInTheOrderShown()
    {
        PreviewThumbnail[] thumbnails =
        [
            new("b.cs - Visual Studio Code", new Rectangle(13, 1222, 216, 157)),
            new("a.cs - Visual Studio Code", new Rectangle(229, 1222, 216, 157)),
        ];
        (IntPtr, string)[] windows = [(new IntPtr(1), "a.cs - Visual Studio Code"), (new IntPtr(2), "b.cs - Visual Studio Code")];
        var code = new ButtonGroup(Buttons[0], [new IntPtr(1), new IntPtr(2)]);

        var strip = Windows11Taskbar.PreviewStrip(thumbnails, windows, [code]);

        Assert.Equal([2, 1], strip!.Group.Windows.Select(h => (int)h));
        Assert.Equal(new Rectangle(13, 1222, 432, 157), strip.Bounds);
        Assert.Equal(new IntPtr(1), strip.WindowAt(new Point(300, 1300)));
        Assert.Same(Buttons[0], strip.Group.Button);
    }

    [Fact]
    public void APreviewWithTwoWindowsOfTheSameTitleCantBeDragged()
    {
        PreviewThumbnail[] thumbnails =
        [
            new("New Tab - Brave", new Rectangle(0, 0, 200, 150)),
            new("New Tab - Brave", new Rectangle(200, 0, 200, 150)),
        ];
        (IntPtr, string)[] windows = [(new IntPtr(1), "New Tab - Brave"), (new IntPtr(2), "New Tab - Brave")];

        Assert.Null(Windows11Taskbar.PreviewStrip(thumbnails, windows, []));
    }
}
