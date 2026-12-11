using System.Drawing.Drawing2D;

namespace TicketTimer;

/// <summary>
/// The ticket field: shows the chosen tag as a colored chip. Clicking it opens a list of tags
/// with a search box on top; typing a name that isn't there offers to create it.
/// </summary>
public class TagPicker : Control
{
    readonly Store store;
    string value = "";
    ContextMenuStrip? openMenu;

    /// <summary>The chosen tag changed.</summary>
    public event Action? ValueChanged;
    /// <summary>A tag was added, recolored or removed from the list.</summary>
    public event Action? TagsChanged;

    public TagPicker(Store store)
    {
        this.store = store;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.ComboBox;
        AccessibleName = "Ticket";
        Text = "Ticket"; // what screen readers and UI Automation see as its name (not drawn)
    }

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Value
    {
        get => value;
        set
        {
            var v = value?.Trim() ?? "";
            if (v.Length > 0) v = store.GetOrCreateTag(v).Name; // use the tag's own spelling
            if (v == this.value) return;
            this.value = v;
            AccessibleDescription = v;
            Invalidate();
            ValueChanged?.Invoke();
        }
    }

    float S(float v) => v * DeviceDpi / 96f;

    public override Size GetPreferredSize(Size proposedSize) => new(200, Font.Height + (int)S(8));

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        OpenList();
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Down or Keys.Up || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Down or Keys.F4 || (e.KeyCode == Keys.Enter && value.Length == 0))
        {
            e.Handled = e.SuppressKeyPress = true;
            OpenList();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var chevronWidth = (int)S(22);
        using (var glyph = new Font("Segoe MDL2 Assets", 8))
            TextRenderer.DrawText(g, "", glyph, new Rectangle(Width - chevronWidth, 0, chevronWidth, Height),
                p.Muted, BackColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        if (value.Length == 0)
        {
            TextRenderer.DrawText(g, "Choose or create a tag", Font, new Rectangle(0, 0, Width - chevronWidth, Height),
                p.Muted, BackColor, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return;
        }

        var color = store.ColorOf(value);
        var textSize = TextRenderer.MeasureText(value, Font);
        var dot = S(10);
        var chipHeight = Math.Min(Height - 2, Font.Height + S(6));
        var chipWidth = Math.Min(Width - chevronWidth - 4, S(8) + dot + S(6) + textSize.Width + S(10));
        var chip = new RectangleF(0, (Height - chipHeight) / 2, chipWidth, chipHeight);
        using (var path = Theme.RoundedRect(chip, chip.Height / 2))
        using (var fill = new SolidBrush(Theme.Blend(color, BackColor, p.IsDark ? 0.28 : 0.22)))
            g.FillPath(fill, path);
        using (var brush = new SolidBrush(color))
            g.FillEllipse(brush, chip.X + S(8), chip.Y + (chip.Height - dot) / 2, dot, dot);
        var textRect = Rectangle.Round(new RectangleF(chip.X + S(8) + dot + S(6), chip.Y, chip.Width - (S(8) + dot + S(6) + S(6)), chip.Height));
        TextRenderer.DrawText(g, value, Font, textRect, p.OnSurface,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    // ---------- The drop-down list ----------

    public void OpenList()
    {
        if (openMenu != null) return;
        var p = Theme.Current;
        var menu = new ContextMenuStrip { ShowCheckMargin = false, ShowImageMargin = true };
        var images = new List<Image>();

        var anchor = Parent ?? this;
        var search = new ToolStripTextBox
        {
            AutoSize = false, BorderStyle = BorderStyle.FixedSingle,
            Size = new Size(Math.Max((int)S(240), anchor.Width - (int)S(44)), Font.Height + (int)S(8))
        };
        search.TextBox.PlaceholderText = "Search or type a new tag…";

        // Most recently used first
        var lastUsed = store.Entries.GroupBy(e => e.Ticket, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Max(e => e.Started), StringComparer.OrdinalIgnoreCase);
        var tags = store.Tags.Where(t => !t.Hidden)
            .OrderByDescending(t => lastUsed.TryGetValue(t.Name, out var d) ? d : DateTime.MinValue)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();

        var tagItems = new List<(ToolStripMenuItem Item, Tag Tag)>();
        foreach (var tag in tags)
        {
            var image = Dot(tag.Swatch);
            images.Add(image);
            var name = tag.Name;
            var item = new ToolStripMenuItem(name.Replace("&", "&&"), image, (_, _) => Value = name);
            if (string.Equals(name, value, StringComparison.OrdinalIgnoreCase)) item.Font = new Font(menu.Font, FontStyle.Bold);
            tagItems.Add((item, tag));
        }
        var empty = new ToolStripMenuItem("No tags yet") { Enabled = false };
        var create = new ToolStripMenuItem("Type above to create a new tag") { Enabled = false };
        create.Click += (_, _) => CreateTag(search.Text);

        menu.Items.Add(search);
        menu.Items.Add(new ToolStripSeparator());
        if (tagItems.Count == 0) menu.Items.Add(empty);
        foreach (var (item, _) in tagItems) menu.Items.Add(item);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(create);

        if (value.Length > 0)
        {
            var current = value;
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem($"New color for \"{Short(current)}\"", null, (_, _) => Recolor(current)));
            menu.Items.Add(new ToolStripMenuItem($"Remove \"{Short(current)}\" from this list", null, (_, _) => Hide(current))
            {
                ToolTipText = "Its logged time stays as it is. Type the name again to bring it back."
            });
        }

        void Filter()
        {
            var text = search.Text.Trim();
            foreach (var (item, tag) in tagItems)
                item.Visible = text.Length == 0 || tag.Name.Contains(text, StringComparison.OrdinalIgnoreCase);
            var exact = tagItems.Any(t => string.Equals(t.Tag.Name, text, StringComparison.OrdinalIgnoreCase));
            create.Enabled = text.Length > 0 && !exact;
            create.Text = text.Length == 0 ? "Type above to create a new tag"
                : exact ? $"\"{Short(text)}\" is already a tag" : $"+  Create tag \"{Short(text)}\"";
            create.Font = new Font(menu.Font, create.Enabled ? FontStyle.Bold : FontStyle.Regular);
            empty.Visible = tagItems.Count == 0;
        }

        search.TextChanged += (_, _) => Filter();
        search.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = e.SuppressKeyPress = true;
                var text = search.Text.Trim();
                if (text.Length == 0) return;
                var exact = tagItems.FirstOrDefault(t => string.Equals(t.Tag.Name, text, StringComparison.OrdinalIgnoreCase));
                var firstMatch = tagItems.FirstOrDefault(t => t.Item.Visible);
                menu.Close();
                if (exact.Tag != null) Value = exact.Tag.Name;
                else if (firstMatch.Tag != null) Value = firstMatch.Tag.Name;
                else CreateTag(text);
            }
            else if (e.KeyCode == Keys.Escape) menu.Close();
        };

        Filter();
        Theme.StyleMenu(menu);
        search.BackColor = p.Background;
        search.ForeColor = p.OnSurface;
        menu.Opened += (_, _) => search.Focus();
        menu.Closed += (_, _) =>
        {
            openMenu = null;
            BeginInvoke(() => { menu.Dispose(); foreach (var i in images) i.Dispose(); });
            Focus();
        };
        openMenu = menu;
        menu.Show(anchor, new Point(0, anchor.Height));
    }

    static string Short(string s) => s.Length > 32 ? s[..31] + "…" : s;

    void CreateTag(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return;
        store.GetOrCreateTag(name);
        TagsChanged?.Invoke();
        Value = name;
    }

    void Recolor(string name)
    {
        var tag = store.FindTag(name);
        if (tag == null) return;
        tag.Color = TagColors.Next(store.Tags.Where(t => t != tag).Select(t => t.Color));
        Invalidate();
        TagsChanged?.Invoke();
    }

    void Hide(string name)
    {
        var tag = store.FindTag(name);
        if (tag == null) return;
        tag.Hidden = true;
        TagsChanged?.Invoke();
    }

    Image Dot(Color color)
    {
        var size = (int)S(16);
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(color);
        var d = S(11);
        g.FillEllipse(brush, (size - d) / 2, (size - d) / 2, d, d);
        return bmp;
    }
}
