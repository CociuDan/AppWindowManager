namespace AppWindowManager;

/// <summary>A taskbar button, and the window it's the button of (zero for a pinned app's, or one not recognised).</summary>
internal sealed record LayoutButton(TaskbarButton Button, IntPtr Window)
{
    public bool IsWindow => Window != IntPtr.Zero;
}

/// <summary>Where a dragged button would land: the windows' new order, and the line that shows the spot.</summary>
/// <param name="Order">Every recognised window, in its taskbar order with the dragged one moved.</param>
/// <param name="Marker">The insertion line, in physical screen pixels.</param>
/// <param name="Changes">Whether dropping there changes the order.</param>
internal sealed record DropTarget(IReadOnlyList<IntPtr> Order, Rectangle Marker, bool Changes);

/// <summary>
/// A button the taskbar combined an app's windows into, and those windows in the order of their thumbnails, which is
/// the order the app last put their buttons in.
/// </summary>
internal sealed record ButtonGroup(TaskbarButton Button, IReadOnlyList<IntPtr> Windows);

/// <summary>
/// The preview of a combined button's windows, which opens over it: its thumbnails side by side (or, with too many
/// windows to fit, a list of their titles, one under the other), each taking an equal share of it, or the one
/// <paramref name="Places"/> says: a narrow window's thumbnail is narrower.
/// </summary>
/// <param name="Places">Where each of the group's windows' thumbnails is on the screen, when Explorer said.</param>
internal sealed record ThumbnailStrip(ButtonGroup Group, Rectangle Bounds, IReadOnlyList<Rectangle>? Places = null)
{
    private bool Horizontal => Bounds.Width >= Bounds.Height;
    private int Start => Horizontal ? Bounds.Left : Bounds.Top;
    private double Slot => (Horizontal ? Bounds.Width : Bounds.Height) / (double)Group.Windows.Count;
    /// <summary>Whether a move from <paramref name="origin"/> to <paramref name="point"/> goes mostly along the strip.</summary>
    public bool IsAlong(Point origin, Point point) =>
        Horizontal ? Math.Abs(point.X - origin.X) >= Math.Abs(point.Y - origin.Y) : Math.Abs(point.Y - origin.Y) >= Math.Abs(point.X - origin.X);

    /// <summary>The share of the strip the window's thumbnail takes.</summary>
    public Rectangle BoundsOf(IntPtr window) => SlotBounds(Group.Windows.ToList().IndexOf(window));

    /// <summary>Which thumbnail's place the point is over, or null when it's off the strip.</summary>
    public int? SlotAt(Point point) =>
        Inflated().Contains(point) ? Math.Clamp((int)((Along(point) - Start) / Slot), 0, Group.Windows.Count - 1) : null;

    /// <summary>
    /// Which place among the others the dragged window's thumbnail goes to with the pointer at the point, or null when
    /// it's off the strip: the one that puts its middle nearest the pointer. That goes by the others' sizes, not by
    /// where the thumbnails are now, so it doesn't go back and forth as they make way.
    /// </summary>
    /// <param name="others">The group's other windows, in order.</param>
    public int? PlaceFor(IntPtr dragged, IReadOnlyList<IntPtr> others, Point point)
    {
        if (SlotAt(point) is not { } slot || Places is null)
            return SlotAt(point);
        var gap = (Horizontal ? Places[^1].Right - Places[0].Left : Places[^1].Bottom - Places[0].Top) - Places.Sum(LengthOf);
        var step = Places.Count > 1 ? gap / (double)(Places.Count - 1) : 0;
        var middle = (Horizontal ? Places[0].Left : Places[0].Top) + LengthOf(PlaceOf(dragged)) / 2.0;
        var best = 0;
        var nearest = Math.Abs(Along(point) - middle);
        for (var i = 0; i < others.Count; i++)
        {
            middle += LengthOf(PlaceOf(others[i])) + step;
            var distance = Math.Abs(Along(point) - middle);
            if (distance >= nearest)
                continue;
            nearest = distance;
            best = i + 1;
        }
        return best;
    }

    /// <summary>The place of the thumbnail at the index.</summary>
    public Rectangle SlotBounds(int index)
    {
        var from = Start + (int)Math.Round(index * Slot);
        var to = Start + (int)Math.Round((index + 1) * Slot);
        return Horizontal
            ? new Rectangle(from, Bounds.Top, to - from, Bounds.Height)
            : new Rectangle(Bounds.Left, from, Bounds.Width, to - from);
    }

    /// <summary>The window whose thumbnail is at the point, or zero.</summary>
    public IntPtr WindowAt(Point point)
    {
        if (!Bounds.Contains(point))
            return IntPtr.Zero;
        if (Places is not null)
        {
            // Between two thumbnails, the nearer one's.
            var along = Along(point);
            return Group.Windows.MinBy(w => PlaceOf(w) is var p && Horizontal
                ? Math.Max(p.Left - along, along - p.Right)
                : Math.Max(p.Top - along, along - p.Bottom));
        }
        var index = Math.Clamp((int)((Along(point) - Start) / Slot), 0, Group.Windows.Count - 1);
        return Group.Windows[index];
    }

    private int Along(Point point) => Horizontal ? point.X : point.Y;

    private int LengthOf(Rectangle place) => Horizontal ? place.Width : place.Height;

    private Rectangle PlaceOf(IntPtr window) => Places![Group.Windows.ToList().IndexOf(window)];

    /// <summary>The strip with a little room around it, so letting go just past its edge still counts.</summary>
    private Rectangle Inflated()
    {
        var r = Bounds;
        r.Inflate(24, 24);
        return r;
    }
}

/// <summary>
/// The taskbar's buttons as last read, with the windows they belong to. Immutable, so the mouse hook's thread can use
/// the latest one while a new one is read.
/// </summary>
internal sealed class TaskbarLayout
{
    /// <summary>How thick the insertion line is, in pixels.</summary>
    private const int MarkerThickness = 3;

    private TaskbarLayout(
        IReadOnlyList<LayoutButton> buttons, IReadOnlyList<ButtonGroup> groups, IReadOnlyList<IntPtr> savedOrder,
        string? problem, string? detail, IReadOnlyList<IntPtr>? appOrder = null)
    {
        Buttons = buttons;
        Groups = groups;
        SavedOrder = savedOrder;
        Problem = problem;
        Detail = detail;
        _appOrder = appOrder;
    }

    // On Windows 11, where each button is an app's: the windows app by app in the buttons' order. Null on Windows 10.
    private readonly IReadOnlyList<IntPtr>? _appOrder;

    public static TaskbarLayout Empty { get; } = new([], [], [], null, null);

    /// <summary>No buttons, because the taskbar couldn't be read.</summary>
    public static TaskbarLayout Failed(string detail) => new([], [], [], "could not read the taskbar", detail);

    /// <summary>
    /// The layout with the windows in a new order, the combined buttons' included, as when a thumbnail was dragged
    /// and Explorer already shows them in it: so a drag straight after goes by it, before the taskbar is read again.
    /// </summary>
    public TaskbarLayout WithOrder(IReadOnlyList<IntPtr> order)
    {
        var index = new Dictionary<IntPtr, int>();
        for (var i = 0; i < order.Count; i++)
            index.TryAdd(order[i], i);
        var groups = Groups
            .Select(g => g.Windows.All(index.ContainsKey) ? g with { Windows = g.Windows.OrderBy(h => index[h]).ToList() } : g)
            .ToList();
        return new TaskbarLayout(Buttons, groups, order.ToList(), Problem, Detail, _appOrder);
    }

    /// <summary>The buttons the taskbar combined several windows into, with those windows.</summary>
    public IReadOnlyList<ButtonGroup> Groups { get; }

    /// <summary>Every recognised window, in its saved order.</summary>
    public IReadOnlyList<IntPtr> SavedOrder { get; }

    /// <summary>The buttons in taskbar order: the main taskbar's first, each taskbar's along it.</summary>
    public IReadOnlyList<LayoutButton> Buttons { get; }

    /// <summary>Why some windows' buttons couldn't be told apart (combined buttons), or null.</summary>
    public string? Problem { get; }

    /// <summary>The specifics behind <see cref="Problem"/>, for the log.</summary>
    public string? Detail { get; }

    /// <summary>
    /// Pairs the buttons with the windows: a window's own button by its name, which is the window's title; a combined
    /// button with the windows of its app.
    /// </summary>
    /// <param name="windows">The recognised windows, in their saved order.</param>
    /// <param name="buttons">The taskbar's entries in order, combined buttons' invisible window entries included.</param>
    /// <param name="groupOf">What the taskbar groups a window's button by: its AppUserModelID, or its exe.</param>
    /// <param name="shownOrder">
    /// The order Explorer shows a combined button's windows in, given them in their saved order, or null when it can't
    /// say: from the DLL in Explorer. Without it, they're taken to be in their saved order, as the app puts them.
    /// </param>
    public static TaskbarLayout Build(
        IReadOnlyList<AppWindow> windows, IReadOnlyList<TaskbarButton> buttons, Func<AppWindow, string>? groupOf = null,
        Func<IReadOnlyList<IntPtr>, IReadOnlyList<IntPtr>?>? shownOrder = null)
    {
        groupOf ??= w => w.ExePath;
        var groups = FindGroups(windows, buttons, groupOf);
        if (shownOrder is not null)
        {
            groups = groups.Select(g => shownOrder(g.Windows) is { } shown
                && shown.Count == g.Windows.Count && !shown.Except(g.Windows).Any()
                    ? g with { Windows = shown.ToList() }
                    : g).ToList();
        }

        // A combined button isn't any one window's, and its invisible entries aren't buttons.

        var visible = buttons.Where(b => !b.Hidden && !IsCombined(buttons, b)).ToList();
        var matched = Taskbar.MatchButtonIndexes(
            windows, visible.Select(b => b.Name).ToList(), out var problem, out var detail);
        var paired = visible
            .Select((button, index) => new LayoutButton(button, matched.TryGetValue(index, out var w) ? w.Handle : IntPtr.Zero))
            .ToList();
        return new TaskbarLayout(paired, groups, windows.Select(w => w.Handle).ToList(), problem, detail);
    }

    /// <summary>
    /// The layout of Windows 11's taskbar, where each button is an app's, with all its windows: every button is a
    /// group, even of one window, and none is a single window's, so none can be dragged or middle-clicked by this app.
    /// A button's app is the one whose ID it has (its own, or its Store package's), or the one whose exe its ID names,
    /// or else the one whose name it has (the app's name for itself, its exe's or the end of its windows' titles), or
    /// failing those the only one whose name has the button's in it, or the other way round.
    /// The windows' order is app by app in the buttons' order, each app's windows in their saved order. The windows of
    /// an app none of the buttons was matched to keep their places among the others: each stays after the window it
    /// follows in the saved order.
    /// </summary>
    /// <param name="windows">The recognised windows, in their saved order.</param>
    /// <param name="buttons">The app buttons in taskbar order, from <see cref="Windows11Taskbar.GetButtons"/>.</param>
    /// <param name="groupOf">What the taskbar groups a window's button by: its AppUserModelID, or its exe.</param>
    /// <param name="appName">The app's name for its exe, as <see cref="AppNames.Of"/> gives it.</param>
    /// <param name="packagedAppId">The app ID of the Store app the window is, or null when it's none.</param>
    public static TaskbarLayout BuildByApp(
        IReadOnlyList<AppWindow> windows, IReadOnlyList<TaskbarButton> buttons, Func<AppWindow, string> groupOf,
        Func<string, string> appName, Func<AppWindow, string?>? packagedAppId = null)
    {
        var apps = windows.GroupBy(groupOf, StringComparer.OrdinalIgnoreCase).Select(g => g.ToList()).ToList();
        var appOf = new int?[buttons.Count];
        var taken = new HashSet<int>();

        // By the app's ID, or the exe it names.
        for (var i = 0; i < buttons.Count; i++)
        {
            if (buttons[i].AppId is not { } id || Windows11Taskbar.RunningWindows(buttons[i].Name) == 0)
                continue;
            var exe = Windows11Taskbar.ExePathOf(id);
            var app = Enumerable.Range(0, apps.Count)
                .FirstOrDefault(a => !taken.Contains(a) && IsApp(apps[a], id, exe, groupOf, packagedAppId), -1);
            if (app < 0)
                continue;
            appOf[i] = app;
            taken.Add(app);
        }

        // The rest by name: first the same name, then a name with the button's in it, or in the button's.
        MatchByName(buttons, apps, appOf, taken, (app, name) => IsNamed(app, name, appName));
        MatchByName(buttons, apps, appOf, taken, (app, name) => IsNamedWithin(app, name, appName));

        var groups = new List<ButtonGroup>();
        var order = new List<IntPtr>();
        for (var i = 0; i < buttons.Count; i++)
        {
            if (appOf[i] is not { } app)
                continue;
            var handles = apps[app].Select(w => w.Handle).ToList();
            groups.Add(new ButtonGroup(buttons[i], handles));
            order.AddRange(handles);
        }

        // The windows of apps not found stay after the window they follow in the saved order, or first.
        var placed = order.ToHashSet();
        for (var w = 0; w < windows.Count; w++)
        {
            if (placed.Contains(windows[w].Handle))
                continue;
            order.Insert(w == 0 ? 0 : order.IndexOf(windows[w - 1].Handle) + 1, windows[w].Handle);
            placed.Add(windows[w].Handle);
        }

        var missing = apps.Where((_, a) => !taken.Contains(a)).ToList();
        var problem = groups.Count == 0 && windows.Count > 0 ? "no app's button was found on the taskbar" : null;
        var detail = missing.Count == 0
            ? null
            : $"apps not found on the taskbar, which keep their places among the others: " +
              $"{string.Join(", ", missing.Select(a => Path.GetFileName(a[0].ExePath)))}; " +
              $"buttons: {string.Join(" | ", buttons.Select(b => b.Name))}";
        var paired = buttons.Select(b => new LayoutButton(b, IntPtr.Zero)).ToList();
        return new TaskbarLayout(paired, groups, windows.Select(w => w.Handle).ToList(), problem, detail, order);
    }

    /// <summary>
    /// The combined buttons whose thumbnails Explorer shows in another order than the saved one, each with the windows
    /// to take off and put back, one after another, to set that right.
    /// </summary>
    public List<(ButtonGroup Group, List<IntPtr> Readd)> Misplaced() =>
        Groups.Select(g => (g, Taskbar.ToReadd(g.Windows, SavedOrder.Where(g.Windows.Contains).ToList())))
            .Where(p => p.Item2.Count > 0)
            .ToList();

    /// <summary>The combined button at the point, or null.</summary>
    public ButtonGroup? GroupAt(Point point) => Groups.FirstOrDefault(g => g.Button.Bounds.Contains(point));

    /// <summary>
    /// The thumbnail preview open at <paramref name="bounds"/>: of the combined button the pointer was last over
    /// (<paramref name="hovered"/>, by name, as the layout may have been read again since), or else of the one nearest to
    /// it along the taskbar. Null when it's no combined button the windows of which are known.
    /// </summary>
    public ThumbnailStrip? Strip(Rectangle bounds, ButtonGroup? hovered = null)
    {
        var group = hovered is null ? null
            : Groups.FirstOrDefault(g => g.Button.Name == hovered.Button.Name && g.Button.Bar == hovered.Button.Bar);
        group ??= Groups.OrderBy(g => Distance(g.Button, bounds)).FirstOrDefault();
        if (group is null || Distance(group.Button, bounds) > Math.Max(bounds.Width, bounds.Height))
            return null;
        return new ThumbnailStrip(group, bounds);
    }

    /// <summary>The window whose button is at the point, or zero (a pinned app's button, or not a button).</summary>
    public IntPtr WindowAt(Point point) =>
        Buttons.FirstOrDefault(b => b.IsWindow && b.Button.Bounds.Contains(point))?.Window ?? IntPtr.Zero;

    /// <summary>
    /// Where the window's button would land if dropped at the point: before the first of its taskbar's window buttons
    /// whose middle is past the point, or after the last. Null when the point is off that taskbar or the window has no
    /// button. Pinned apps' buttons stay where they are, so they're stepped over.
    /// </summary>
    public DropTarget? Drop(IntPtr dragged, Point point)
    {
        var source = Buttons.FirstOrDefault(b => b.Window == dragged && b.IsWindow);
        if (source is null)
            return null;
        var from = source.Button;
        var horizontal = from.Horizontal;

        var bar = Buttons.Where(b => b.Button.Bar == from.Bar).ToList();
        if (!IsOnBar(bar, point, horizontal))
            return null;

        var along = horizontal ? point.X : point.Y;
        var others = bar.Where(b => b.IsWindow && b.Window != dragged).ToList();
        var before = others.FirstOrDefault(b => Middle(b.Button) > along);

        var original = WindowsInOrder();
        var order = original.Where(h => h != dragged).ToList();
        Rectangle marker;
        if (before is not null)
        {
            order.Insert(order.IndexOf(before.Window), dragged);
            marker = Line(before.Button, leading: true);
        }
        else if (others.Count > 0)
        {
            var last = others[^1];
            order.Insert(order.IndexOf(last.Window) + 1, dragged);
            marker = Line(last.Button, leading: false);
        }
        else
            return new DropTarget(original, Line(from, leading: true), Changes: false);

        return new DropTarget(order, marker, Changes: !order.SequenceEqual(original));
    }

    /// <summary>Whether the button stands for more than one window: some of the invisible entries next to it share its name.</summary>
    private static bool IsCombined(IReadOnlyList<TaskbarButton> buttons, TaskbarButton button) =>
        HiddenRun(buttons, buttons.ToList().IndexOf(button)) >= 2;

    /// <summary>How many invisible entries with the button's name are right next to it, before or after.</summary>
    private static int HiddenRun(IReadOnlyList<TaskbarButton> buttons, int at)
    {
        var button = buttons[at];
        var count = 0;
        for (var i = at - 1; i >= 0 && buttons[i].Hidden && buttons[i].Name == button.Name && buttons[i].Bar == button.Bar; i--)
            count++;
        for (var i = at + 1; i < buttons.Count && buttons[i].Hidden && buttons[i].Name == button.Name && buttons[i].Bar == button.Bar; i++)
            count++;
        return count;
    }

    /// <summary>
    /// The combined buttons, each with its app's windows. A combined button's name is its app's ("Brave - 3 running
    /// windows"), not a window's, so its windows are the app's that number of windows; when two apps have as many, the
    /// one whose name (the end of its windows' titles, like "Visual Studio Code") is in the button's. An app whose
    /// windows' titles all name it is never taken for a button that names another, even as the only one with that many
    /// windows: a Brave window not known yet would otherwise give Brave's button VS Code's 3 windows.
    /// </summary>
    private static List<ButtonGroup> FindGroups(
        IReadOnlyList<AppWindow> windows, IReadOnlyList<TaskbarButton> buttons, Func<AppWindow, string> groupOf)
    {
        var apps = windows.GroupBy(groupOf, StringComparer.OrdinalIgnoreCase).Select(g => g.ToList()).ToList();
        var taken = new HashSet<int>();
        var groups = new List<ButtonGroup>();
        for (var i = 0; i < buttons.Count; i++)
        {
            if (buttons[i].Hidden)
                continue;
            var count = HiddenRun(buttons, i);
            if (count < 2)
                continue;

            var candidates = Enumerable.Range(0, apps.Count).Where(a => !taken.Contains(a) && apps[a].Count == count
                && (NameOf(apps[a]) is not { } name || buttons[i].Name.Contains(name, StringComparison.OrdinalIgnoreCase)
                    || !apps[a].All(w => w.Title.EndsWith(" - " + name, StringComparison.Ordinal)))).ToList();
            if (candidates.Count > 1)
            {
                var named = candidates.Where(a => NameOf(apps[a]) is { } name && buttons[i].Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (named.Count == 1)
                    candidates = named;
            }
            if (candidates.Count != 1)
                continue;

            taken.Add(candidates[0]);
            groups.Add(new ButtonGroup(buttons[i], apps[candidates[0]].Select(w => w.Handle).ToList()));
        }
        return groups;
    }

    /// <summary>The windows in taskbar order, or null when some can't be told apart (<see cref="Problem"/>).</summary>
    public IReadOnlyList<IntPtr>? WindowOrder => Problem is null ? _appOrder ?? WindowsInOrder() : null;

    /// <summary>The app's name as its windows' titles end (" - Visual Studio Code"), or null.</summary>
    private static string? NameOf(List<AppWindow> windows)
    {
        var title = windows[0].Title;
        var dash = title.LastIndexOf(" - ", StringComparison.Ordinal);
        return dash >= 0 ? title[(dash + 3)..].Trim() : null;
    }

    /// <summary>
    /// Whether the windows are the app the ID is: they're grouped by it, their Store package's app has it, or they're
    /// of the exe it names.
    /// </summary>
    private static bool IsApp(
        List<AppWindow> app, string id, string? exe, Func<AppWindow, string> groupOf, Func<AppWindow, string?>? packagedAppId) =>
        string.Equals(groupOf(app[0]), id, StringComparison.OrdinalIgnoreCase)
        || packagedAppId?.Invoke(app[0]) is { } packaged && string.Equals(packaged, id, StringComparison.OrdinalIgnoreCase)
        || exe is not null && string.Equals(app[0].ExePath, exe, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gives each running app's button not matched yet the one app not taken that <paramref name="named"/> says goes by
    /// its name; of several, the one with as many windows as the button says, if that's one.
    /// </summary>
    private static void MatchByName(
        IReadOnlyList<TaskbarButton> buttons, List<List<AppWindow>> apps, int?[] appOf, HashSet<int> taken,
        Func<List<AppWindow>, string, bool> named)
    {
        for (var i = 0; i < buttons.Count; i++)
        {
            var running = Windows11Taskbar.RunningWindows(buttons[i].Name);
            if (appOf[i] is not null || running == 0)
                continue;
            var name = Windows11Taskbar.AppName(buttons[i].Name);
            var candidates = Enumerable.Range(0, apps.Count).Where(a => !taken.Contains(a) && named(apps[a], name)).ToList();
            if (candidates.Count > 1)
                candidates = candidates.Where(a => apps[a].Count == running).ToList();
            if (candidates.Count != 1)
                continue;
            appOf[i] = candidates[0];
            taken.Add(candidates[0]);
        }
    }

    /// <summary>
    /// Whether the windows' app goes by the name: its own name for itself, its exe's name ("Telegram"), or the end of
    /// its windows' titles.
    /// </summary>
    private static bool IsNamed(List<AppWindow> app, string name, Func<string, string> appName) =>
        string.Equals(appName(app[0].ExePath), name, StringComparison.CurrentCultureIgnoreCase)
        || string.Equals(Path.GetFileNameWithoutExtension(app[0].ExePath), name, StringComparison.CurrentCultureIgnoreCase)
        || app.All(w => w.Title == name || w.Title.EndsWith(" - " + name, StringComparison.Ordinal));

    /// <summary>
    /// Whether the app's name for itself has the name's words in it, or is in the name ("Microsoft Visual Studio 2022"
    /// and "Visual Studio"), or the end of every one of its windows' titles has the name in it.
    /// </summary>
    private static bool IsNamedWithin(List<AppWindow> app, string name, Func<string, string> appName)
    {
        var own = appName(app[0].ExePath);
        return HasWords(own, name) || HasWords(name, own)
            || app.All(w => w.Title.LastIndexOf(" - ", StringComparison.Ordinal) is var dash && dash >= 0
                && HasWords(w.Title[(dash + 3)..], name));
    }

    /// <summary>Whether <paramref name="text"/> has <paramref name="words"/> in it as whole words, whatever their case.</summary>
    private static bool HasWords(string text, string words) =>
        words.Trim().Length > 0
        && $" {text.Trim()} ".Contains($" {words.Trim()} ", StringComparison.CurrentCultureIgnoreCase);

    private static double Distance(TaskbarButton button, Rectangle bounds)
    {
        var a = new Point(button.Bounds.Left + button.Bounds.Width / 2, button.Bounds.Top + button.Bounds.Height / 2);
        var b = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        return button.Horizontal ? Math.Abs(a.X - b.X) : Math.Abs(a.Y - b.Y);
    }

    private List<IntPtr> WindowsInOrder() => Buttons.Where(b => b.IsWindow).Select(b => b.Window).ToList();

    /// <summary>Whether the point is over the taskbar's row of buttons, give or take one button's thickness.</summary>
    private static bool IsOnBar(List<LayoutButton> bar, Point point, bool horizontal)
    {
        if (bar.Count == 0)
            return false;
        var near = horizontal ? bar.Min(b => b.Button.Bounds.Top) : bar.Min(b => b.Button.Bounds.Left);
        var far = horizontal ? bar.Max(b => b.Button.Bounds.Bottom) : bar.Max(b => b.Button.Bounds.Right);
        var slack = far - near;
        var across = horizontal ? point.Y : point.X;
        return across >= near - slack && across <= far + slack;
    }

    private static int Middle(TaskbarButton button) =>
        button.Horizontal ? button.Bounds.Left + button.Bounds.Width / 2 : button.Bounds.Top + button.Bounds.Height / 2;

    /// <summary>A line along the button's leading or trailing edge, centred on it.</summary>
    private static Rectangle Line(TaskbarButton button, bool leading)
    {
        var b = button.Bounds;
        var half = MarkerThickness / 2;
        return button.Horizontal
            ? new Rectangle((leading ? b.Left : b.Right) - half, b.Top, MarkerThickness, b.Height)
            : new Rectangle(b.Left, (leading ? b.Top : b.Bottom) - half, b.Width, MarkerThickness);
    }
}

/// <summary>
/// A thumbnail being dragged in a combined button's preview, as in 7+ Taskbar Tweaker: the thumbnails make way as it
/// goes. The taskbar can't be changed while the preview is open (it closes), so this is only the order shown; the
/// buttons are moved once, when it's let go.
/// </summary>
internal sealed class ThumbnailDrag(ThumbnailStrip strip, IntPtr dragged)
{
    private List<IntPtr> _live = strip.Group.Windows.ToList();

    public ThumbnailStrip Strip { get; } = strip;
    public IntPtr Dragged { get; } = dragged;

    /// <summary>The group's windows in the order shown now.</summary>
    public IReadOnlyList<IntPtr> Live => _live;

    /// <summary>Whether the order shown differs from the taskbar's.</summary>
    public bool Changed => !_live.SequenceEqual(Strip.Group.Windows);

    /// <summary>The window after the dragged one now, or zero when it's last.</summary>
    public IntPtr LiveNext => After(_live);

    /// <summary>The window that was after the dragged one when the drag began, or zero when it was last.</summary>
    public IntPtr OriginalNext => After(Strip.Group.Windows);

    /// <summary>The pointer moved: over another thumbnail's place, the dragged one goes there. Whether anything moved.</summary>
    public bool MoveTo(Point point)
    {
        var order = _live.Where(h => h != Dragged).ToList();
        if (Strip.PlaceFor(Dragged, order, point) is not { } slot)
            return false;
        order.Insert(Math.Clamp(slot, 0, order.Count), Dragged);
        if (order.SequenceEqual(_live))
            return false;
        _live = order;
        return true;
    }

    /// <summary>The place the dragged thumbnail would take now.</summary>
    public Rectangle DraggedBounds => Strip.SlotBounds(_live.IndexOf(Dragged));

    /// <summary>The buttons to put back, one after another, to put the taskbar in the order shown.</summary>
    public List<IntPtr> ToReadd() => Taskbar.ToReadd(Strip.Group.Windows, _live);

    /// <summary>Every window in its saved order, with the group's windows, in their places, in their new order.</summary>
    public List<IntPtr> FullOrder(IReadOnlyList<IntPtr> savedOrder)
    {
        var members = new HashSet<IntPtr>(_live);
        var next = 0;
        return savedOrder.Select(h => members.Contains(h) && next < _live.Count ? _live[next++] : h).ToList();
    }

    private IntPtr After(IReadOnlyList<IntPtr> order)
    {
        for (var i = 0; i < order.Count - 1; i++)
        {
            if (order[i] == Dragged)
                return order[i + 1];
        }

        return IntPtr.Zero;
    }
}