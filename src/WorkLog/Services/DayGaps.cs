using WorkLog.Data;

namespace WorkLog.Services;

/// <summary>Free time in a day: for clicking a gap in the day bar, and for the missing time reminder.</summary>
public static class DayGaps
{
    public const string KeyOn = "ReminderOn", KeyTime = "ReminderTime", KeyLast = "ReminderLast";
    static readonly long Quarter = TimeSpan.FromMinutes(15).Ticks;

    static DateTime Down(DateTime d) => new(d.Ticks / Quarter * Quarter);
    static DateTime Up(DateTime d) => new((d.Ticks + Quarter - 1) / Quarter * Quarter);

    /// <summary>
    /// The time to offer when a free spot is clicked: the whole gap if it is 2 hours or less, else 1 hour from the clicked quarter.
    /// A gap that runs past "now" ends at now when the click is before it. Null if the spot is taken or under 15 minutes is free.
    /// </summary>
    public static (DateTime Start, DateTime End)? At(DateTime t, IEnumerable<(DateTime Start, DateTime End)> taken, DateTime from, DateTime to, DateTime now)
    {
        var list = taken.ToList();
        if (t < from || t >= to || list.Any(x => x.Start <= t && x.End > t)) return null;
        var s = Up(list.Where(x => x.End <= t).Select(x => x.End).Append(from).Max());
        var e = Down(list.Where(x => x.Start > t).Select(x => x.Start).Append(to).Min());
        if (Down(t) < Down(now) && e > now) e = Down(now);
        if (e <= s) return null;
        if (e - s <= TimeSpan.FromHours(2)) return (s, e);
        var a = Down(t) < s ? s : Down(t);
        if (a >= e) a = e.AddMinutes(-15);
        var b = a.AddHours(1);
        return (a, b > e ? e : b);
    }

    /// <summary>Free quarters between the day's first session and now.</summary>
    public static List<(DateTime Start, DateTime End)> Between(IEnumerable<TimeEntry> entries, DateTime now)
    {
        var gaps = new List<(DateTime, DateTime)>();
        DateTime? last = null;
        foreach (var x in entries.Where(x => x.StartTime < now).OrderBy(x => x.StartTime))
        {
            if (last is { } l && Down(x.StartTime) > Up(l)) gaps.Add((Up(l), Down(x.StartTime)));
            var end = x.EndTime ?? now;
            if (last == null || end > last) last = end;
        }
        if (last is { } z && Down(now) > Up(z)) gaps.Add((Up(z), Down(now)));
        return gaps;
    }

    /// <summary>Reminder text for today, or null if the target is reached or it is a weekend.</summary>
    public static string? Reminder(List<TimeEntry> today, DateTime now, int targetHours)
    {
        if (now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return null;
        var logged = Fmt.Logged(today);
        var missing = TimeSpan.FromHours(targetHours) - logged;
        if (missing < TimeSpan.FromMinutes(1)) return null;
        if (today.Count == 0) return "Nothing logged today yet. Click here, then click the day bar to add time.";
        var gaps = Between(today, now);
        var text = $"{Fmt.Hours(logged)} logged today, {Fmt.Hours(missing)} missing.";
        if (gaps.Count > 0)
            text += " Gaps: " + string.Join(", ", gaps.Take(4).Select(g => $"{g.Start:HH:mm}–{g.End:HH:mm}")) + (gaps.Count > 4 ? ", …" : "") + ".";
        return text + " Click here, then click a gap in the day bar.";
    }

    public static bool ReminderOn => Repo.GetSetting(KeyOn) != "0"; // on unless switched off
    public static TimeSpan ReminderTime => Fmt.ParseTime(Repo.GetSetting(KeyTime)) ?? new TimeSpan(16, 30, 0);

    /// <summary>The reminder to show now, once a day. Null = nothing to show.</summary>
    public static string? Due(DateTime now, int targetHours)
    {
        if (!ReminderOn || now.TimeOfDay < ReminderTime) return null;
        var key = now.ToString("yyyy-MM-dd");
        if (Repo.GetSetting(KeyLast) == key) return null;
        var text = Reminder(Repo.Entries(now.Date, now.Date.AddDays(1)), now, targetHours);
        Repo.SetSetting(KeyLast, key);
        return text;
    }
}