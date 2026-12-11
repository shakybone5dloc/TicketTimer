using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Win32;

namespace TicketTimer;

public class MainForm : Form
{
    readonly Store store = Store.Load();
    readonly Stopwatch stopwatch = new();
    readonly System.Windows.Forms.Timer tick = new() { Interval = 250 };
    DateTime? sessionStarted;
    TimeEntry? continuing;            // the logged entry being resumed, if any
    TimeSpan baseTime;                // time already on the clock before the stopwatch (resumed entry or "Set time")
    readonly List<Segment> runSegments = new(); // when the clock ran this session
    DateTime? runStart;                         // start of the run in progress
    int lastSecond = -1;

    /// <summary>Time shown on the clock: the starting amount plus the time counted now.</summary>
    TimeSpan Elapsed => baseTime + stopwatch.Elapsed;

    /// <summary>Time that would be lost by discarding: all of it, or for a resumed entry what's beyond its saved time.</summary>
    TimeSpan UnsavedTime
    {
        get
        {
            var unsaved = continuing != null ? Elapsed - continuing.Duration : Elapsed;
            return unsaved < TimeSpan.Zero ? TimeSpan.Zero : unsaved;
        }
    }

    readonly TagPicker tagPicker;
    readonly TextBox rateBox = new() { TextAlign = HorizontalAlignment.Right };
    readonly OutlinedField ticketField;
    readonly OutlinedField rateField;
    readonly Label timeLabel = new()
    {
        Text = "00:00:00", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        Font = new Font("Segoe UI Semibold", 36)
    };
    readonly Label earnedLabel = new()
    {
        Text = "$0.00", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        Font = new Font("Segoe UI", 16)
    };
    readonly RoundButton startButton = new() { Text = "Start", Height = 44, Dock = DockStyle.Fill, Kind = ButtonKind.Filled };
    readonly RoundButton saveButton = new() { Text = "Stop && Save", Height = 44, Dock = DockStyle.Fill, Kind = ButtonKind.Tonal, Enabled = false };
    readonly RoundButton discardButton = new() { Text = "Discard", Height = 44, Dock = DockStyle.Fill, Kind = ButtonKind.Outlined, Enabled = false };
    readonly ThemedListView log = new() { Dock = DockStyle.Fill, FillColumn = 1 };
    readonly CalendarView calendar = new() { Dock = DockStyle.Fill, Visible = false };
    readonly Dictionary<string, RoundButton> viewButtons = new();
    readonly Dictionary<CalendarMode, RoundButton> modeButtons = new();
    readonly FlowLayoutPanel listTools = new() { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Anchor = AnchorStyles.Right };
    readonly FlowLayoutPanel calendarTools = new() { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Anchor = AnchorStyles.Right };
    readonly StatChip dayChip = new() { Dock = DockStyle.Fill, Height = 52, Margin = new Padding(0, 0, 6, 0) };
    readonly StatChip weekChip = new() { Dock = DockStyle.Fill, Height = 52, Margin = new Padding(0, 0, 6, 0) };
    readonly StatChip monthChip = new() { Dock = DockStyle.Fill, Height = 52, Margin = new Padding(0, 0, 6, 0) };
    readonly StatChip allChip = new() { Dock = DockStyle.Fill, Height = 52, Margin = Padding.Empty, Title = "All time" };
    ContextMenuStrip entryMenu = null!;
    List<TimeEntry> menuTargets = new();
    bool menuFromCalendar;
    readonly RoundButton onTopButton = new() { Text = "Keep on top", AutoSize = true, Kind = ButtonKind.Outlined };
    readonly Dictionary<string, RoundButton> themeButtons = new();
    readonly RoundButton setTimeButton = new() { Text = "Set time…", AutoSize = true, Kind = ButtonKind.Text };
    readonly RoundButton widgetButton =new() { Text = "Mini widget", AutoSize = true, Kind = ButtonKind.Outlined };
    MiniWidget? widget;
    bool exiting;

    readonly NotifyIcon tray = new() { Text = "Ticket Timer" };
    readonly ToolStripMenuItem trayWidgetItem = new("Mini widget");
    readonly ToolStripMenuItem trayStartItem = new("Start");
    readonly ToolStripMenuItem traySaveItem = new("Stop && Save");

    public MainForm()
    {
        Text = "Ticket Timer";
        Font = new Font("Segoe UI", 10);
        ClientSize = new Size(720, 800);
        MinimumSize = new Size(640, 720);
        StartPosition = FormStartPosition.CenterScreen;
        using (var iconStream = typeof(MainForm).Assembly.GetManifestResourceStream("TicketTimer.app.ico"))
            if (iconStream != null) Icon = new Icon(iconStream);

        Theme.Current = Theme.Resolve(store.ThemeMode);
        tagPicker = new TagPicker(store);
        ticketField = new OutlinedField("Ticket", tagPicker) { Anchor = AnchorStyles.Left | AnchorStyles.Right };
        rateField = new OutlinedField("Rate ($/hr)", rateBox) { Anchor = AnchorStyles.Left | AnchorStyles.Right };

        BuildLayout();

        tagPicker.Value = store.LastTicket;
        rateBox.Text = store.LastRate.ToString("0.00");

        tick.Tick += (_, _) =>
        {
            RefreshTimer();
            if (DateTime.Now.Second == lastSecond) return; // totals and calendar: once a second is plenty
            lastSecond = DateTime.Now.Second;
            RefreshTotals();
            if (calendar.Visible) calendar.Invalidate();
        };
        startButton.Click += (_, _) => ToggleRunning();
        saveButton.Click += (_, _) => SaveSession();
        discardButton.Click += (_, _) => DiscardSession();
        rateBox.TextChanged += (_, _) => RefreshTimer();
        rateBox.Leave += (_, _) => { if (TryGetRate(out var r)) rateBox.Text = r.ToString("0.00"); };
        tagPicker.ValueChanged += () =>
        {
            // Picking a tag fills in the rate it was last billed at
            if (store.FindTag(tagPicker.Value)?.Rate is { } rate) rateBox.Text = rate.ToString("0.00");
            RefreshTimer();
            RefreshTotals();
            calendar.Invalidate();
        };
        tagPicker.TagsChanged += () => { Persist(); log.Invalidate(); calendar.Invalidate(); tagPicker.Invalidate(); };
        onTopButton.Click += (_, _) =>
        {
            TopMost = !TopMost;
            onTopButton.Kind = TopMost ? ButtonKind.Tonal : ButtonKind.Outlined;
        };
        log.DoubleClick += (_, _) => ContinueSelected();
        log.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) DeleteSelected(); };
        log.CellMarker = (item, column) => column == 1 && item.Tag is TimeEntry e ? store.ColorOf(e.Ticket) : null;
        entryMenu = BuildEntryMenu();
        log.ContextMenuStrip = entryMenu;
        new ToolTip().SetToolTip(log, "Double-click a row to continue it. Right-click for more.");
        calendar.Source = CalendarBlocks;
        calendar.TagColor = store.ColorOf;
        calendar.FocusChanged += RefreshTotals;
        calendar.ModeChanged += () => { store.CalendarMode = calendar.Mode.ToString(); UpdateViewButtons(); Persist(); };
        calendar.EntryActivated += ContinueEntry;
        calendar.EntryMenuRequested += (entry, at) => { menuTargets = new() { entry }; menuFromCalendar = true; entryMenu.Show(at); };
        if (Enum.TryParse<CalendarMode>(store.CalendarMode, out var calendarMode)) calendar.Mode = calendarMode;
        Activated += (_, _) => RefreshTotals(); // a new day or week may have started while the app was open
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        widgetButton.Click += (_, _) => ToggleWidget();
        setTimeButton.Click += (_, _) => SetTime();
        BuildTray();

        ShowView(store.View);
        ApplyTheme();
        RefreshLog();
        RefreshTimer();
    }

    void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 10, 16, 14), ColumnCount = 1 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // top bar
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // inputs
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));  // time
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));  // earned
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // buttons
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // List / Calendar bar
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // log or calendar
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // day / week / month totals

        // Top bar: keep-on-top toggle and the System / Light / Dark switch
        var themeSwitch = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false, Margin = Padding.Empty };
        foreach (var mode in new[] { Theme.System, Theme.Light, Theme.Dark })
        {
            var button = new RoundButton { Text = mode, AutoSize = true, Margin = new Padding(2, 0, 0, 0) };
            button.Click += (_, _) => SetThemeMode(mode);
            themeButtons[mode] = button;
            themeSwitch.Controls.Add(button);
        }
        var topBar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 8) };
        topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var leftButtons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Left, WrapContents = false, Margin = Padding.Empty };
        onTopButton.Margin = new Padding(0, 0, 6, 0);
        widgetButton.Margin = Padding.Empty;
        leftButtons.Controls.Add(onTopButton);
        leftButtons.Controls.Add(widgetButton);
        var supportButton = new RoundButton { Text = "☕ Support", AutoSize = true, Kind = ButtonKind.Text, Margin = new Padding(4, 0, 0, 0) };
        supportButton.Click += (_, _) => ShowAbout();
        new ToolTip().SetToolTip(supportButton, "About Ticket Timer, and how to say thanks");
        leftButtons.Controls.Add(supportButton);
        topBar.Controls.Add(leftButtons, 0, 0);
        topBar.Controls.Add(themeSwitch, 1, 0);

        var inputs = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        inputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inputs.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        inputs.Controls.Add(ticketField, 0, 0);
        inputs.Controls.Add(rateField, 1, 0);

        var buttons = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
        for (var i = 0; i < 3; i++) buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        buttons.Controls.Add(startButton, 0, 0);
        buttons.Controls.Add(saveButton, 1, 0);
        buttons.Controls.Add(discardButton, 2, 0);

        log.Columns.Add("Date", 168);
        log.Columns.Add("Ticket", 200);
        log.Columns.Add("Time", 84, HorizontalAlignment.Right);
        log.Columns.Add("Rate", 74, HorizontalAlignment.Right);
        log.Columns.Add("Earned", 86, HorizontalAlignment.Right);
        var logCard = new Card { Dock = DockStyle.Fill };
        logCard.Controls.Add(log);
        logCard.Controls.Add(calendar);

        // View bar: List | Calendar on the left; the tools for the current view on the right
        var viewSwitch = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Anchor = AnchorStyles.Left };
        foreach (var view in new[] { "List", "Calendar" })
        {
            var button = new RoundButton { Text = view, AutoSize = true, Margin = new Padding(0, 0, 2, 0) };
            button.Click += (_, _) => ShowView(view);
            viewButtons[view] = button;
            viewSwitch.Controls.Add(button);
        }
        var deleteButton = new RoundButton { Text = "Delete", AutoSize = true, Kind = ButtonKind.Text, Margin = new Padding(0, 0, 4, 0) };
        deleteButton.Click += (_, _) => DeleteSelected();
        var exportButton = new RoundButton { Text = "Export CSV…", AutoSize = true, Kind = ButtonKind.Outlined, Margin = Padding.Empty };
        exportButton.Click += (_, _) => ExportCsv();
        listTools.Controls.Add(deleteButton);
        listTools.Controls.Add(exportButton);

        foreach (var mode in new[] { CalendarMode.Day, CalendarMode.Week, CalendarMode.Month })
        {
            var button = new RoundButton { Text = mode.ToString(), AutoSize = true, Margin = new Padding(0, 0, 2, 0) };
            button.Click += (_, _) => { calendar.Mode = mode; calendar.Focus(); };
            modeButtons[mode] = button;
            calendarTools.Controls.Add(button);
        }
        RoundButton NavButton(string glyph, string tip, Action click)
        {
            var b = new RoundButton
            {
                Text = glyph, Kind = ButtonKind.Text, Size = new Size(38, 36), AutoSize = false,
                Font = new Font("Segoe MDL2 Assets", 9), Margin = new Padding(2, 0, 0, 0)
            };
            b.Click += (_, _) => click();
            new ToolTip().SetToolTip(b, tip);
            return b;
        }
        var todayButton = new RoundButton { Text = "Today", AutoSize = true, Kind = ButtonKind.Outlined, Margin = new Padding(2, 0, 0, 0) };
        todayButton.Click += (_, _) => calendar.FocusDate = DateTime.Today;
        calendarTools.Controls.Add(NavButton("", "Previous (Page Up)", () => calendar.Step(-1)));
        calendarTools.Controls.Add(todayButton);
        calendarTools.Controls.Add(NavButton("", "Next (Page Down)", () => calendar.Step(1)));

        var viewBar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 12, 0, 6) };
        viewBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        viewBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        viewBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        viewBar.Controls.Add(viewSwitch, 0, 0);
        var tools = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Anchor = AnchorStyles.Right };
        tools.Controls.Add(listTools);
        tools.Controls.Add(calendarTools);
        viewBar.Controls.Add(tools, 2, 0);

        // Totals for the day, the week (Sunday to Saturday), the month, and everything
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, Margin = new Padding(0, 8, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 22));
        footer.Controls.Add(dayChip, 0, 0);
        footer.Controls.Add(weekChip, 1, 0);
        footer.Controls.Add(monthChip, 2, 0);
        footer.Controls.Add(allChip, 3, 0);

        root.Controls.Add(topBar, 0, 0);
        root.Controls.Add(inputs, 0, 1);
        root.Controls.Add(timeLabel, 0, 2);
        // Earned stays centered; "Set time…" sits to its right
        var earnedRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = Padding.Empty };
        earnedRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        earnedRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        earnedRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        earnedLabel.Dock = DockStyle.None;
        earnedLabel.AutoSize = true;
        earnedLabel.Anchor = AnchorStyles.None;
        setTimeButton.Anchor = AnchorStyles.Left;
        setTimeButton.Margin = new Padding(12, 0, 0, 0);
        earnedRow.Controls.Add(earnedLabel, 1, 0);
        earnedRow.Controls.Add(setTimeButton, 2, 0);
        root.Controls.Add(earnedRow, 0, 3);
        root.Controls.Add(buttons, 0, 4);
        root.Controls.Add(viewBar, 0, 5);
        root.Controls.Add(logCard, 0, 6);
        root.Controls.Add(footer, 0, 7);
        Controls.Add(root);
        AcceptButton = startButton;
    }

    // ---------- Theme ----------

    void SetThemeMode(string mode)
    {
        store.ThemeMode = mode;
        ApplyTheme();
        Persist();
    }

    void OnSystemPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (store.ThemeMode == Theme.System && e.Category == UserPreferenceCategory.General)
            BeginInvoke(ApplyTheme);
    }

    void ApplyTheme()
    {
        var p = Theme.Current = Theme.Resolve(store.ThemeMode);
        SuspendLayout();
        BackColor = p.Background;
        ForeColor = p.OnSurface;
        ApplyColors(this, p);
        earnedLabel.ForeColor = p.Success;
        foreach (var (mode, button) in themeButtons)
            button.Kind = mode == store.ThemeMode ? ButtonKind.Tonal : ButtonKind.Text;
        ResumeLayout();

        Theme.ApplyTitleBar(this, p);
        Theme.ApplyNativeTheme(log, p);
        Theme.StyleMenu(entryMenu);
        if (tray.ContextMenuStrip != null) Theme.StyleMenu(tray.ContextMenuStrip);
        widget?.ApplyTheme();
        RefreshTimer();
        Invalidate(true);
    }

    static void ApplyColors(Control parent, Palette p)
    {
        foreach (Control c in parent.Controls)
        {
            switch (c)
            {
                case ListView list: list.BackColor = p.Surface; list.ForeColor = p.OnSurface; break;
                case CalendarView cal: cal.BackColor = p.Surface; break;
                case TagPicker picker: picker.BackColor = p.Background; picker.ForeColor = p.OnSurface; break;
                case TextBox box: box.BackColor = p.Background; box.ForeColor = p.OnSurface; break;
                case Label label: label.ForeColor = p.OnSurface; break;
                case Panel panel: panel.BackColor = p.Background; break;
            }
            ApplyColors(c, p);
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this, Theme.Current);
    }

    // ---------- Timer ----------

    bool HasSession => sessionStarted != null;

    bool TryGetRate(out decimal rate) =>
        decimal.TryParse(rateBox.Text.Trim().TrimStart('$'), NumberStyles.Number, CultureInfo.CurrentCulture, out rate)
        && rate >= 0;

    bool CheckInputs()
    {
        if (string.IsNullOrWhiteSpace(tagPicker.Value))
        {
            MessageBox.Show("Choose a ticket tag first, or create a new one.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            tagPicker.Focus();
            tagPicker.OpenList();
            return false;
        }
        if (!TryGetRate(out _))
        {
            MessageBox.Show("The hourly rate needs to be a number, like 45 or 62.50.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            rateBox.Focus();
            return false;
        }
        return true;
    }

    void ToggleRunning()
    {
        if (stopwatch.IsRunning) StopClock();
        else
        {
            if (!CheckInputs()) return;
            sessionStarted ??= DateTime.Now;
            StartClock();
        }
        RefreshTimer();
        RefreshTotals();
        calendar.Invalidate();
    }

    void StartClock()
    {
        if (stopwatch.IsRunning) return;
        stopwatch.Start();
        tick.Start();
        runStart = DateTime.Now;
    }

    void StopClock()
    {
        if (!stopwatch.IsRunning) return;
        stopwatch.Stop();
        tick.Stop();
        if (runStart is not { } start) return;
        var now = DateTime.Now;
        var last = runSegments.LastOrDefault();
        if (last != null && (start - last.End).TotalSeconds < 2) last.Seconds = (now - last.Start).TotalSeconds; // join a short blip
        else runSegments.Add(new Segment { Start = start, Seconds = (now - start).TotalSeconds });
        runStart = null;
    }

    /// <summary>
    /// The real stretches of time this session covers: a resumed entry's earlier time, each run of the
    /// clock, and any time added with "Set time…" (placed just before the first run).
    /// </summary>
    List<(DateTime Start, DateTime End)> SessionSpans(DateTime now)
    {
        var spans = continuing?.Spans().ToList() ?? new();
        var runs = runSegments.Select(s => (s.Start, s.End)).ToList();
        if (runStart is { } open) runs.Add((open, now));
        var known = spans.Concat(runs).Sum(s => (s.End - s.Start).TotalSeconds);
        var extra = Elapsed.TotalSeconds - known;
        if (extra > 1)
        {
            var anchor = runs.Count > 0 ? runs[0].Start : now;
            runs.Insert(0, (anchor.AddSeconds(-extra), anchor));
        }
        spans.AddRange(runs);
        spans = spans.OrderBy(s => s.Start).ToList();
        // The clock was set lower than the time recorded: trim from the latest stretch back
        for (var i = spans.Count - 1; extra < -1 && i >= 0; i--)
        {
            var length = (spans[i].End - spans[i].Start).TotalSeconds;
            var cut = Math.Min(length, -extra);
            spans[i] = (spans[i].Start, spans[i].End.AddSeconds(-cut));
            extra += cut;
        }
        return spans.Where(s => s.End > s.Start).ToList();
    }

    /// <summary>Every saved entry and the running timer, as blocks of real time for the calendar and totals.</summary>
    IReadOnlyList<Block> CalendarBlocks()
    {
        var blocks = new List<Block>();
        foreach (var e in store.Entries)
        {
            if (HasSession && ReferenceEquals(e, continuing)) continue; // shown through the live session below
            foreach (var (s, end) in e.Spans()) blocks.Add(new Block(s, end, e.Ticket, e.HourlyRate, e, false));
        }
        if (HasSession)
        {
            TryGetRate(out var rate);
            var tag = tagPicker.Value.Length > 0 ? tagPicker.Value : "Untitled";
            foreach (var (s, end) in SessionSpans(DateTime.Now)) blocks.Add(new Block(s, end, tag, rate, continuing, true));
        }
        return blocks;
    }

    void SaveSession()
    {
        if (!HasSession || !CheckInputs()) return;
        StopClock();
        TryGetRate(out var rate);
        var spans = SessionSpans(DateTime.Now).Select(s => new Segment { Start = s.Start, Seconds = (s.End - s.Start).TotalSeconds }).ToList();
        if (continuing != null && store.Entries.Contains(continuing))
        {
            // Resumed entry: update it in place with the new total
            continuing.Ticket = tagPicker.Value;
            continuing.Seconds = Math.Round(Elapsed.TotalSeconds);
            continuing.HourlyRate = rate;
            continuing.Segments = spans;
        }
        else
        {
            store.Entries.Add(new TimeEntry
            {
                Ticket = tagPicker.Value,
                Started = spans.Count > 0 && spans[0].Start < sessionStarted!.Value ? spans[0].Start : sessionStarted!.Value,
                Seconds = Math.Round(Elapsed.TotalSeconds),
                HourlyRate = rate,
                Segments = spans
            });
        }
        store.GetOrCreateTag(tagPicker.Value).Rate = rate;
        ResetSession();
        Persist();
        RefreshLog();
    }

    void DiscardSession()
    {
        if (!HasSession) return;
        var wasRunning = stopwatch.IsRunning;
        StopClock();
        var question = continuing != null
            ? $"Throw away the {Format(UnsavedTime)} added since you resumed? The entry keeps its {Format(continuing.Duration)}."
            : $"Throw away {Format(Elapsed)} without saving?";
        if (MessageBox.Show(question, Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            ResetSession();
        else if (wasRunning)
            StartClock();
        RefreshTimer();
        RefreshTotals();
        calendar.Invalidate();
    }

    /// <summary>
    /// "Set time…": say when you really started or how long you've worked. With no timer going it
    /// starts one from that point; a running timer keeps running from the new time; a paused one stays paused.
    /// </summary>
    void SetTime()
    {
        if (!HasSession && !CheckInputs()) return;
        using var dialog = new SetTimeDialog(Elapsed, Icon);
        var owner = widget is { Visible: true } && WindowState == FormWindowState.Minimized ? (IWin32Window)widget : this;
        if (dialog.ShowDialog(owner) != DialogResult.OK) return;

        var start = !HasSession || stopwatch.IsRunning;
        StopClock();
        stopwatch.Reset();
        baseTime = dialog.Elapsed;
        if (continuing == null) sessionStarted = dialog.Started; // a resumed entry keeps its original date
        if (start) StartClock();
        RefreshTimer();
        RefreshTotals();
        calendar.Invalidate();
    }

    void ResetSession()
    {
        tick.Stop();
        stopwatch.Reset();
        sessionStarted = null;
        continuing = null;
        baseTime = TimeSpan.Zero;
        runSegments.Clear();
        runStart = null;
        RefreshTimer();
        RefreshTotals();
        calendar.Invalidate();
    }

    void RefreshTimer()
    {
        var p = Theme.Current;
        var rateOk = TryGetRate(out var rate);
        rateField.Error = !rateOk;

        var elapsed = Elapsed;
        timeLabel.Text = Format(elapsed);
        earnedLabel.Text = Money((decimal)elapsed.TotalHours * (rateOk ? rate : 0));
        timeLabel.ForeColor = stopwatch.IsRunning ? p.Primary : HasSession ? p.Warning : p.Muted;

        startButton.Text = stopwatch.IsRunning ? "Pause" : HasSession ? "Resume" : "Start";
        saveButton.Enabled = discardButton.Enabled = HasSession;
        Text = HasSession ? $"{Format(elapsed)} – {tagPicker.Value} – Ticket Timer" : "Ticket Timer";

        var earned = (decimal)elapsed.TotalHours * (rateOk ? rate : 0);
        widget?.ShowState(new WidgetState(tagPicker.Value, elapsed, earned, stopwatch.IsRunning, HasSession));
        trayStartItem.Text = startButton.Text;
        traySaveItem.Enabled = HasSession;
        var tip = HasSession ? $"{Format(elapsed)} – {tagPicker.Value}" : "Ticket Timer";
        tray.Text = tip.Length > 120 ? tip[..120] : tip;
    }

    // ---------- Mini widget and tray ----------

    void ToggleWidget()
    {
        if (widget != null) { widget.Close(); return; }
        OpenWidget();
        WindowState = FormWindowState.Minimized;
    }

    void OpenWidget()
    {
        if (widget != null) return;
        widget = new MiniWidget(Icon, store.WidgetOnTop);
        widget.ToggleRequested += ToggleRunning;
        widget.SaveRequested += SaveSession;
        widget.OpenMainRequested += ShowMain;
        widget.SetTimeRequested += SetTime;
        widget.OnTopChanged += () => { store.WidgetOnTop = widget?.KeepOnTop ?? true; Persist(); };
        widget.LocationChanged += (_, _) =>
        {
            if (widget is { Visible: true }) { store.WidgetX = widget.Left; store.WidgetY = widget.Top; }
        };
        widget.FormClosed += (_, _) =>
        {
            widget = null;
            widgetButton.Kind = ButtonKind.Outlined;
            trayWidgetItem.Checked = false;
            if (!exiting) { store.WidgetOpen = false; Persist(); }
        };
        widget.PlaceAt(store.WidgetX, store.WidgetY);
        widget.Show();
        store.WidgetOpen = true;
        widgetButton.Kind = ButtonKind.Tonal;
        trayWidgetItem.Checked = true;
        RefreshTimer();
        Persist();
    }

    void ShowAbout()
    {
        using var about = new AboutDialog(Icon);
        about.ShowDialog(this);
    }

    void ShowMain()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    void BuildTray()
    {
        tray.Icon = Icon;
        var menu = new ContextMenuStrip();
        var open = new ToolStripMenuItem("Open Ticket Timer", null, (_, _) => ShowMain()) { Font = new Font(menu.Font, FontStyle.Bold) };
        trayWidgetItem.Click += (_, _) => { if (widget != null) widget.Close(); else OpenWidget(); };
        trayStartItem.Click += (_, _) => ToggleRunning();
        traySaveItem.Click += (_, _) => SaveSession();
        menu.Items.AddRange(new ToolStripItem[]
        {
            open, trayWidgetItem, new ToolStripSeparator(), trayStartItem, traySaveItem,
            new ToolStripSeparator(), new ToolStripMenuItem("About Ticket Timer", null, (_, _) => { ShowMain(); ShowAbout(); }),
            new ToolStripMenuItem("Exit", null, (_, _) => { ShowMain(); Close(); })
        });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => ShowMain();
        tray.Visible = true;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (store.WidgetOpen) OpenWidget();
    }

    // ---------- Log ----------

    void RefreshLog()
    {
        log.BeginUpdate();
        log.Items.Clear();
        foreach (var e in store.Entries.OrderByDescending(e => e.Started))
        {
            var item = new ListViewItem(e.Started.ToString("ddd MMM d, h:mm tt")) { Tag = e };
            item.SubItems.Add(e.Ticket);
            item.SubItems.Add(Format(e.Duration));
            item.SubItems.Add(Money(e.HourlyRate));
            item.SubItems.Add(Money(e.Earned));
            log.Items.Add(item);
        }
        log.EndUpdate();
        log.FitColumns();
        RefreshTotals();
        calendar.Invalidate();
    }

    /// <summary>
    /// Totals for fixed periods: the day, the week (Sunday to Saturday) and the calendar month.
    /// In the calendar they follow the selected day; in the list they're for today. The running timer counts too.
    /// </summary>
    void RefreshTotals()
    {
        var blocks = CalendarBlocks();
        var today = DateTime.Today;
        var day = calendar.Visible ? calendar.FocusDate : today;
        var week = Periods.WeekStart(day);
        var month = Periods.MonthStart(day);

        void Show(StatChip chip, string title, DateTime from, DateTime to)
        {
            var (time, earned) = Periods.Total(blocks, from, to);
            chip.Title = title;
            chip.Value = Periods.Short(time);
            chip.Detail = Periods.Money(earned);
        }
        Show(dayChip, day == today ? "Today" : day.ToString("ddd, MMM d"), day, day.AddDays(1));
        Show(weekChip, week == Periods.WeekStart(today) ? "This week" : $"Week of {week:MMM d}", week, week.AddDays(7));
        Show(monthChip, month == Periods.MonthStart(today) ? "This month" : month.ToString("MMMM yyyy"), month, month.AddMonths(1));
        Show(allChip, "All time", DateTime.MinValue, DateTime.MaxValue);
    }

    void ShowView(string view)
    {
        var isCalendar = view == "Calendar";
        store.View = isCalendar ? "Calendar" : "List";
        SuspendLayout();
        calendar.Visible = calendarTools.Visible = isCalendar;
        log.Visible = listTools.Visible = !isCalendar;
        ResumeLayout();
        UpdateViewButtons();
        RefreshTotals();
        if (isCalendar) calendar.Focus();
        Persist();
    }

    void UpdateViewButtons()
    {
        foreach (var (name, button) in viewButtons)
            button.Kind = name == store.View ? ButtonKind.Tonal : ButtonKind.Text;
        foreach (var (mode, button) in modeButtons)
            button.Kind = mode == calendar.Mode ? ButtonKind.Tonal : ButtonKind.Text;
    }

    TimeEntry? SelectedEntry => log.SelectedItems.Count > 0 ? log.SelectedItems[0].Tag as TimeEntry : null;

    void ContinueSelected()
    {
        if (SelectedEntry is { } e) ContinueEntry(e);
    }

    /// <summary>
    /// Double-click (list row or calendar block): resume that entry. The clock starts from its saved time,
    /// and Stop &amp; Save updates the same entry instead of adding a new one.
    /// </summary>
    void ContinueEntry(TimeEntry e)
    {
        if (HasSession)
        {
            if (ReferenceEquals(continuing, e))
            {
                if (!stopwatch.IsRunning) ToggleRunning(); // already resumed and paused → keep going
                return;
            }
            var answer = MessageBox.Show(
                $"You're timing \"{tagPicker.Value}\" ({Format(Elapsed)}).\n\n" +
                $"Save that time and continue \"{e.Ticket}\" from {Format(e.Duration)}?",
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (answer != DialogResult.OK) return;
            SaveSession();
            if (HasSession) return; // save was blocked (bad ticket name or rate)
        }

        tagPicker.Value = e.Ticket;
        rateBox.Text = e.HourlyRate.ToString("0.00");
        continuing = e;
        baseTime = e.Duration;
        sessionStarted = e.Started;
        ToggleRunning();
        if (!stopwatch.IsRunning) ResetSession(); // couldn't start (bad input) → don't leave it half-resumed
    }

    /// <summary>
    /// Right-click menu for a list row or a calendar block: start fresh on that ticket, continue it, or delete.
    /// It acts on <see cref="menuTargets"/>: the list's selection, or the block that was clicked.
    /// </summary>
    ContextMenuStrip BuildEntryMenu()
    {
        var menu = new ContextMenuStrip();
        var startNew = new ToolStripMenuItem("Start new session", null, (_, _) => { if (menuTargets.Count == 1) StartNewFrom(menuTargets[0]); })
            { Font = new Font(menu.Font, FontStyle.Bold) };
        var resume = new ToolStripMenuItem("Continue this entry", null, (_, _) => { if (menuTargets.Count == 1) ContinueEntry(menuTargets[0]); });
        var delete = new ToolStripMenuItem("Delete", null, (_, _) => DeleteEntries(menuTargets)) { ShortcutKeyDisplayString = "Del" };
        menu.Items.AddRange(new ToolStripItem[] { startNew, resume, new ToolStripSeparator(), delete });
        menu.Closed += (_, _) => menuFromCalendar = false;
        menu.Opening += (_, e) =>
        {
            if (!menuFromCalendar)
                menuTargets = log.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<TimeEntry>().ToList();
            var count = menuTargets.Count;
            if (count == 0) { e.Cancel = true; return; } // right-click on empty space
            startNew.Enabled = resume.Enabled = count == 1;
            startNew.Text = count == 1 ? $"Start new session for \"{Shorten(menuTargets[0].Ticket)}\"" : "Start new session";
            delete.Text = count == 1 ? "Delete" : $"Delete {count} entries";
            delete.ShortcutKeyDisplayString = menuFromCalendar ? null : "Del";
        };
        return menu;

        static string Shorten(string s) => s.Length > 40 ? s[..39] + "…" : s;
    }

    /// <summary>
    /// Start new session: fill in that entry's ticket and rate and start a fresh clock at 0.
    /// Unlike continuing, saving adds a new entry and leaves the old one as it was.
    /// </summary>
    void StartNewFrom(TimeEntry e)
    {
        if (HasSession)
        {
            var answer = MessageBox.Show(
                $"You're timing \"{tagPicker.Value}\" ({Format(Elapsed)}).\n\n" +
                $"Save that time and start a new session for \"{e.Ticket}\"?",
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (answer != DialogResult.OK) return;
            SaveSession();
            if (HasSession) return; // save was blocked (bad ticket name or rate)
        }

        tagPicker.Value = e.Ticket;
        rateBox.Text = e.HourlyRate.ToString("0.00");
        ToggleRunning();
    }

    void DeleteSelected() => DeleteEntries(log.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<TimeEntry>().ToList());

    void DeleteEntries(List<TimeEntry> picked)
    {
        if (picked.Count == 0) return;
        if (continuing != null && picked.Contains(continuing))
        {
            MessageBox.Show("That entry is being timed right now. Save or discard the timer first.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var what = picked.Count == 1 ? "this entry" : $"these {picked.Count} entries";
        if (MessageBox.Show($"Delete {what}?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        foreach (var e in picked) store.Entries.Remove(e);
        Persist();
        RefreshLog();
    }

    void ExportCsv()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "CSV file (*.csv)|*.csv", FileName = $"ticket-time-{DateTime.Now:yyyy-MM-dd}.csv"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        var csv = new StringBuilder("Started,Ticket,Hours,Rate,Earned\r\n");
        foreach (var e in store.Entries.OrderBy(e => e.Started))
            csv.Append(CultureInfo.InvariantCulture,
                $"{e.Started:yyyy-MM-dd HH:mm},\"{e.Ticket.Replace("\"", "\"\"")}\",{e.Duration.TotalHours:0.00},{e.HourlyRate:0.00},{e.Earned:0.00}\r\n");
        File.WriteAllText(dialog.FileName, csv.ToString());
    }

    void Persist()
    {
        store.LastTicket = tagPicker.Value;
        if (TryGetRate(out var rate)) store.LastRate = rate;
        try { store.Save(); }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't save:\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (HasSession)
        {
            var answer = MessageBox.Show($"You have {Format(UnsavedTime)} not saved on \"{tagPicker.Value}\". Save it before closing?",
                Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel) { e.Cancel = true; return; }
            if (answer == DialogResult.Yes) SaveSession();
            if (HasSession) { e.Cancel = true; return; } // save was blocked (bad ticket name or rate)
        }
        Persist();
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        exiting = true;   // keep "widget open" saved so it comes back next launch
        widget?.Close();
        Persist();        // saves the widget's last position
        tray.Visible = false;
        tray.Dispose();
        base.OnFormClosed(e);
    }

    static TimeSpan Sum(IEnumerable<TimeEntry> entries) => TimeSpan.FromSeconds(entries.Sum(e => e.Seconds));
    static string Format(TimeSpan t) => $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    static string Money(decimal amount) => amount.ToString("C2", CultureInfo.GetCultureInfo("en-US"));
}
