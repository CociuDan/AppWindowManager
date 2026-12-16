namespace AppWindowManager;

/// <summary>
/// A search box over the windows: type part of a window's title or its app's name and press Enter to bring it up, as
/// a faster Alt+Tab when many windows are open. Lists the windows most recently used first, those on other virtual
/// desktops too. Closes on Escape or when it loses the focus. Runs on the UI thread.
/// </summary>
internal sealed class WindowSwitcher : Form
{
    private const int VisibleRows = 10;
    private const int Width96 = 680;

    private readonly TextBox _search;
    private readonly ListBox _list;
    private List<Choice> _all = [];

    public WindowSwitcher()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        BackColor = SystemColors.ActiveBorder; // the 1-pixel border around the box
        Padding = new Padding(1);
        Text = "Find a window";

        _search = new TextBox
        {
            Dock = DockStyle.Top,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 12f),
            PlaceholderText = "Type part of a window's title or its app's name",
        };
        _search.TextChanged += (_, _) => Filter();
        _search.KeyDown += OnSearchKey;

        _list = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed,
            Font = new Font("Segoe UI", 10f),
            IntegralHeight = false,
        };
        _list.DrawItem += DrawChoice;
        _list.MouseClick += (_, e) => Choose(_list.IndexFromPoint(e.Location));
        _list.MouseMove += (_, e) =>
        {
            var index = _list.IndexFromPoint(e.Location);
            if (index >= 0 && index != _list.SelectedIndex)
                _list.SelectedIndex = index;
        };

        Controls.Add(_list);
        Controls.Add(_search);
        Deactivate += (_, _) => Hide();
        DpiChanged += (_, _) => Fit();
    }

    /// <summary>
    /// Whether every word of the query is in the window's title or its app's name, whatever their case. An empty query
    /// matches every window.
    /// </summary>
    public static bool Matches(string query, string title, string app) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(word => title.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                         || app.Contains(word, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>
    /// Lists the open windows afresh and shows the box on the screen the pointer is on, with the window used before
    /// the one in front picked, as Alt+Tab does.
    /// </summary>
    public void Open()
    {
        ReleaseChoices();
        _all = AppWindows.Enumerate(otherDesktops: true)
            .Select(w => new Choice(w.Handle, w.Title, AppNames.Of(w.ExePath), w.Elsewhere, WindowIcons.Of(w.Handle, w.ExePath)))
            .ToList();

        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = area.Location; // so it's shown on that screen, at its scale, before it's fitted to it
        _search.Text = "";
        Filter();
        Show();
        Fit();
        Activate();
        _search.Focus();
    }

    /// <summary>Lets the windows and their icons go once it's closed: they're listed afresh each time it opens.</summary>
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible)
            return;
        _list.Items.Clear();
        ReleaseChoices();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int CS_DROPSHADOW = 0x00020000;
            var cp = base.CreateParams;
            cp.ClassStyle |= CS_DROPSHADOW;
            return cp;
        }
    }

    /// <summary>Lists the windows the query matches; with no query, picks the second, the one used before this.</summary>
    private void Filter()
    {
        var query = _search.Text;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var choice in _all.Where(c => Matches(query, c.Title, c.App)))
            _list.Items.Add(choice);
        if (_list.Items.Count == 0)
            _list.Items.Add(Choice.None);
        _list.SelectedIndex = query.Length == 0 && _list.Items.Count > 1 ? 1 : 0;
        _list.EndUpdate();
        if (Visible)
            Fit();
    }

    /// <summary>Sizes the box to its screen's scale and as many rows as it shows, centred near the screen's top.</summary>
    private void Fit()
    {
        var area = Screen.FromPoint(Location).WorkingArea;
        _list.ItemHeight = _list.Font.Height + LogicalToDeviceUnits(12);
        var rows = Math.Clamp(_list.Items.Count, 1, VisibleRows);
        var width = Math.Min(LogicalToDeviceUnits(Width96), area.Width * 4 / 5);
        var height = Padding.Vertical + _search.Height + rows * _list.ItemHeight;
        SetBounds(area.Left + (area.Width - width) / 2, area.Top + area.Height / 5, width, height);
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        var count = _list.Items.Count;
        var at = _list.SelectedIndex;
        switch (e.KeyCode)
        {
            case Keys.Down:
                _list.SelectedIndex = (at + 1) % count;
                break;
            case Keys.Up:
                _list.SelectedIndex = (at - 1 + count) % count;
                break;
            case Keys.PageDown:
                _list.SelectedIndex = Math.Min(at + VisibleRows, count - 1);
                break;
            case Keys.PageUp:
                _list.SelectedIndex = Math.Max(at - VisibleRows, 0);
                break;
            case Keys.Enter:
                Choose(at);
                break;
            case Keys.Escape:
                Hide();
                break;
            default:
                return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    /// <summary>Brings up the window at the row, switching to its virtual desktop if it's on another.</summary>
    private void Choose(int index)
    {
        if (index < 0 || index >= _list.Items.Count || _list.Items[index] is not Choice { Handle: var handle }
            || handle == IntPtr.Zero)
            return;
        Hide();
        if (NativeMethods.IsWindow(handle))
            NativeMethods.SwitchToThisWindow(handle, true);
    }

    private void ReleaseChoices()
    {
        foreach (var choice in _all)
            choice.Icon?.Dispose();
        _all = [];
    }

    private void DrawChoice(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || _list.Items[e.Index] is not Choice choice)
            return;
        var selected = (e.State & DrawItemState.Selected) != 0 && choice.Handle != IntPtr.Zero;
        using (var background = new SolidBrush(selected ? SystemColors.Highlight : SystemColors.Window))
            e.Graphics.FillRectangle(background, e.Bounds);

        var gap = LogicalToDeviceUnits(8);
        var iconSize = LogicalToDeviceUnits(16);
        var left = e.Bounds.Left + gap;
        if (choice.Icon is { } icon)
            e.Graphics.DrawImage(icon, left, e.Bounds.Top + (e.Bounds.Height - iconSize) / 2, iconSize, iconSize);
        left += iconSize + gap;

        var text = selected ? SystemColors.HighlightText : SystemColors.WindowText;
        var dim = selected ? SystemColors.HighlightText : SystemColors.GrayText;
        var app = choice.Elsewhere ? $"{choice.App} · other desktop" : choice.App;
        var appWidth = Math.Min(TextRenderer.MeasureText(app, e.Font).Width, e.Bounds.Width / 3);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        var titleBounds = Rectangle.FromLTRB(left, e.Bounds.Top, e.Bounds.Right - appWidth - 2 * gap, e.Bounds.Bottom);
        var appBounds = Rectangle.FromLTRB(e.Bounds.Right - appWidth - gap, e.Bounds.Top, e.Bounds.Right - gap, e.Bounds.Bottom);
        TextRenderer.DrawText(e.Graphics, choice.Title, e.Font, titleBounds, choice.Handle == IntPtr.Zero ? dim : text, flags);
        TextRenderer.DrawText(e.Graphics, app, e.Font, appBounds, dim, flags | TextFormatFlags.Right);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ReleaseChoices();
            _search.Font.Dispose();
            _list.Font.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>A window to choose, or <see cref="None"/>, the row saying nothing matches.</summary>
    private sealed record Choice(IntPtr Handle, string Title, string App, bool Elsewhere, Bitmap? Icon)
    {
        public static Choice None { get; } = new(IntPtr.Zero, "No window matches", "", false, null);

        public override string ToString() => Title;
    }
}
