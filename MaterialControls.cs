using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace TicketTimer;

public enum ButtonKind { Filled, Tonal, Outlined, Text }

/// <summary>A pill-shaped Material 3 button (filled, tonal, outlined or text).</summary>
public class RoundButton : Button
{
    bool hover, pressed;
    ButtonKind kind = ButtonKind.Filled;

    [DefaultValue(ButtonKind.Filled)]
    public ButtonKind Kind { get => kind; set { kind = value; Invalidate(); } }

    public RoundButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        Cursor = Cursors.Hand;
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Text, Font);
        return new Size(text.Width + 32, Math.Max(36, text.Height + 16));
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        var g = e.Graphics;
        var behind = Parent?.BackColor ?? p.Background;
        g.Clear(behind);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var (fill, fore, border) = kind switch
        {
            ButtonKind.Filled => (p.Primary, p.OnPrimary, Color.Empty),
            ButtonKind.Tonal => (p.SecondaryContainer, p.OnSecondaryContainer, Color.Empty),
            ButtonKind.Outlined => (behind, p.Primary, p.Outline),
            _ => (behind, p.Primary, Color.Empty)
        };

        if (!Enabled)
        {
            fore = Theme.Blend(p.OnSurface, behind, 0.38);
            if (kind is ButtonKind.Filled or ButtonKind.Tonal) fill = Theme.Blend(p.OnSurface, behind, 0.12);
            if (kind == ButtonKind.Outlined) border = Theme.Blend(p.OnSurface, behind, 0.12);
        }
        else if (pressed) fill = Theme.Blend(fore, fill, 0.14);
        else if (hover) fill = Theme.Blend(fore, fill, 0.08);

        var rect = new RectangleF(1, 1, Width - 2.5f, Height - 2.5f);
        using (var path = Theme.RoundedRect(rect, rect.Height / 2))
        {
            using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
            if (border != Color.Empty)
                using (var pen = new Pen(border)) g.DrawPath(pen, path);
            if (Focused && ShowFocusCues)
                using (var pen = new Pen(p.Primary, 2)) g.DrawPath(pen, path);
        }

        TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore, fill,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.HidePrefix | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>A Material outlined text field: rounded border with the label sitting in a notch on top.</summary>
public class OutlinedField : Panel
{
    readonly Control inner;
    readonly string label;
    Font labelFont;
    int labelHeight;
    bool error;

    [DefaultValue(false)]
    public bool Error { get => error; set { if (error != value) { error = value; Invalidate(); } } }

    public OutlinedField(string label, Control inner)
    {
        this.label = label;
        this.inner = inner;
        DoubleBuffered = true;
        ResizeRedraw = true;
        if (inner is TextBox box) box.BorderStyle = BorderStyle.None;
        inner.Dock = DockStyle.Fill;
        inner.GotFocus += (_, _) => Invalidate();
        inner.LostFocus += (_, _) => Invalidate();
        Controls.Add(inner);
        Click += (_, _) => inner.Focus();
        labelFont = new Font(Font.FontFamily, Font.Size * 0.8f);
        UpdateMetrics();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        labelFont.Dispose();
        labelFont = new Font(Font.FontFamily, Font.Size * 0.8f);
        UpdateMetrics();
    }

    void UpdateMetrics()
    {
        labelHeight = TextRenderer.MeasureText("Ag", labelFont).Height;
        Padding = new Padding(14, labelHeight / 2 + 10, 14, 10);
        Height = Padding.Vertical + inner.PreferredSize.Height;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var focused = inner.ContainsFocus;
        var color = error ? p.Error : focused ? p.Primary : p.Outline;
        var width = focused || error ? 2f : 1f;
        var top = labelHeight / 2f;
        var rect = new RectangleF(width / 2, top, Width - width - 0.5f, Height - top - width / 2 - 0.5f);
        using (var path = Theme.RoundedRect(rect, 6))
        using (var pen = new Pen(color, width))
            g.DrawPath(pen, path);

        var text = TextRenderer.MeasureText(label, labelFont);
        var notch = new Rectangle(10, 0, text.Width + 4, labelHeight);
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, notch);
        TextRenderer.DrawText(g, label, labelFont, notch, focused || error ? color : p.Muted, BackColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) labelFont.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>A rounded "surface" card that frames its child.</summary>
public class Card : Panel
{
    public Card()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        Padding = new Padding(6);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 12);
        using (var brush = new SolidBrush(p.Surface)) g.FillPath(brush, path);
        using (var pen = new Pen(p.OutlineVariant)) g.DrawPath(pen, path);
    }
}

/// <summary>A small card showing one total: a title, the time, and the money.</summary>
public class StatChip : Control
{
    string title = "", value = "", detail = "";
    Font? valueFont, titleFont;

    public StatChip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    [DefaultValue("")] public string Title { get => title; set { if (title != value) { title = value; Invalidate(); } } }
    [DefaultValue("")] public string Value { get => value; set { if (this.value != value) { this.value = value; Invalidate(); } } }
    [DefaultValue("")] public string Detail { get => detail; set { if (detail != value) { detail = value; Invalidate(); } } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? p.Background);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10))
        {
            using (var brush = new SolidBrush(p.SurfaceVariant)) g.FillPath(brush, path);
        }
        titleFont ??= new Font(Font.FontFamily, Font.Size * 0.8f);
        valueFont ??= new Font("Segoe UI Semibold", Font.Size);
        var pad = 10;
        var titleH = titleFont.Height;
        TextRenderer.DrawText(g, title, titleFont, new Rectangle(pad, 6, Width - 2 * pad, titleH), p.Muted, p.SurfaceVariant,
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        var line = new Rectangle(pad, 6 + titleH, Width - 2 * pad, Height - 6 - titleH - 4);
        var valueSize = TextRenderer.MeasureText(value, valueFont);
        TextRenderer.DrawText(g, value, valueFont, line, p.OnSurface, p.SurfaceVariant,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        var detailRect = new Rectangle(line.X + valueSize.Width, line.Y, Math.Max(0, line.Width - valueSize.Width), line.Height);
        TextRenderer.DrawText(g, detail, titleFont, detailRect, p.Success, p.SurfaceVariant,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { valueFont?.Dispose(); titleFont?.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>A details ListView drawn with theme colors, taller rows and a fill-width column.</summary>
public class ThemedListView : ListView
{
    Font? headerFont;

    /// <summary>Index of the column that stretches to fill the remaining width.</summary>
    [DefaultValue(-1)]
    public int FillColumn { get; set; } = -1;

    public ThemedListView()
    {
        OwnerDraw = true;
        DoubleBuffered = true;
        View = View.Details;
        FullRowSelect = true;
        HideSelection = false;
        BorderStyle = BorderStyle.None;
        HeaderStyle = ColumnHeaderStyle.Nonclickable;
        UpdateRowHeight();
    }

    void UpdateRowHeight() =>
        SmallImageList = new ImageList { ImageSize = new Size(1, Font.Height + 14) };

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        headerFont?.Dispose();
        headerFont = null;
        UpdateRowHeight();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyNativeTheme(this, Theme.Current);
        FitColumns();
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        FitColumns();
    }

    public void FitColumns()
    {
        if (FillColumn < 0 || FillColumn >= Columns.Count) return;
        var others = Columns.Cast<ColumnHeader>().Where(c => c.Index != FillColumn).Sum(c => c.Width);
        Columns[FillColumn].Width = Math.Max(80, ClientSize.Width - others);
    }

    static TextFormatFlags Align(HorizontalAlignment a) => a switch
    {
        HorizontalAlignment.Right => TextFormatFlags.Right,
        HorizontalAlignment.Center => TextFormatFlags.HorizontalCenter,
        _ => TextFormatFlags.Left
    } | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

    static Rectangle Inset(Rectangle r) => new(r.X + 8, r.Y, Math.Max(0, r.Width - 16), r.Height);

    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        var p = Theme.Current;
        headerFont ??= new Font(Font, FontStyle.Bold);
        using (var brush = new SolidBrush(p.SurfaceVariant)) e.Graphics.FillRectangle(brush, e.Bounds);
        if (e.Header != null)
            TextRenderer.DrawText(e.Graphics, e.Header.Text, headerFont, Inset(e.Bounds), p.Muted, p.SurfaceVariant,
                Align(e.Header.TextAlign));
    }

    // Windows paints its own (themed) selection highlight between the item and sub-item steps,
    // so each cell is drawn again in OnDrawSubItem, after that highlight, to cover it.
    // The whole row is still drawn here too, because Windows sometimes repaints a row with
    // only this event (e.g. on hover).
    protected override void OnDrawItem(DrawListViewItemEventArgs e)
    {
        var row = new Rectangle(0, e.Bounds.Y, ClientSize.Width, e.Bounds.Height);
        FillCell(e.Graphics, e.Item, row);
        for (var i = 0; i < e.Item.SubItems.Count && i < Columns.Count; i++)
            DrawCell(e.Graphics, e.Item, i, CellBounds(e.Item, i));
    }

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        e.DrawDefault = false;
        if (e.Item == null) return;
        var bounds = CellBounds(e.Item, e.ColumnIndex);
        // The last column also covers any space to the right edge of the list
        if (e.ColumnIndex == Columns.Count - 1) bounds.Width = Math.Max(bounds.Width, ClientSize.Width - bounds.X);
        FillCell(e.Graphics, e.Item, bounds);
        DrawCell(e.Graphics, e.Item, e.ColumnIndex, bounds);
    }

    Rectangle CellBounds(ListViewItem item, int column)
    {
        var bounds = item.SubItems[column].Bounds;
        if (column == 0) bounds.Width = Columns[0].Width; // sub-item 0 reports the whole row
        return bounds;
    }

    void FillCell(Graphics g, ListViewItem item, Rectangle bounds)
    {
        var p = Theme.Current;
        using (var brush = new SolidBrush(item.Selected ? p.PrimaryContainer : p.Surface))
            g.FillRectangle(brush, bounds);
        using var pen = new Pen(p.OutlineVariant);
        g.DrawLine(pen, bounds.Left, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);
    }

    /// <summary>Optional colored dot drawn before a cell's text (used for tag colors).</summary>
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<ListViewItem, int, Color?>? CellMarker { get; set; }

    void DrawCell(Graphics g, ListViewItem item, int column, Rectangle bounds)
    {
        if (column >= item.SubItems.Count || column >= Columns.Count) return;
        var p = Theme.Current;
        var back = item.Selected ? p.PrimaryContainer : p.Surface;
        var fore = item.Selected ? p.OnPrimaryContainer : p.OnSurface;
        var text = new Rectangle(bounds.X, bounds.Y, bounds.Width, bounds.Height - 1);
        if (CellMarker?.Invoke(item, column) is { } marker)
        {
            var d = Font.Height * 0.55f;
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(marker)) g.FillEllipse(brush, bounds.X + 9, bounds.Y + (bounds.Height - d) / 2, d, d);
            g.SmoothingMode = mode;
            text = new Rectangle(text.X + (int)d + 7, text.Y, Math.Max(0, text.Width - (int)d - 7), text.Height);
        }
        TextRenderer.DrawText(g, item.SubItems[column].Text, Font, Inset(text), fore, back, Align(Columns[column].TextAlign));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    struct RECT { public int Left, Top, Right, Bottom; }

    // Windows draws faint column lines below the last row; cover them with the surface color.
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x000F /* WM_PAINT */ || View != View.Details) return;

        int top;
        if (Items.Count > 0)
            top = Items[^1].Bounds.Bottom;
        else
        {
            var header = SendMessage(Handle, 0x101F /* LVM_GETHEADER */, IntPtr.Zero, IntPtr.Zero);
            top = header != IntPtr.Zero && GetWindowRect(header, out var r) ? r.Bottom - r.Top : 0;
        }
        if (top >= ClientSize.Height) return;
        using var g = CreateGraphics();
        using var brush = new SolidBrush(Theme.Current.Surface);
        g.FillRectangle(brush, 0, Math.Max(0, top), ClientSize.Width, ClientSize.Height - Math.Max(0, top));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) headerFont?.Dispose();
        base.Dispose(disposing);
    }
}
