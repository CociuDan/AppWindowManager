using System.Drawing.Imaging;

namespace AppWindowManager;

/// <summary>
/// While a thumbnail is dragged: a picture of the preview's thumbnails, taken as the drag starts, laid over them and
/// drawn in the order shown, with the dragged one following the pointer. The taskbar's own preview closes if its
/// buttons change while it's open, so the real buttons are moved only when the thumbnail is let go.
/// <para>
/// The preview itself is hidden as the picture takes its place, and the pointer is on the picture: resting on one of
/// the preview's thumbnails would start Windows' Peek, which fades out every other window, and the preview would
/// close with its animation once the pointer left it. It's opened again, in the new order, after the drop.
/// </para>
/// </summary>
internal sealed class ThumbnailOverlay : Form
{
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private static readonly Color Accent = Color.FromArgb(0x60, 0xCD, 0xFF);

    private Bitmap? _picture;
    private ThumbnailDrag? _drag;
    private int _grabbedAt; // where along the strip the pointer was when the drag started
    private int _pointerAt;

    public ThumbnailOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        _ = Handle;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    private bool Horizontal => _drag!.Strip.Bounds.Width >= _drag.Strip.Bounds.Height;

    /// <summary>Takes the picture of the thumbnails and lays it over them.</summary>
    public void Begin(ThumbnailDrag drag, Point grabbed)
    {
        Rectangle bounds = drag.Strip.Bounds;
        _picture?.Dispose();
        _picture = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(_picture))
        {
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        }

        _drag = drag;
        _grabbedAt = _pointerAt = Along(grabbed);
        NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, bounds.X, bounds.Y, bounds.Width, bounds.Height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        Update(); // drawn before the preview goes, so nothing flickers
        Taskbar.HidePreview();
    }

    /// <summary>The pointer moved: redraws with the thumbnails in the order shown now.</summary>
    public void MoveTo(Point point)
    {
        if (_drag is null)
            return;
        _pointerAt = Along(point);
        Invalidate();
    }

    public void End()
    {
        _drag = null;
        NativeMethods.ShowWindow(Handle, NativeMethods.SW_HIDE);
        _picture?.Dispose();
        _picture = null;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_drag is null || _picture is null)
            return;
        Graphics g = e.Graphics;
        Rectangle strip = _drag.Strip.Bounds;
        IReadOnlyList<IntPtr> original = _drag.Strip.Group.Windows;

        // The preview's own background, from a corner of the picture, under everything.
        using (var background = new SolidBrush(_picture.GetPixel(1, 1)))
        {
            g.FillRectangle(background, ClientRectangle);
        }

        // Each other thumbnail, cut from its place in the picture, drawn in its place now.
        for (var slot = 0; slot < _drag.Live.Count; slot++)
        {
            var window = _drag.Live[slot];
            if (window == _drag.Dragged)
                continue;
            Rectangle from = Local(_drag.Strip.SlotBounds(IndexOf(original, window)), strip);
            Rectangle to = Local(_drag.Strip.SlotBounds(slot), strip);
            g.DrawImage(_picture, to, from, GraphicsUnit.Pixel);
        }

        // The place the dragged one would take, outlined.
        Rectangle place = Local(_drag.DraggedBounds, strip);
        place.Inflate(-6, -6);
        using (var pen = new Pen(Color.FromArgb(160, Accent), 2) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
        {
            g.DrawRectangle(pen, place);
        }

        // The dragged one, following the pointer along the strip, a little see-through.
        Rectangle source = Local(_drag.Strip.SlotBounds(IndexOf(original, _drag.Dragged)), strip);
        Rectangle moving = source;
        var offset = _pointerAt - _grabbedAt;
        if (Horizontal)
            moving.X = Math.Clamp(moving.X + offset, 0, strip.Width - moving.Width);
        else
            moving.Y = Math.Clamp(moving.Y + offset, 0, strip.Height - moving.Height);
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = 0.85f });
        g.DrawImage(_picture, moving, source.X, source.Y, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
        using var border = new Pen(Accent, 2);
        Rectangle edge = moving;
        edge.Inflate(-2, -2);
        g.DrawRectangle(border, edge);
    }

    private int Along(Point point) => Horizontal ? point.X : point.Y;

    private static int IndexOf(IReadOnlyList<IntPtr> list, IntPtr item)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == item)
                return i;
        }

        return -1;
    }

    private static Rectangle Local(Rectangle screen, Rectangle strip) =>
        new(screen.X - strip.X, screen.Y - strip.Y, screen.Width, screen.Height);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _picture?.Dispose();
        base.Dispose(disposing);
    }
}
