using WorkLog.Data;

namespace WorkLog.Services;

/// <summary>Which tasks the Log time window offers for a day.</summary>
public static class TaskPicker
{
    public const string KeyDoneMonths = "LogListDoneMonths", KeyRecurringWeeks = "LogListRecurringWeeks";
    public const int MaxMonths = 120, MaxWeeks = 520;
    public static int DoneMonths => Read(KeyDoneMonths, 6);
    public static int RecurringWeeks => Read(KeyRecurringWeeks, 2);

    static int Read(string key, int dflt) => int.TryParse(Repo.GetSetting(key), out var n) && n > 0 ? n : dflt;

    /// <param name="MakeCopy">Repeated task (stand-up): a separate task is made for the day, the old one is not touched.</param>
    public record Choice(QueueItem Task, string Title, string Info, bool MakeCopy)
    {
        public string Text => Title + "  ·  " + Info;
        public override string ToString() => Text; // screen reader text
    }

    static string Key(string title) => title.Trim().ToLowerInvariant();

    /// <summary>
    /// Open tasks, then tasks with time on that day, then finished tasks, newest first.
    /// Search text (title, WO or customer; every word must match) narrows the list.
    /// Finished tasks older than <paramref name="doneMonths"/> and repeated ones older than <paramref name="recurringWeeks"/> are left out.
    /// </summary>
    public static List<Choice> Find(string? search, DateTime day, DateTime today, List<QueueItem> tasks, List<TimeEntry> entries,
        IEnumerable<string> recurringTitles, int doneMonths, int recurringWeeks)
    {
        day = day.Date;
        var last = entries.Where(e => e.QueueItemId != null).GroupBy(e => e.QueueItemId!.Value).ToDictionary(g => g.Key, g => g.Max(e => e.StartTime.Date));
        var onDay = entries.Where(e => e.QueueItemId != null && e.StartTime.Date == day).Select(e => e.QueueItemId!.Value).ToHashSet();
        DateTime Last(QueueItem q) => last.TryGetValue(q.Id, out var d) ? d : (q.DoneAt ?? q.CreatedAt).Date;

        // repeated = made by Recurring, or several tasks with the same title
        var repeated = tasks.GroupBy(q => Key(q.Title)).Where(g => g.Count() > 1).Select(g => g.Key).Concat(recurringTitles.Select(Key)).ToHashSet();

        var words = (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Match(QueueItem q) => words.All(w => $"{q.Title} {q.WO} {q.Customer}".Contains(w, StringComparison.CurrentCultureIgnoreCase));
        string When(DateTime d) => d.ToString(d.Year == today.Year ? "ddd d MMM" : "d MMM yyyy");
        string Info(QueueItem q) => string.Join("  ·  ", new[]
        {
            q.WO is { } w ? "WO " + w : null, q.Status,
            onDay.Contains(q.Id) ? "has time this day" : last.TryGetValue(q.Id, out var d) ? "last " + When(d) : null,
        }.Where(x => x != null));

        var hits = tasks.Where(Match).ToList();
        var open = hits.Where(q => q.Status != "Done"); // keeps the queue order
        var thatDay = hits.Where(q => q.Status == "Done" && onDay.Contains(q.Id)).OrderBy(q => q.Title);
        var list = open.Concat(thatDay).Select(q => new Choice(q, q.Title.Trim(), Info(q), false)).ToList();

        var rest = hits.Where(q => q.Status == "Done" && !onDay.Contains(q.Id)).ToList();
        var here = tasks.Where(q => onDay.Contains(q.Id)).Select(q => Key(q.Title)).ToHashSet(); // that day already has its own
        var once = rest.Where(q => !repeated.Contains(Key(q.Title)) && Last(q) >= today.Date.AddMonths(-doneMonths))
            .Select(q => (Choice: new Choice(q, q.Title.Trim(), Info(q), false), When: Last(q)));
        var copies = rest.Where(q => repeated.Contains(Key(q.Title)) && !here.Contains(Key(q.Title)))
            .GroupBy(q => Key(q.Title)).Select(g => g.OrderByDescending(Last).ThenByDescending(q => q.Id).First())
            .Where(q => Last(q) >= today.Date.AddDays(-7 * recurringWeeks))
            .Select(q => (Choice: new Choice(q, q.Title.Trim(), $"new copy for {When(day)}", true), When: Last(q)));
        return list.Concat(once.Concat(copies).OrderByDescending(x => x.When).ThenBy(x => x.Choice.Text).Select(x => x.Choice)).ToList();
    }

    /// <summary>Done when the time has passed, else Waiting.</summary>
    public static string DefaultStatus(DateTime end) => end <= DateTime.Now ? "Done" : "Waiting";

    /// <summary>Add a session to a task.</summary>
    public static void AddSession(QueueItem q, DateTime start, DateTime end, string? note) => Repo.InsertEntry(new TimeEntry
    {
        StartTime = start, EndTime = end, QueueItemId = q.Id,
        Task = q.Title, WO = q.WO, Customer = q.Customer, Category = q.Category, Note = Fmt.Clean(note),
    });

    /// <summary>Add a new task with its session: both or nothing. Returns the task's id.</summary>
    public static int AddTask(QueueItem q, DateTime start, DateTime end, string? note)
    {
        q.Id = Repo.InsertQueue(q);
        try { AddSession(q, start, end, note); }
        catch { Repo.DeleteQueue(q.Id); throw; }
        return q.Id;
    }

    /// <summary>Read and check Start / End. Returns why they can't be used, or null if fine.</summary>
    public static string? ReadTime(DateTime day, TimeBox startBox, TimeBox endBox, out DateTime start, out DateTime end)
    {
        start = end = day;
        startBox.Commit(); endBox.Commit();
        if (Fmt.ParseTime(startBox.Text) is not { } s || Fmt.ParseTime(endBox.Text) is not { } e) return "Check the Start / End times.";
        start = day + s;
        end = day + e;
        if (end <= start) end = end.AddDays(1); // past midnight
        return DayStrip.Clash(DayStrip.BusyOn(day).Concat(DayStrip.BusyOn(day.AddDays(1))), start, end) is { } taken
            ? $"{taken.Start:HH:mm} – {taken.End:HH:mm} is taken by {taken.Title}. Pick a free time."
            : null;
    }
}
