using System.Drawing.Drawing2D;
using System.Globalization;

namespace TicketTimer;

/// <summary>One stretch of real time on a tag. Live blocks belong to the timer that's running now.</summary>
public record Block(DateTime Start, DateTime End, string Tag, decimal Rate, TimeEntry? Entry, bool Live)
{
    public TimeSpan Length => End - Start;
}

/// <summary>Fixed calendar periods (weeks start on Sunday) and totals over them.</summary>
public static class Periods
{
    public static DateTime WeekStart(DateTime d) => d.Date.AddDays(-(int)d.DayOfWeek);
    public static DateTime MonthStart(DateTime d) => new(d.Year, d.Month, 1);

    public static TimeSpan Overlap(Block b, DateTime from, DateTime to)
    {
        var s = b.Start > from ? b.Start : from;
        var e = b.End < to ? b.End : to;
        return e > s ? e - s : TimeSpan.Zero;
    }

    public static (TimeSpan Time, decimal Earned) Total(IEnumerable<Block> blocks, DateTime from, DateTime to)
    {
        var time = TimeSpan.Zero;
        var earned = 0m;
        foreach (var b in blocks)
        {
            var o = Overlap(b, from, to);
            if (o <= TimeSpan.Zero) continue;
            time += o;
            earned += (decimal)o.TotalHours * b.Rate;
        }
        return (time, earned);
    }

    public static List<(string Tag, TimeSpan Time, decimal Earned)> ByTag(IEnumerable<Block> blocks, DateTime from, DateTime to) =>
        blocks.Select(b => (b.Tag, Time: Overlap(b, from, to), b.Rate))
            .Where(x => x.Time > TimeSpan.Zero)
            .GroupBy(x => x.Tag, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.First().Tag, TimeSpan.FromTicks(g.Sum(x => x.Time.Ticks)), g.Sum(x => (decimal)x.Time.TotalHours * x.Rate)))
            .OrderByDescending(x => x.Item2).ToList();

    /// <summary>"3h 05m", "45m", or "0m".</summary>
    public static string Short(TimeSpan t) =>
        t > TimeSpan.Zero && t.TotalMinutes < 1 ? "<1m"
        : t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{t.Minutes}m";

    public static string Money(decimal amount) => amount.ToString("C2", CultureInfo.GetCultureInfo("en-US"));
    public static string MoneyRound(decimal amount) => amount.ToString("C0", CultureInfo.GetCultureInfo("en-US"));
}

public enum CalendarMode { Day, Week, Month }

/// <summary>
/// The calendar: Day is a 24-hour clock ring with a breakdown by tag, Week is a time grid,
/// and Month is a heat map (busier days are tinted stronger) with a ribbon of tag colors per day
/// and a total for each week.
/// </summary>
public class CalendarView : Control
{
    CalendarMode mode = CalendarMode.Week;
    DateTime focus = DateTime.Today;
    readonly List<(GraphicsPath Path, Block Block)> blockHits = new();
    readonly List<(RectangleF Rect, DateTime Day)> dayHits = new();
    readonly ToolTip tip = new() { InitialDelay = 300, ReshowDelay = 100, AutoPopDelay = 15000 };
    string? tipText;
    Font titleFont, smallFont, smallBold, bigFont;

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<IReadOnlyList<Block>> Source { get; set; } = () => Array.Empty<Block>();
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<string, Color> TagColor { get; set; } = _ => Color.Gray;

    public event Action? FocusChanged;
    public event Action? ModeChanged;
    /// <summary>A logged block was double-clicked.</summary>
    public event Action<TimeEntry>? EntryActivated;
    /// <summary>A logged block was right-clicked (screen position).</summary>
    public event Action<TimeEntry, Point>? EntryMenuRequested;

    public CalendarView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Text = AccessibleName = "Calendar";
        titleFont = smallFont = smallBold = bigFont = Font;
        MakeFonts();
    }

    void MakeFonts()
    {
        titleFont = new Font("Segoe UI Semibold", 12.5f);
        smallFont = new Font("Segoe UI", 8.5f);
        smallBold = new Font("Segoe UI Semibold", 8.5f);
        bigFont = new Font("Segoe UI Semibold", 20f);
    }

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public CalendarMode Mode
    {
        get => mode;
        set { if (mode == value) return; mode = value; Invalidate(); ModeChanged?.Invoke(); }
    }

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public DateTime FocusDate
    {
        get => focus;
        set { var d = value.Date; if (d == focus) return; focus = d; Invalidate(); FocusChanged?.Invoke(); }
    }

    public void Step(int direction) => FocusDate = mode switch
    {
        CalendarMode.Day => focus.AddDays(direction),
        CalendarMode.Week => focus.AddDays(7 * direction),
        _ => focus.AddMonths(direction)
    };

    public (DateTime From, DateTime To) Period => mode switch
    {
        CalendarMode.Day => (focus, focus.AddDays(1)),
        CalendarMode.Week => (Periods.WeekStart(focus), Periods.WeekStart(focus).AddDays(7)),
        _ => (Periods.MonthStart(focus), Periods.MonthStart(focus).AddMonths(1))
    };

    string PeriodTitle()
    {
        var (from, to) = Period;
        var last = to.AddDays(-1);
        return mode switch
        {
            CalendarMode.Day => focus.ToString("dddd, MMMM d, yyyy"),
            CalendarMode.Week when from.Month == last.Month => $"{from:MMM d} – {last:d, yyyy}",
            CalendarMode.Week when from.Year == last.Year => $"{from:MMM d} – {last:MMM d, yyyy}",
            CalendarMode.Week => $"{from:MMM d, yyyy} – {last:MMM d, yyyy}",
            _ => focus.ToString("MMMM yyyy")
        };
    }

    float S(float v) => v * DeviceDpi / 96f;

    // ---------- Painting ----------

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        foreach (var (path, _) in blockHits) path.Dispose();
        blockHits.Clear();
        dayHits.Clear();

        var blocks = Source();
        var pad = S(10);
        var header = new RectangleF(pad, S(4), Width - 2 * pad, S(36));
        var (from, to) = Period;
        var (time, earned) = Periods.Total(blocks, from, to);
        DrawText(g, PeriodTitle(), titleFont, header, p.OnSurface, StringAlignment.Near);
        var totalText = $"{Periods.Short(time)}  ·  {Periods.Money(earned)}";
        DrawText(g, totalText, titleFont, header, time > TimeSpan.Zero ? p.Primary : p.Muted, StringAlignment.Far);

        var body = new RectangleF(pad, header.Bottom + S(4), Width - 2 * pad, Height - header.Bottom - S(4) - pad);
        if (body.Width < 50 || body.Height < 50) return;
        switch (mode)
        {
            case CalendarMode.Day: PaintDay(g, body, blocks, p); break;
            case CalendarMode.Week: PaintWeek(g, body, blocks, p); break;
            default: PaintMonth(g, body, blocks, p); break;
        }
    }

    static void DrawText(Graphics g, string text, Font font, RectangleF rect, Color color,
        StringAlignment align = StringAlignment.Near, StringAlignment line = StringAlignment.Center)
    {
        using var format = new StringFormat
        {
            Alignment = align, LineAlignment = line, Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, rect, format);
    }

    /// <summary>A thin bar split into the colors of the tags worked on, sized by time.</summary>
    void DrawRibbon(Graphics g, RectangleF rect, List<(string Tag, TimeSpan Time, decimal Earned)> byTag, Palette p)
    {
        using (var track = Theme.RoundedRect(rect, rect.Height / 2))
        using (var trackBrush = new SolidBrush(Theme.Blend(p.OnSurface, p.Surface, 0.08)))
            g.FillPath(trackBrush, track);
        var total = byTag.Sum(t => t.Time.Ticks);
        if (total == 0) return;
        var state = g.Save();
        using (var clip = Theme.RoundedRect(rect, rect.Height / 2)) g.SetClip(clip);
        var x = rect.X;
        foreach (var (tag, t, _) in byTag)
        {
            var w = (float)(rect.Width * t.Ticks / total);
            using var brush = new SolidBrush(TagColor(tag));
            g.FillRectangle(brush, x, rect.Y, w + 0.5f, rect.Height);
            x += w;
        }
        g.Restore(state);
    }

    // ----- Month: heat map with tag ribbons and week totals -----

    void PaintMonth(Graphics g, RectangleF body, IReadOnlyList<Block> blocks, Palette p)
    {
        var first = Periods.MonthStart(focus);
        var gridStart = Periods.WeekStart(first);
        var weeks = (int)Math.Ceiling(((int)first.DayOfWeek + DateTime.DaysInMonth(first.Year, first.Month)) / 7.0);
        var gap = S(4);
        var weekCol = Math.Max(S(70), body.Width * 0.14f);
        var dayW = (body.Width - weekCol - gap * 7) / 7;
        var headH = S(22);
        var cellH = (body.Height - headH - gap * (weeks - 1)) / weeks;

        // Day totals, and the busiest day this month for the heat scale
        var days = new Dictionary<DateTime, (TimeSpan Time, decimal Earned)>();
        for (var d = gridStart; d < gridStart.AddDays(weeks * 7); d = d.AddDays(1))
            days[d] = Periods.Total(blocks, d, d.AddDays(1));
        var busiest = days.Where(kv => kv.Key.Month == first.Month).Select(kv => kv.Value.Time.TotalHours).DefaultIfEmpty(0).Max();
        var scale = Math.Max(busiest, 1);

        for (var i = 0; i < 7; i++)
            DrawText(g, CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedDayNames[i], smallBold,
                new RectangleF(body.X + i * (dayW + gap), body.Y, dayW, headH), p.Muted, StringAlignment.Center);
        DrawText(g, "Week", smallBold, new RectangleF(body.X + 7 * (dayW + gap), body.Y, weekCol, headH), p.Muted, StringAlignment.Center);

        for (var w = 0; w < weeks; w++)
        {
            var y = body.Y + headH + w * (cellH + gap);
            for (var i = 0; i < 7; i++)
            {
                var day = gridStart.AddDays(w * 7 + i);
                var cell = new RectangleF(body.X + i * (dayW + gap), y, dayW, cellH);
                var inMonth = day.Month == first.Month;
                var (time, earned) = days[day];
                var heat = time > TimeSpan.Zero ? 0.10 + 0.32 * Math.Min(1, time.TotalHours / scale) : 0;
                var fill = time > TimeSpan.Zero ? Theme.Blend(p.Primary, p.Surface, heat) : Theme.Blend(p.OnSurface, p.Surface, 0.04);
                if (!inMonth) fill = Theme.Blend(fill, p.Surface, 0.5);
                using (var path = Theme.RoundedRect(cell, S(8)))
                {
                    using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                    if (day == focus)
                        using (var pen = new Pen(p.Outline, S(1.5f))) g.DrawPath(pen, path);
                }

                var fore = inMonth ? p.OnSurface : Theme.Blend(p.OnSurface, p.Surface, 0.45);
                var numRect = new RectangleF(cell.X + S(4), cell.Y + S(3), S(24), S(22));
                if (day == DateTime.Today)
                {
                    using (var brush = new SolidBrush(p.Primary)) g.FillEllipse(brush, numRect.X, numRect.Y, S(22), S(22));
                    DrawText(g, day.Day.ToString(), smallBold, new RectangleF(numRect.X, numRect.Y, S(22), S(22)), p.OnPrimary, StringAlignment.Center);
                }
                else DrawText(g, day.Day.ToString(), smallBold, new RectangleF(numRect.X + S(2), numRect.Y, S(22), S(22)), fore);

                if (time > TimeSpan.Zero)
                {
                    DrawText(g, Periods.Short(time), smallBold,
                        new RectangleF(cell.X + S(26), cell.Y + S(3), cell.Width - S(30), S(22)), fore, StringAlignment.Far);
                    if (cellH >= S(58))
                        DrawText(g, Periods.MoneyRound(earned), smallFont,
                            new RectangleF(cell.X + S(6), cell.Bottom - S(30), cell.Width - S(10), S(18)),
                            inMonth ? p.Success : Theme.Blend(p.Success, p.Surface, 0.5));
                    DrawRibbon(g, new RectangleF(cell.X + S(6), cell.Bottom - S(10), cell.Width - S(12), S(5)),
                        Periods.ByTag(blocks, day, day.AddDays(1)), p);
                }
                dayHits.Add((cell, day));
            }

            // Week total (Sunday to Saturday)
            var weekStart = gridStart.AddDays(w * 7);
            var weekCell = new RectangleF(body.X + 7 * (dayW + gap), y, weekCol, cellH);
            var (wt, we) = Periods.Total(blocks, weekStart, weekStart.AddDays(7));
            using (var path = Theme.RoundedRect(weekCell, S(8)))
            using (var brush = new SolidBrush(p.SurfaceVariant))
                g.FillPath(brush, path);
            var mid = weekCell.Y + weekCell.Height / 2;
            DrawText(g, Periods.Short(wt), smallBold, new RectangleF(weekCell.X, mid - S(18), weekCell.Width, S(18)),
                wt > TimeSpan.Zero ? p.OnSurface : p.Muted, StringAlignment.Center);
            DrawText(g, Periods.MoneyRound(we), smallFont, new RectangleF(weekCell.X, mid, weekCell.Width, S(18)),
                wt > TimeSpan.Zero ? p.Success : p.Muted, StringAlignment.Center);
            if (wt > TimeSpan.Zero && cellH >= S(58))
                DrawRibbon(g, new RectangleF(weekCell.X + S(8), weekCell.Bottom - S(10), weekCell.Width - S(16), S(5)),
                    Periods.ByTag(blocks, weekStart, weekStart.AddDays(7)), p);
        }
    }

    // ----- Week: a time grid with a colored block for each run of the clock -----

    void PaintWeek(Graphics g, RectangleF body, IReadOnlyList<Block> blocks, Palette p)
    {
        var start = Periods.WeekStart(focus);
        var gutter = S(46);
        var headH = S(40);
        var colW = (body.Width - gutter) / 7;

        // Show 8 AM – 6 PM, stretched to fit anything logged earlier or later this week
        int firstHour = 8, lastHour = 18;
        foreach (var b in blocks)
            for (var i = 0; i < 7; i++)
            {
                var d = start.AddDays(i);
                if (Periods.Overlap(b, d, d.AddDays(1)) <= TimeSpan.Zero) continue;
                var s = b.Start < d ? d : b.Start;
                var e = b.End > d.AddDays(1) ? d.AddDays(1) : b.End;
                firstHour = Math.Min(firstHour, (int)Math.Floor((s - d).TotalHours));
                lastHour = Math.Max(lastHour, (int)Math.Ceiling((e - d).TotalHours));
            }
        firstHour = Math.Clamp(firstHour, 0, 23);
        lastHour = Math.Clamp(lastHour, firstHour + 1, 24);
        var grid = new RectangleF(body.X + gutter, body.Y + headH, colW * 7, body.Height - headH);
        var hourH = grid.Height / (lastHour - firstHour);
        float Y(DateTime day, DateTime t) => grid.Y + (float)((t - day).TotalHours - firstHour) * hourH;

        // Day headers with each day's total
        for (var i = 0; i < 7; i++)
        {
            var day = start.AddDays(i);
            var col = new RectangleF(grid.X + i * colW, body.Y, colW, body.Height);
            if (day == focus)
                using (var brush = new SolidBrush(Theme.Blend(p.OnSurface, p.Surface, 0.04)))
                    g.FillRectangle(brush, col);
            var isToday = day == DateTime.Today;
            DrawText(g, day.ToString("ddd d"), smallBold, new RectangleF(col.X, body.Y + S(2), colW, S(18)),
                isToday ? p.Primary : p.OnSurface, StringAlignment.Center);
            var (t, _) = Periods.Total(blocks, day, day.AddDays(1));
            DrawText(g, t > TimeSpan.Zero ? Periods.Short(t) : "–", smallFont, new RectangleF(col.X, body.Y + S(19), colW, S(16)),
                t > TimeSpan.Zero ? p.Muted : Theme.Blend(p.Muted, p.Surface, 0.5), StringAlignment.Center);
            if (isToday)
                using (var pen = new Pen(p.Primary, S(2)))
                    g.DrawLine(pen, col.X + S(10), body.Y + headH - S(2), col.Right - S(10), body.Y + headH - S(2));
            dayHits.Add((col, day));
        }

        // Hour lines and labels
        using (var line = new Pen(p.OutlineVariant))
        {
            var labelEvery = hourH < S(14) ? 3 : hourH < S(22) ? 2 : 1;
            for (var h = firstHour; h <= lastHour; h++)
            {
                var y = grid.Y + (h - firstHour) * hourH;
                g.DrawLine(line, grid.X, y, grid.Right, y);
                if (h < lastHour && (h - firstHour) % labelEvery == 0)
                    DrawText(g, HourLabel(h), smallFont, new RectangleF(body.X, y - S(8), gutter - S(6), S(16)), p.Muted, StringAlignment.Far);
            }
            for (var i = 0; i <= 7; i++) g.DrawLine(line, grid.X + i * colW, grid.Y, grid.X + i * colW, grid.Bottom);
        }

        // Blocks
        for (var i = 0; i < 7; i++)
        {
            var day = start.AddDays(i);
            foreach (var b in blocks)
            {
                if (Periods.Overlap(b, day, day.AddDays(1)) <= TimeSpan.Zero) continue;
                var s = b.Start < day ? day : b.Start;
                var e = b.End > day.AddDays(1) ? day.AddDays(1) : b.End;
                var y1 = Y(day, s);
                var y2 = Math.Max(Y(day, e), y1 + S(3));
                var rect = new RectangleF(grid.X + i * colW + S(3), y1 + 1, colW - S(6), y2 - y1 - 2);
                DrawBlock(g, rect, b, e - s, p);
            }
        }

        // The current time
        var now = DateTime.Now;
        if (now.Date >= start && now.Date < start.AddDays(7) && now.Hour >= firstHour && now.Hour < lastHour)
        {
            var i = (now.Date - start).Days;
            var y = Y(now.Date, now);
            using var pen = new Pen(p.Error, S(2));
            g.DrawLine(pen, grid.X + i * colW, y, grid.X + (i + 1) * colW, y);
            using var brush = new SolidBrush(p.Error);
            g.FillEllipse(brush, grid.X + i * colW - S(4), y - S(4), S(8), S(8));
        }
    }

    static string HourLabel(int h) => h switch
    {
        0 or 24 => "12 AM",
        12 => "12 PM",
        < 12 => $"{h} AM",
        _ => $"{h - 12} PM"
    };

    void DrawBlock(Graphics g, RectangleF rect, Block b, TimeSpan shown, Palette p)
    {
        var color = TagColor(b.Tag);
        var path = Theme.RoundedRect(rect, Math.Min(S(5), rect.Height / 2));
        using (var brush = new SolidBrush(color)) g.FillPath(brush, path);
        if (b.Live)
        {
            // The running timer: striped, with an outline, so it stands out from saved time
            using (var hatch = new HatchBrush(HatchStyle.WideUpwardDiagonal, Color.FromArgb(70, Color.White), Color.Transparent))
                g.FillPath(hatch, path);
            using var pen = new Pen(p.OnSurface, S(1.5f));
            g.DrawPath(pen, path);
        }
        var fore = TagColors.TextOn(color);
        if (rect.Height >= S(16) && rect.Width >= S(24))
        {
            var lineH = smallBold.GetHeight(g);
            var inner = new RectangleF(rect.X + S(4), rect.Y + S(1), rect.Width - S(6), Math.Min(rect.Height - S(2), lineH + 2));
            DrawText(g, b.Live ? $"● {b.Tag}" : b.Tag, smallBold, inner, fore);
            if (rect.Height >= S(16) + lineH)
                DrawText(g, Periods.Short(shown), smallFont, new RectangleF(inner.X, inner.Bottom - 1, inner.Width, lineH + 2), fore);
        }
        blockHits.Add((path, b));
    }

    // ----- Day: a 24-hour clock ring, plus a breakdown by tag and the day's sessions -----

    void PaintDay(Graphics g, RectangleF body, IReadOnlyList<Block> blocks, Palette p)
    {
        var dayEnd = focus.AddDays(1);
        var inDay = blocks.Where(b => Periods.Overlap(b, focus, dayEnd) > TimeSpan.Zero).OrderBy(b => b.Start).ToList();
        var (time, earned) = Periods.Total(inDay, focus, dayEnd);

        // Ring on the left
        var ringArea = Math.Min(body.Height, body.Width * 0.5f);
        var center = new PointF(body.X + ringArea / 2, body.Y + body.Height / 2);
        var thickness = Math.Max(S(14), ringArea * 0.09f);
        var radius = ringArea / 2 - S(26) - thickness / 2;
        if (radius < S(30)) radius = S(30);
        var ringRect = new RectangleF(center.X - radius, center.Y - radius, radius * 2, radius * 2);

        using (var track = new Pen(Theme.Blend(p.OnSurface, p.Surface, 0.07), thickness))
            g.DrawEllipse(track, ringRect);

        // Hour ticks, with labels every 6 hours (midnight at the top)
        using (var tick = new Pen(p.OutlineVariant, S(1)))
        using (var major = new Pen(p.Outline, S(1.5f)))
            for (var h = 0; h < 24; h++)
            {
                var a = (h / 24.0 * 360 - 90) * Math.PI / 180;
                var r1 = radius + thickness / 2 + S(3);
                var r2 = r1 + (h % 6 == 0 ? S(7) : S(4));
                g.DrawLine(h % 6 == 0 ? major : tick,
                    center.X + (float)(Math.Cos(a) * r1), center.Y + (float)(Math.Sin(a) * r1),
                    center.X + (float)(Math.Cos(a) * r2), center.Y + (float)(Math.Sin(a) * r2));
                if (h % 6 == 0)
                {
                    var r3 = r2 + S(11);
                    var label = h switch { 0 => "12a", 6 => "6a", 12 => "12p", _ => "6p" };
                    DrawText(g, label, smallFont,
                        new RectangleF(center.X + (float)(Math.Cos(a) * r3) - S(18), center.Y + (float)(Math.Sin(a) * r3) - S(8), S(36), S(16)),
                        p.Muted, StringAlignment.Center);
                }
            }

        foreach (var b in inDay)
        {
            var s = b.Start < focus ? focus : b.Start;
            var e = b.End > dayEnd ? dayEnd : b.End;
            var startAngle = (float)((s - focus).TotalHours / 24 * 360 - 90);
            var sweep = Math.Max(1.2f, (float)((e - s).TotalHours / 24 * 360));
            var color = TagColor(b.Tag);
            using var pen = new Pen(color, thickness) { StartCap = LineCap.Flat, EndCap = LineCap.Flat };
            g.DrawArc(pen, ringRect, startAngle, sweep);
            if (b.Live)
                using (var hatch = new HatchBrush(HatchStyle.WideUpwardDiagonal, Color.FromArgb(80, Color.White), Color.Transparent))
                using (var hatchPen = new Pen(hatch, thickness))
                    g.DrawArc(hatchPen, ringRect, startAngle, sweep);
            var hit = new GraphicsPath();
            hit.AddArc(ringRect, startAngle, sweep);
            using (var widen = new Pen(Color.Black, thickness)) hit.Widen(widen);
            blockHits.Add((hit, b));
        }

        // Where the day is now
        if (focus == DateTime.Today)
        {
            var a = ((DateTime.Now - focus).TotalHours / 24 * 360 - 90) * Math.PI / 180;
            float r1 = radius - thickness / 2 - S(6), r2 = radius + thickness / 2 + S(2);
            using var pen = new Pen(p.Error, S(2));
            g.DrawLine(pen, center.X + (float)(Math.Cos(a) * r1), center.Y + (float)(Math.Sin(a) * r1),
                center.X + (float)(Math.Cos(a) * r2), center.Y + (float)(Math.Sin(a) * r2));
            using var brush = new SolidBrush(p.Error);
            g.FillEllipse(brush, center.X + (float)(Math.Cos(a) * r1) - S(3.5f), center.Y + (float)(Math.Sin(a) * r1) - S(3.5f), S(7), S(7));
        }

        // Center: total, earned, and when the day's work started and ended
        var inner = radius - thickness / 2 - S(8);
        if (time > TimeSpan.Zero)
        {
            DrawText(g, Periods.Short(time), bigFont, new RectangleF(center.X - inner, center.Y - S(30), inner * 2, S(36)), p.OnSurface, StringAlignment.Center);
            DrawText(g, Periods.Money(earned), titleFont, new RectangleF(center.X - inner, center.Y + S(4), inner * 2, S(22)), p.Success, StringAlignment.Center);
            var first = inDay[0].Start < focus ? focus : inDay[0].Start;
            var lastEnd = inDay.Max(b => b.End);
            var last = lastEnd > dayEnd ? dayEnd : lastEnd;
            DrawText(g, $"{first:h:mm tt} – {last:h:mm tt}", smallFont, new RectangleF(center.X - inner, center.Y + S(26), inner * 2, S(16)), p.Muted, StringAlignment.Center);
        }
        else DrawText(g, "No time logged", smallBold, new RectangleF(center.X - inner, center.Y - S(10), inner * 2, S(20)), p.Muted, StringAlignment.Center);

        // Right side: time per tag, then the sessions
        var right = new RectangleF(body.X + ringArea + S(16), body.Y + S(4), body.Width - ringArea - S(16), body.Height - S(4));
        if (right.Width < S(120)) return;
        var y = right.Y;
        DrawText(g, "BY TAG", smallBold, new RectangleF(right.X, y, right.Width, S(18)), p.Muted);
        y += S(22);
        var byTag = Periods.ByTag(inDay, focus, dayEnd);
        if (byTag.Count == 0)
        {
            DrawText(g, "Nothing logged on this day.", smallFont, new RectangleF(right.X, y, right.Width, S(18)), p.Muted);
            return;
        }
        var most = byTag.Max(t => t.Time.Ticks);
        foreach (var (tag, t, money) in byTag)
        {
            if (y + S(34) > right.Bottom) break;
            using (var brush = new SolidBrush(TagColor(tag))) g.FillEllipse(brush, right.X, y + S(5), S(9), S(9));
            var amounts = $"{Periods.Short(t)}  {Periods.MoneyRound(money)}";
            var amountsW = g.MeasureString(amounts, smallBold).Width + S(4);
            DrawText(g, tag, smallBold, new RectangleF(right.X + S(15), y, right.Width - S(15) - amountsW, S(18)), p.OnSurface);
            DrawText(g, amounts, smallBold, new RectangleF(right.X, y, right.Width, S(18)), p.Muted, StringAlignment.Far);
            var bar = new RectangleF(right.X + S(15), y + S(20), right.Width - S(15), S(5));
            using (var track = Theme.RoundedRect(bar, bar.Height / 2))
            using (var trackBrush = new SolidBrush(Theme.Blend(p.OnSurface, p.Surface, 0.07)))
                g.FillPath(trackBrush, track);
            var filled = new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, bar.Width * t.Ticks / most), bar.Height);
            using (var path = Theme.RoundedRect(filled, bar.Height / 2))
            using (var brush = new SolidBrush(TagColor(tag)))
                g.FillPath(brush, path);
            y += S(34);
        }

        y += S(6);
        if (y + S(40) > right.Bottom) return;
        DrawText(g, "SESSIONS", smallBold, new RectangleF(right.X, y, right.Width, S(18)), p.Muted);
        y += S(22);
        var rowH = S(22);
        for (var i = 0; i < inDay.Count; i++)
        {
            if (y + rowH > right.Bottom)
            {
                DrawText(g, $"+ {inDay.Count - i} more", smallFont, new RectangleF(right.X, y - S(4), right.Width, S(16)), p.Muted);
                break;
            }
            var b = inDay[i];
            var s = b.Start < focus ? focus : b.Start;
            var e = b.End > dayEnd ? dayEnd : b.End;
            var row = new RectangleF(right.X, y, right.Width, rowH);
            using (var brush = new SolidBrush(TagColor(b.Tag)))
            using (var bar = Theme.RoundedRect(new RectangleF(row.X, row.Y + S(3), S(4), rowH - S(6)), S(2)))
                g.FillPath(brush, bar);
            var when = $"{s:h:mm} – {e:h:mm tt}";
            var whenW = g.MeasureString("00:00 – 00:00 PM", smallFont).Width + S(10);
            DrawText(g, when, smallFont, new RectangleF(row.X + S(10), row.Y, whenW, rowH), p.Muted);
            var dur = Periods.Short(e - s) + (b.Live ? " ●" : "");
            var durW = g.MeasureString("00h 00m ●", smallFont).Width;
            DrawText(g, b.Tag, smallFont, new RectangleF(row.X + S(10) + whenW, row.Y, row.Width - S(10) - whenW - durW, rowH), p.OnSurface);
            DrawText(g, dur, smallFont, new RectangleF(row.Right - durW, row.Y, durW, rowH), b.Live ? p.Primary : p.Muted, StringAlignment.Far);
            var hit = new GraphicsPath();
            hit.AddRectangle(row);
            blockHits.Add((hit, b));
            y += rowH;
        }
    }

    // ---------- Mouse and keyboard ----------

    Block? BlockAt(Point pt)
    {
        for (var i = blockHits.Count - 1; i >= 0; i--)
            if (blockHits[i].Path.IsVisible(pt)) return blockHits[i].Block;
        return null;
    }

    DateTime? DayAt(Point pt)
    {
        foreach (var (rect, day) in dayHits)
            if (rect.Contains(pt)) return day;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string? text = null;
        var block = BlockAt(e.Location);
        if (block != null)
        {
            var money = Periods.Money((decimal)block.Length.TotalHours * block.Rate);
            text = $"{block.Tag}{(block.Live ? "  (timing now)" : "")}\n" +
                   $"{block.Start:ddd MMM d, h:mm tt} – {block.End:h:mm tt}\n{Periods.Short(block.Length)}  ·  {money}";
            if (block.Entry != null && !block.Live) text += "\nDouble-click to continue, right-click for more";
        }
        else if (mode == CalendarMode.Month && DayAt(e.Location) is { } day)
        {
            var byTag = Periods.ByTag(Source(), day, day.AddDays(1));
            text = day.ToString("dddd, MMM d");
            text += byTag.Count == 0 ? "\nNothing logged"
                : "\n" + string.Join("\n", byTag.Select(t => $"{t.Tag}: {Periods.Short(t.Time)}  ·  {Periods.Money(t.Earned)}"));
            text += "\nClick to open the day";
        }
        Cursor = block != null || DayAt(e.Location) != null ? Cursors.Hand : Cursors.Default;
        if (text == tipText) return;
        tipText = text;
        tip.SetToolTip(this, text ?? "");
        if (text == null) tip.Hide(this);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button == MouseButtons.Right && BlockAt(e.Location) is { Entry: { } entry })
        {
            EntryMenuRequested?.Invoke(entry, PointToScreen(e.Location));
            return;
        }
        // Clicking a day in Week or Month opens it in Day view. A block in Week view is left
        // alone, so it can still be double-clicked to continue its entry.
        if (e.Button == MouseButtons.Left && mode != CalendarMode.Day && BlockAt(e.Location) == null && DayAt(e.Location) is { } day)
        {
            FocusDate = day;
            Mode = CalendarMode.Day;
            openedDayAt = Environment.TickCount64;
        }
    }

    long openedDayAt;

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left) return;
        // The second click of a double-click that just opened a day lands on the Day view: ignore it,
        // so it can't continue whatever entry happens to be drawn under the mouse there.
        if (Environment.TickCount64 - openedDayAt <= SystemInformation.DoubleClickTime) return;
        if (BlockAt(e.Location) is { Entry: { } entry, Live: false })
            EntryActivated?.Invoke(entry);
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Left: FocusDate = focus.AddDays(-1); break;
            case Keys.Right: FocusDate = focus.AddDays(1); break;
            case Keys.Up when mode != CalendarMode.Day: FocusDate = focus.AddDays(-7); break;
            case Keys.Down when mode != CalendarMode.Day: FocusDate = focus.AddDays(7); break;
            case Keys.PageUp: Step(-1); break;
            case Keys.PageDown: Step(1); break;
            case Keys.T: FocusDate = DateTime.Today; break;
            case Keys.D: Mode = CalendarMode.Day; break;
            case Keys.W: Mode = CalendarMode.Week; break;
            case Keys.M: Mode = CalendarMode.Month; break;
            default: return;
        }
        e.Handled = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var (path, _) in blockHits) path.Dispose();
            tip.Dispose();
            titleFont.Dispose(); smallFont.Dispose(); smallBold.Dispose(); bigFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
