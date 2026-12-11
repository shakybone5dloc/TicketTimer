using System.Text.Json;
using System.Text.Json.Serialization;

namespace TicketTimer;

/// <summary>One finished stretch of work on a ticket.</summary>
public class TimeEntry
{
    public string Ticket { get; set; } = "";
    public DateTime Started { get; set; }
    public double Seconds { get; set; }
    public decimal HourlyRate { get; set; }
    /// <summary>When the clock actually ran (pauses left out). Older entries don't have this.</summary>
    public List<Segment>? Segments { get; set; }

    public TimeSpan Duration => TimeSpan.FromSeconds(Seconds);
    public decimal Earned => Math.Round((decimal)Seconds / 3600m * HourlyRate, 2);

    /// <summary>The stretches of real time this entry covers; one block from Started if not recorded.</summary>
    public IEnumerable<(DateTime Start, DateTime End)> Spans() =>
        Segments is { Count: > 0 }
            ? Segments.Select(s => (s.Start, s.End))
            : new[] { (Started, Started.AddSeconds(Seconds)) };
}

/// <summary>One run of the clock, from Start for Seconds.</summary>
public class Segment
{
    public DateTime Start { get; set; }
    public double Seconds { get; set; }
    [JsonIgnore] public DateTime End => Start.AddSeconds(Seconds);
}

/// <summary>Saves entries and the last-used settings as JSON in %AppData%\TicketTimer.</summary>
public class Store
{
    public List<TimeEntry> Entries { get; set; } = new();
    public string LastTicket { get; set; } = "";
    public decimal LastRate { get; set; } = 50m;
    public string ThemeMode { get; set; } = Theme.System;
    public bool WidgetOpen { get; set; }
    public bool WidgetOnTop { get; set; } = true;
    public int? WidgetX { get; set; }
    public int? WidgetY { get; set; }
    public List<Tag> Tags { get; set; } = new();
    public string View { get; set; } = "List";           // List or Calendar
    public string CalendarMode { get; set; } = "Week";   // Day, Week or Month

    public Tag? FindTag(string name) =>
        Tags.FirstOrDefault(t => string.Equals(t.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The tag with this name, made (with a fresh, distinct color) if it doesn't exist yet.</summary>
    public Tag GetOrCreateTag(string name)
    {
        var tag = FindTag(name);
        if (tag != null) { tag.Hidden = false; return tag; }
        tag = new Tag { Name = name.Trim(), Color = TagColors.Next(Tags.Select(t => t.Color)) };
        Tags.Add(tag);
        return tag;
    }

    public Color ColorOf(string name) => FindTag(name)?.Swatch ?? Color.Gray;

    /// <summary>Give every ticket name already in the log its own tag (data from before tags existed).</summary>
    void AddMissingTags()
    {
        foreach (var e in Entries.OrderBy(e => e.Started))
        {
            if (string.IsNullOrWhiteSpace(e.Ticket)) continue;
            var tag = FindTag(e.Ticket) ?? GetOrCreateTag(e.Ticket);
            tag.Rate = e.HourlyRate; // latest entry wins
        }
        if (!string.IsNullOrWhiteSpace(LastTicket) && FindTag(LastTicket) == null) GetOrCreateTag(LastTicket);
    }

    // TICKETTIMER_DATA lets a test run (or a second profile) use its own folder
    static readonly string Folder =
        Environment.GetEnvironmentVariable("TICKETTIMER_DATA") is { Length: > 0 } custom ? custom :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TicketTimer");
    static readonly string FilePath = Path.Combine(Folder, "data.json");
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static Store Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var store = JsonSerializer.Deserialize<Store>(File.ReadAllText(FilePath)) ?? new Store();
                store.AddMissingTags();
                return store;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't read saved data:\n{ex.Message}", "Ticket Timer",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        return new Store();
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        File.Move(temp, FilePath, overwrite: true);
    }
}
