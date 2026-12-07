using System.Drawing.Drawing2D;

namespace ScanJet.App;

/// <summary>
/// Shows the scanner glass (with an optional full-glass preview image) and lets the user drag a scan area.
/// Selection is in scanner device units (1/300 inch).
/// </summary>
internal sealed class PreviewBox : Control
{
    public const int GlassWidth = 2550;   // 8.5 in
    public const int GlassHeight = 3508;  // 11.69 in
    private const int MinSelection = 30;  // 0.1 in

    private Image? _image;
    private Rectangle? _selection;
    private Point? _dragStart;

    public event EventHandler? SelectionChanged;

    public PreviewBox()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = SystemColors.AppWorkspace;
        Cursor = Cursors.Cross;
    }

    /// <summary>A preview covering the whole glass.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Image? Image
    {
        get => _image;
        set { _image = value; Invalidate(); }
    }

    /// <summary>Selected area in device units, or null for the whole glass.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Rectangle? Selection
    {
        get => _selection;
        set
        {
            _selection = value;
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private RectangleF GlassRect
    {
        get
        {
            const float margin = 12;
            float availW = Math.Max(1, ClientSize.Width - 2 * margin);
            float availH = Math.Max(1, ClientSize.Height - 2 * margin);
            float scale = Math.Min(availW / GlassWidth, availH / GlassHeight);
            float w = GlassWidth * scale, h = GlassHeight * scale;
            return new RectangleF((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
        }
    }

    private Point ToDevice(Point p)
    {
        var g = GlassRect;
        int x = (int)Math.Round((p.X - g.X) / g.Width * GlassWidth);
        int y = (int)Math.Round((p.Y - g.Y) / g.Height * GlassHeight);
        return new Point(Math.Clamp(x, 0, GlassWidth), Math.Clamp(y, 0, GlassHeight));
    }

    private RectangleF ToScreen(Rectangle r)
    {
        var g = GlassRect;
        float sx = g.Width / GlassWidth, sy = g.Height / GlassHeight;
        return new RectangleF(g.X + r.X * sx, g.Y + r.Y * sy, r.Width * sx, r.Height * sy);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _dragStart = ToDevice(e.Location);
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragStart is not Point start) return;
        var p = ToDevice(e.Location);
        _selection = Rectangle.FromLTRB(Math.Min(start.X, p.X), Math.Min(start.Y, p.Y), Math.Max(start.X, p.X), Math.Max(start.Y, p.Y));
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragStart is null) return;
        _dragStart = null;
        Capture = false;
        if (_selection is Rectangle r && (r.Width < MinSelection || r.Height < MinSelection))
            _selection = null; // a click clears the selection
        Selection = _selection;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        var glass = GlassRect;

        if (_image is not null)
        {
            using (var fill = new SolidBrush(Color.FromArgb(235, 235, 235)))
                g.FillRectangle(fill, glass);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            // Draw at true physical size: a Color preview stops a little short of the glass end.
            float wUnits = _image.Width / _image.HorizontalResolution * 300f;
            float hUnits = _image.Height / _image.VerticalResolution * 300f;
            g.DrawImage(_image, glass.X, glass.Y, glass.Width * wUnits / GlassWidth, glass.Height * hUnits / GlassHeight);
        }
        else
        {
            using var fill = new SolidBrush(Color.FromArgb(235, 235, 235));
            g.FillRectangle(fill, glass);
            TextRenderer.DrawText(g, "Click Preview to see what's on the glass,\nthen drag to choose the area to scan.",
                Font, Rectangle.Round(glass), SystemColors.GrayText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
        g.DrawRectangle(Pens.DimGray, glass.X, glass.Y, glass.Width, glass.Height);

        if (_selection is Rectangle sel)
        {
            var s = ToScreen(sel);
            using (var dim = new Region(glass))
            using (var shade = new SolidBrush(Color.FromArgb(110, 0, 0, 0)))
            {
                dim.Exclude(s);
                g.FillRegion(shade, dim);
            }
            using var pen = new Pen(Color.DeepSkyBlue, 2) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(pen, s.X, s.Y, s.Width, s.Height);
        }
    }
}
