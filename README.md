# AppWindowManager

Keeps every app's windows in a fixed order on the Windows taskbar, across app and PC restarts.

When apps reopen, after a restart or one by one during the day, their taskbar buttons appear in whatever order
the windows happened to open, so the order you set (with 7+ Taskbar Tweaker, for example) is lost.
AppWindowManager remembers each window's place, recognises the window when it opens again, and puts its
button back there.

For Windows 10, and in part Windows 11 (see [On Windows 11](#on-windows-11)).

## Which windows keep their place

Most apps open one window when you click their icon, and that's what comes back after a restart. For those, the
app's slot is all there is to remember: the window takes its app's place, whatever its title says now.

Some apps reopen several windows with one click, such as browsers restoring their last session or VS Code reopening
its folders. Their windows keep their places too: each slot remembers its window's title, and a reopened window
takes the slot whose title matches. While those windows load, their titles say "New Tab" or "Visual Studio Code" for
a few seconds, so for 30 seconds after a window opens it's matched again each time its title changes, and its button
moves to the right place once the real title shows.

A window you open while its app already has windows open, such as a new browser window, is a new one: it goes last,
not into the place of one of the app's closed windows. Only if its title turns out to be a closed window's, as when you
bring a closed window back, does it take that window's place. A title every empty window has ("New Tab - Brave", or
just the app's name) doesn't count: a new empty window goes last even where an empty window was closed.

Apps like Word open a window first and the document later: Word's start screen is a window titled just "Word",
which takes one of Word's places until you open a document in it. A window like that, whose title doesn't show which
of its app's places is really its own, moves to the right one when its title changes, however long that takes: when
you open `Budget.docx` from the start screen, it goes to Budget's place.

## After the PC shuts down unexpectedly

The order is saved within a few seconds of every change, and saved so a power cut can't damage it: each save is
forced onto the disk, not just into Windows' cache, before it replaces the last one, and the one before it is kept as
`order.json.bak`. If the power goes mid-save and `order.json` comes back empty or garbled, the app uses the backup.

After the restart the app starts with Windows, before your other apps. Word doesn't reopen documents by itself after a
crash: open Word, and reopen them from its Document Recovery pane, in any order. Each goes back to its place, also
when Word titles it differently, such as `Report [AutoRecovered]` for `Report.docx`: titles are compared by the
document's name, leaving out the app's name, the file extension and Office's bracketed markers.

## How it works

| Part | Language | Job |
|---|---|---|
| `AppWindowManager/` | C# (.NET 10, Windows Forms) | The tray app: watches windows, learns the order from the taskbar, and moves the buttons back. |
| `AppWindowManager.Taskbar/` | C++ | The DLL the app loads into Explorer to move thumbnails while they're dragged. |
| `AppWindowManager.Updater/` | C# (.NET 10 Native AOT, Windows service) | The updater service, which downloads and installs new versions. |
| `AppWindowManager.Installer/` | C# (.NET 10, WPF) | The installer and uninstaller, `AppWindowManager-Setup.exe`. |
| `AppWindowManager.Shared/` | C# | What the app, the updater and the installer share: where things are installed, how the app talks to the updater, and the package. |
| `AppWindowManager.Tests/` | C# (xUnit) | Unit tests. |

- **No window, like 7+ Taskbar Tweaker:** the app has only its notification-area icon. Its menu has:
  - **Put the app icons back in order**, and **Find a window…**, the quick switcher
  - the settings: **Drag to reorder**, **Scroll to switch windows**, **Middle-click to close**, **Keyboard
    shortcuts**, **Don't reorder** and **Start with Windows**, each described below
  - **Check for updates**, **Check for updates automatically** and the version, and **Update to *version*** when one
    is ready (see [Updates](#updates))
  - **Troubleshooting**: **Open log**, which opens the log in the app Windows opens `.log` files with, or Notepad, and
    the other way of moving app icons (see **Moving buttons** below)
  - **Exit**

  The app icons are the taskbar's buttons: one for each open window, or one for an app's windows when Windows combines
  them. The rest of this README calls them buttons.

  Opened again while it runs, it says in a notification that it's running already.
- **Dragging buttons, like 7+ Taskbar Tweaker:** press a window's button on the taskbar and drag it along the
  taskbar; a blue line shows where it will go and the button being dragged is shaded. Let go and it moves there, and
  the order is saved. Right-click while dragging, or let go off the taskbar, to cancel. A click without moving still
  brings the window up or minimises it, and dragging the button up off the taskbar still opens its jump list.
  Pinned apps' buttons can't be dragged this way, and windows go around them. Underneath, a low-level mouse hook on
  its own thread holds a press on a window's button back until it knows whether it's a click or a drag, and passes
  clicks on. To turn dragging off, untick **Drag to reorder** in the menu: the hook and the DLL come off at once.
- **Combined buttons: drag the thumbnails.** When the taskbar combines an app's windows into one button, hover over
  it and drag a thumbnail in the preview that opens: as in 7+ Taskbar Tweaker, the other thumbnails make way as it
  goes, and where it is when you let go is where it stays. Let go off the preview, or right-click, to cancel.
  As in 7+, this is done inside Explorer, by a small DLL (`AppWindowManager.Taskbar.dll`, from the C++ project of the
  same name) the app loads into it with a `WH_GETMESSAGE` hook on the taskbar's thread. As the thumbnail passes
  another, the app asks the DLL to move its window, and the DLL changes the order in the taskbar's own lists: the
  app's windows, its buttons, and the open preview's thumbnails, whose places and live images (DWM thumbnails) stay
  with the slots, and slide to their new places. No button leaves the taskbar, so the preview stays open and nothing
  flickers. The app reads which thumbnail is which window from the DLL too, so it goes by what Explorer shows: as a
  thumbnail is pressed, the DLL says whose windows the open preview shows and in what order, so with two apps that
  have as many windows open, such as Brave and VS Code, dragging one's thumbnails never moves the other's. Should
  the DLL fail to make a move, letting go puts the buttons back in the order shown instead. While dragging, the
  DLL keeps the mouse from the preview, so it doesn't start Windows' Peek. The DLL finds those lists anew each time,
  by following pointers from the taskbar until it reaches the window, rather than from a table of offsets for each
  Windows build, and changes nothing when what it finds doesn't add up; the app logs what it reports then. The DLL is
  set again when Explorer restarts.
  Without the DLL (missing, or not set), the app falls back to a picture of the thumbnails, taken as the drag starts,
  that takes the preview's place and is rearranged as you go; when you let go, only the buttons that need to move are
  taken off and put back, and the app presses the app's button until the preview shows every thumbnail again.
  The preview has no way to say which thumbnail is which window, so the app goes by their order,
  which is the order it last put the app's buttons in: the saved one. A combined button's windows are its app's (by
  the AppUserModelID a window sets, like each Brave profile, or else its exe), told apart from another app with as
  many windows by the name at the end of their titles.
- **Scrolling over a button, like 7+ Taskbar Tweaker:** scroll over a window's button, or a combined one, to bring up
  that app's windows in turn: down for the next in taskbar order, up for the one before. Untick **Scroll to switch
  windows** to turn it off.
- **Middle-clicking a button** closes its window, as **Close window** in its menu does, instead of opening another
  window of the app. A window that asks whether to save still asks. A combined button's middle-click stays Windows'
  own. As the buttons are read every few seconds, a button whose title changed since is left alone rather than risk
  closing the wrong window. Untick **Middle-click to close** to turn it off.
- **Keyboard shortcuts,** listed under **Keyboard shortcuts** in the menu, where **Use keyboard shortcuts** turns them
  all off or on:

  | Shortcut | Does |
  |---|---|
  | Win+Alt+Left / Right | Moves the app icon of the window in front one place, and saves the order, as dragging it would. With the taskbar grouping each app's buttons, the first or last of an app's windows takes the whole app past its neighbour. |
  | Win+Alt+O | Puts the buttons back in order. |
  | Win+Alt+Space | Finds a window: the quick switcher. |
  | Win+Alt+H | Focuses on the app in front, or stops. |

  If another app has taken one of them, the menu says so next to it, and it does nothing here.
- **Finding a window:** **Find a window…**, or Win+Alt+Space, opens a search box over the windows, most recently used
  first, with the one used before the window in front picked, as Alt+Tab does. Type words from a window's title or its
  app's name to narrow the list, move with the arrow keys, and press Enter or click to bring it up; Escape, or clicking
  elsewhere, closes it. Windows on other virtual desktops are listed too, marked, and choosing one switches to it.
- **Focusing on one app:** Win+Alt+H minimises every other app's window on this desktop, leaving the app in front. Press
  it again to bring back the ones still minimised, and the window that was in front comes to the front again.
- **Virtual desktops:** a window on another desktop is still open, and keeps its slot: the order is one for every
  desktop, and each desktop's taskbar shows its own windows in it. Switching to a desktop, or moving a window to it,
  puts that desktop's buttons in order. (A suspended Store app is cloaked too, and has no button, so it's left out.)
- **Which windows:** the ones with a taskbar button: visible, top-level and not tool windows. Store apps are
  recognised by the app inside ApplicationFrameHost. To leave an app's taskbar buttons to Windows, tick it in
  **Don't reorder**, which lists the apps with windows open and any ticked that aren't. Its buttons are then never
  moved, dragged, scrolled over or middle-clicked by this app, and its order isn't learned. Its slots are kept, so
  unticking it puts its windows back where they were.
- **Recognising a window:** each slot remembers the window's app (exe path), window class, title and position. A
  window that opens can only take a free slot of its own app; among those, the same title counts most, then a similar
  title (shared words), the class and the position. An app's window whose title changed still takes that app's free
  slot. Windows nothing matches get a new slot, last, as their button does. While a window is settling (its first 30
  seconds), its remembered slot keeps the title it's matched by; a slot made new for it goes again if it turns out to
  have a remembered one. A window whose title doesn't clearly fit its slot (similar titles share at least half their
  words) isn't confirmed in it: when its title changes, it takes a free slot of its app whose title fits clearly and
  better, and its slot keeps the title it had until then.
- **Opening and closing windows:** the app watches windows appear, get their titles and disappear
  (`SetWinEventHook`). It waits 1.5 s for things to go quiet, so an app restoring several windows is handled once,
  then moves the buttons. A closed window keeps its slot until it opens again; slots not used for 60 days are dropped.
- **Moving buttons:** removes the windows' buttons and adds them back in order (`ITaskbarList`), so no window moves
  or flickers. If the buttons don't move at all on your setup, tick **Troubleshooting**, **App icons don't move: hide
  and show windows instead (flickers)**: it hides and re-shows each window instead, which flickers, and does it
  once straight away to show it.
  It also re-applies the order when Explorer restarts (`TaskbarCreated`).
- **Taskbar grouping:** Windows keeps each app's buttons together, so an order that mixes apps (Notepad, Code,
  Notepad) can't be reached: an app's group goes where its first window is, its other windows follow inside the
  group, and pinned apps keep their places. With grouping turned off (7+ Taskbar Tweaker's *Don't group*), any order
  works.
- **Reading the taskbar:** the app reads the buttons, where they are and their names (MSAA), every few seconds, after
  windows open or close, after it moves buttons, and as a window's button is pressed. Buttons are matched to windows
  by their names, which are the windows' titles. When the buttons were moved some other way (another tool, say), it
  saves their new order, except while it's moving buttons itself and while windows that just opened are settling.
- **Moving only what moved:** the buttons already in place, from the start of the taskbar up to where a button was
  dropped, stay; only the rest are taken off and put back, so a drag doesn't make the whole taskbar blink.
- **Start with Windows:** for each person, in their own Run key, as each person has their own order. The installed
  app turns it on the first time it runs for someone; after that it's theirs to change, in the icon's menu.

Each person's order and settings are kept in `%LocalAppData%\AppWindowManager\order.json`, with the previous save as
`order.json.bak`.

The icon, a white app window in front of a gray one, swapped by a white round arrow over the top and a gray one under the bottom, is drawn in
`AppWindowManager/Assets/AppIcon.svg`; `tools/Make-AppIcon.ps1` has Edge draw it at each size for `AppIcon.ico`, and the installer draws the same shapes in
`Views/AppIconMark.xaml`.

## On Windows 11

Windows 11's taskbar is built differently: it shows one button for each app, and only UI Automation, the
accessibility interface, lists them, by the app's ID. So there:

- **Apps keep their order, not windows.** The app reads the order of the apps' buttons, learns it when you drag them
  with Windows' own dragging, and puts the apps back in it when they open. A pinned app's button stays where it's
  pinned, as Windows keeps those itself. Each app's windows are added back in their saved order, but as the taskbar
  shows one button for all of them, that order only shows in their previews.
- **Scroll to switch windows** works over an app's button.
- **Drag to reorder** drags the thumbnails in an app's preview, to put its windows in order: as the pointer goes onto
  the preview, the app reads its thumbnails through UI Automation, and a press on one starts dragging it, with a
  picture of the thumbnails making way. Let go, and its windows are put in the order shown and saved. The DLL that
  moves the real thumbnails stays out of Explorer, so it's always the picture. A preview with two windows of the same
  title can't be dragged, as they can't be told apart. Windows drags the apps' buttons itself.
- **Middle-click to close** isn't in the menu: there's no window's own button to middle-click.
- The keyboard shortcuts, the quick switcher and focus mode work as on Windows 10.

A button is matched to its app by the app's ID (its own, or its Store package's, as for the new Outlook), or by the
exe a Windows-made ID names (such as `{1AC14E77-…}\cmd.exe`, a file in the System folder), or else by the app's name
on it: the app's name for itself, its exe's name or the end of its windows' titles, and failing those a name with the
button's in it ("Microsoft Visual Studio 2022" for "Visual Studio"). The windows of an app none of these finds keep
their places among the others, and the log names the app.

## Install

Run `AppWindowManager-Setup.exe` from the [latest release](https://github.com/CociuDan/AppWindowManager/releases/latest). It's one file that needs nothing else installed, not even
.NET. Windows asks for administrator permission once, as it opens. Its page asks where to install, with
`C:\Program Files\AppWindowManager` filled in, or the folder it's already in. Picking a folder with **Browse…**
installs into a `AppWindowManager` folder inside it. **Install** shows its progress page while it copies the app,
adds Start menu shortcuts for the app and its uninstaller and an entry in **Installed apps**, and sets up the updater,
then opens the app, without administrator rights. It's installed for everyone on the PC; each person keeps their own order. Running a
newer installer over it replaces it, closing the app first. The installer isn't signed, so SmartScreen may warn:
choose **More info**, then **Run anyway**.

The install folder holds `app`, the app itself, `updater`, the updater service, `Uninstall.exe`, a copy of the
installer, and the hidden `.update` folder, where the updater keeps the latest version's installer. Only
administrators and Windows can change any of it, which the installer makes sure of for a folder other than Program
Files too. A copy of the installer built anywhere but the pipeline or `tools/Build-Setup.ps1` has nothing inside to
install, and says so.

## Updates

Programs in Program Files can only be changed with administrator rights, so a Windows service, **App Window Manager Updater** (`AppWindowManager.Updater`), does it. It starts with Windows and checks the
latest release when it starts and every 4 hours; to change how often, set `CheckEvery`, as hours:minutes:seconds
such as `"04:00:00"` and at least 10 seconds, in `C:\ProgramData\AppWindowManager\updater.json`, which it reads
before each wait. It downloads a new version's installer, the same `AppWindowManager-Setup.exe`, to the hidden
`.update` folder, checks it against the SHA-256 checksum GitHub lists for the release file, and has it unpack the new
app beside the installed one in the background. It writes what it does to `updater.log` beside `updater.json`.

The app asks the updater every minute whether a version is ready. Then a notification says **Update ready**, and the
tray menu gets **Update to *version*** at the top, with **Skip this version** under it. Clicking the notification, or
**Update to *version***, closes the app; the updater swaps the app's folder for the unpacked one, putting the old one
back if that fails, and opens the app again straight away. The installer then replaces the updater itself and records
the new version in the background. If the new app isn't unpacked yet, the installer does it all as it goes, which
takes a few seconds longer. The saved order is kept, and the taskbar buttons stay where they are meanwhile.
**Skip this version** has the updater delete its files and not offer it again by itself, only after **Check for
updates**; a newer version is offered as usual.

In the tray menu, **Check for updates** checks straight away. The menu stays open and the item is greyed out while it works, reading **Checking…**, then **Preparing for install…** while a
new version is downloaded and unpacked; a version the updater started preparing by itself shows the same way when the
menu opens. When the item reads **Check for updates** again, the check is over: a new version shows as **Update
ready**, finding none needs no notification, and only a check that fails gets one. **Check for updates
automatically** turns the updater's own checking off or on, for everyone on the PC, as there's one updater.
An update only installs when someone chooses it. A version that fails to install isn't offered
again until a newer one comes out. If someone else signed in has the app open, the update waits until they close it.
Explorer keeps the app's taskbar DLL loaded for a moment after the app closes; the swap waits for it, and a DLL still
loaded is renamed out of the way and deleted later. The app only asks for the status, a check, or the install or
dismissal of what the updater downloaded and checked itself, and only the installed app can ask for an install or a
change, so nothing can use the updater to run its own files with administrator rights. Builds that weren't
installed, like one run from the code, never ask, and the menu doesn't show the update items.

## Uninstall

From **Installed apps**, or with **Uninstall App Window Manager** in the Start menu. After Windows asks for
permission, its page lists what goes, and **Uninstall** closes the app for everyone and removes:

- the app, the updater service, the downloaded installer, and the updater's settings and log in
  `C:\ProgramData\AppWindowManager`
- its shortcuts and its entry in Installed apps
- for everyone on the PC, including people who aren't signed in: their saved order and log in
  `%LocalAppData%\AppWindowManager`, and their Start with Windows entry

Your apps stay as they are, and their taskbar buttons stay where they are. The uninstaller runs from a temporary
copy, which Windows deletes when it next restarts.

## Troubleshooting

- **Log:** **Troubleshooting**, **Open log** in the menu, or `%LocalAppData%\AppWindowManager\app.log` (what opened, what was recognised,
  each reorder, and each setting changed).
- **Updater log:** `C:\ProgramData\AppWindowManager\updater.log` (each check, download and update, timed to the
  millisecond).
- **A window of an app running as administrator doesn't move:** Windows may not let a normal app touch it; ignore
  that app.

## Development

Needs the .NET SDK version that `global.json` names, exactly (now 10.0.405, from the
[.NET 10 downloads](https://dotnet.microsoft.com/download/dotnet/10.0)), and for the taskbar DLL and publishing the
updater (Native AOT, which needs its linker), Visual Studio with
the "Desktop development with C++" workload. The build pipeline installs the same SDK. It has to be the same, because
the SDK picks the version of packages it adds by itself, which the lock files record.

To move to a newer SDK, change the version in `global.json`, build once, and commit the lock files the build updated.

The solution holds the DLL (`AppWindowManager.Taskbar`, C++) along with the .NET projects. Visual Studio builds it all,
the DLL first, and the app's build copies the DLL next to the app. `dotnet` can't build C++, so on the command line
build the solution with Visual Studio's MSBuild:

```powershell
& "$(& "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -prerelease -find 'MSBuild\**\Bin\amd64\MSBuild.exe')" AppWindowManager.slnx -restore
dotnet run --project AppWindowManager --no-build
```

`dotnet build` still works on each .NET project on its own. An app built without the DLL still runs, and dragging a
thumbnail uses the picture instead.

Explorer keeps the DLL loaded while the app runs, so close the app before building the DLL again.

A build run from the code starts with Windows only if you turn it on, and that entry points at the build.

To make the installer locally, the same way the pipeline does, into `release\AppWindowManager-Setup.exe`:

```powershell
.\tools\Build-Setup.ps1
```

### Packages

NuGet package versions are set once for all the projects, in `Directory.Packages.props`. A package listed there also
sets the version for projects that only get it through another package, so to move such a package to a fixed version,
add a `PackageVersion` line for it.

Two guards, in `Directory.Build.props`:

- **Vulnerability audit:** every restore checks every package, including the ones that come in through other packages,
  against the known vulnerabilities, and a vulnerable package of any severity fails the build.
- **Lock files:** each project's `packages.lock.json` records the exact version and content hash of every package it
  gets. A restore here updates them after a package change; commit them with it. The build pipeline restores in locked
  mode, which fails if anything would resolve differently from what's recorded, or a package doesn't match its hash.

### Tests

```powershell
dotnet test AppWindowManager.Tests
```

The tests cover the logic that doesn't need real windows: recognising windows as slots (`Matching`), keeping and
applying the saved order and matching settling windows again (`Ordering`), matching taskbar buttons to windows and
checking the order (`Taskbar`), and saving and loading (`Store`). Reading the real taskbar, the mouse hook, moving
its buttons and the installer are checked by hand. With `AWM_LIVE=1` set, `LiveProbe` and `LiveMoveProbe` run
against the real taskbar: the first describes the lists the DLL finds for each combined button, changing nothing; the
second opens the first combined button's preview, moves its last window first inside Explorer and back, and saves
screenshots. `LiveDragProbe` drags that preview's thumbnails through the app's own drag code, with made-up mouse input (which the app otherwise ignores), twice in a row, and puts the order back.

### Releases

The **Build** workflow (`.github/workflows/build.yml`) runs only when started by hand: the repository's Actions tab,
"Build", "Run workflow". It builds and tests in Release mode, then:

- picks the version: leave it empty to add 1 to the last `v*` tag (the first is 0.0.1), or enter one, such as 1.0.0,
  to jump to it; later runs count up from there (`.github/scripts/Get-NextVersion.ps1`);
- publishes the app self-contained and the updater as one native exe (Native AOT), and zips them into the installer,
  stamping the version into all three;
- tags the commit, such as `v0.0.3`, and creates a GitHub release with `AppWindowManager-Setup.exe`.

The run's title shows the version it will take, from the `NEXT_VERSION` variable each run saves. That needs a
`VARIABLES_TOKEN` secret: a fine-grained token for this repository with read and write access to Variables only.
Without it the release is still made and the run only warns.

The updater reads releases from this public repository without signing in.
