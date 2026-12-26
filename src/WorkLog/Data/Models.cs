namespace WorkLog.Data;

public class TimeEntry
{
    public int Id { get; set; }
    public DateTime StartTime { get; set; }
    public DateTime? EndTime { get; set; }
    public string? WO { get; set; }
    public string? Customer { get; set; }
    public string? Category { get; set; }
    public string Task { get; set; } = "";
    public string? Note { get; set; }
    public int? QueueItemId { get; set; }

    public bool IsRunning => EndTime == null;
    public string DateText => StartTime.ToString("ddd d MMM");
    public TimeSpan Duration => (EndTime ?? DateTime.Now) - StartTime;
    public string StartText => StartTime.ToString("HH:mm");
    public string EndText => EndTime?.ToString("HH:mm") ?? "running";
    public string DurationText => Fmt.Hours(Duration);
}

public class QueueItem
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string? WO { get; set; }
    public string? Customer { get; set; }
    public string? Category { get; set; }
    public string Status { get; set; } = "Next";
    public int SortOrder { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? DoneAt { get; set; }
    public DateTime? StatusSince { get; set; } // when the status last changed
    // 'Custom Code - MY - 2026-12-19 - WO-none
    public string? NextStep { get; set; }
    public string QueueText => Title
        + (Status == "Waiting" && WaitingDays > 0 ? $"  ({WaitingDays}d)" : "")
        + (NextStep == null ? "" : $"\n→ {NextStep}");
    // '-- End Custom Code

    // Waiting for more than 3 calendar days -> red
    public const int WaitingWarnDays = 3;
    public int WaitingDays => Status == "Waiting" && StatusSince != null ? (DateTime.Today - StatusSince.Value.Date).Days : 0;
    public bool WaitingTooLong => WaitingDays > WaitingWarnDays;
    public string WaitingText => WaitingTooLong ? $"Waiting for {WaitingDays} days (since {StatusSince:ddd d MMM})" : "";

    // filled by the UI
    public TimeSpan Logged { get; set; }   // all sessions
    public int Days { get; set; }          // distinct days with time
    public TimeSpan DayLogged { get; set; } // time on the day picked in the Time log
    public int NoteCount { get; set; }
    public string LoggedText => Logged.TotalSeconds < 30 ? "" : Fmt.Hours(Logged);
    public string DaysText => Days == 0 ? "" : Days == 1 ? "1 day" : $"{Days} days";
    public string DayLoggedText => Fmt.Hours(DayLogged);
    public string DoneText => DoneAt?.ToString("ddd d MMM") ?? "";
    public DateTime? WorkDate { get; set; }  // Time log: the day this row's time was worked
    public string WorkDateText => WorkDate?.ToString("ddd d MMM") ?? "";
    public System.Windows.Visibility StartVisibility => Status == "Now" ? System.Windows.Visibility.Visible : System.Windows.Visibility.Hidden;
    // quick status buttons: only Next -> Now and Now -> Next; other changes are made in the Status box
    public System.Windows.Visibility ToNowVisibility => Status == "Next" ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility ToNextVisibility => Status == "Now" ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
}

public class Note
{
    public int Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? WO { get; set; }
    public string? Customer { get; set; }
    public string? Title { get; set; }
    public string Body { get; set; } = "";
    public string Source { get; set; } = "Me";
    public int? QueueItemId { get; set; }
    public string? QueueTitle { get; set; } // from the join, for display
    // 'Custom Code - MY - 2026-12-19 - WO-none
    public string? Type { get; set; }
    public int ImageCount { get; set; }
    public string ImagesText => ImageCount == 0 ? "" : ImageCount == 1 ? "1 screenshot" : $"{ImageCount} screenshots";
    // '-- End Custom Code

    public string Preview => Body.Length > 140 ? Body[..140].ReplaceLineEndings(" ") + "…" : Body.ReplaceLineEndings(" ");
}

/// <summary>A meeting that repeats: each chosen weekday WorkLog makes a separate task (Waiting) with its session.</summary>
public class RecurringTask
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string? WO { get; set; }
    public string? Customer { get; set; }
    public string? Category { get; set; }
    public string? Notes { get; set; }
    public TimeSpan StartTime { get; set; }
    public TimeSpan EndTime { get; set; }
    public string Days { get; set; } = "12345"; // 1 = Monday … 7 = Sunday
    public bool Paused { get; set; }
    public DateTime? LastCreated { get; set; }

    public static int DayNumber(DateTime d) => d.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)d.DayOfWeek;
    public bool On(DateTime d) => Days.Contains((char)('0' + DayNumber(d)));

    static readonly string[] Names = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
    public string DaysText => Days switch
    {
        "12345" => "Mon–Fri",
        "1234567" => "Every day",
        "" => "No days",
        _ => string.Join(", ", Days.Select(c => Names[c - '1'])),
    };
    public string TimeText => $@"{StartTime:hh\:mm}–{EndTime:hh\:mm}";
    public string StateText => Paused ? "Paused" : LastCreated is { } d ? $"last made {d:ddd d MMM}" : "";
}

public class SummaryRow
{
    public string Name { get; set; } = "";
    public TimeSpan Total { get; set; }
    public double Percent { get; set; }
    public string TotalText => Fmt.Hours(Total);
}

public static class Fmt
{
    /// <summary>The message plus every inner reason ("Failure sending mail" alone says nothing).</summary>
    public static string FullMessage(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e != null; e = e.InnerException)
            if (!parts.Contains(e.Message)) parts.Add(e.Message);
        return string.Join("\n→ ", parts);
    }

    public static string Hours(TimeSpan t)
    {
        var min = (int)Math.Round(t.TotalMinutes);
        if (min < 0) min = 0;
        return $"{min / 60}h {min % 60:00}m";
    }

    /// <summary>
    /// Time logged by these sessions. Sessions of the same task that overlap (e.g. a duplicate added
    /// just for an extra note) count once: per task, the covered time is used, not the sum.
    /// Different tasks are added up.
    /// </summary>
    public static TimeSpan Logged(IEnumerable<TimeEntry> sessions)
    {
        var total = TimeSpan.Zero;
        foreach (var task in sessions.GroupBy(s => s.QueueItemId?.ToString() ?? "t:" + s.Task))
        {
            DateTime? curStart = null, curEnd = null;
            foreach (var s in task.OrderBy(s => s.StartTime))
            {
                var end = s.EndTime ?? DateTime.Now;
                if (end <= s.StartTime) continue;
                if (curEnd == null || s.StartTime > curEnd)
                {
                    if (curEnd != null) total += curEnd.Value - curStart!.Value;
                    curStart = s.StartTime; curEnd = end;
                }
                else if (end > curEnd) curEnd = end;
            }
            if (curEnd != null) total += curEnd.Value - curStart!.Value;
        }
        return total;
    }
    static readonly HashSet<string> Blanks = new(StringComparer.OrdinalIgnoreCase) { "-", "--", "none", "n/a", "na", "null" };

    /// <summary>Trim; empty or a placeholder like "-" / "none" becomes null (blank).</summary>
    public static string? Clean(string? s)
    {
        s = s?.Trim();
        return string.IsNullOrEmpty(s) || Blanks.Contains(s) ? null : s;
    }

    static readonly long Quarter = TimeSpan.FromMinutes(15).Ticks;

    /// <summary>Nearest 15 minutes (may move to the next day).</summary>
    public static DateTime RoundQuarter(DateTime d) => new((d.Ticks + Quarter / 2) / Quarter * Quarter);

    /// <summary>Nearest 15 minutes, at most 23:45.</summary>
    public static TimeSpan RoundQuarter(TimeSpan t) =>
        new(Math.Min((t.Ticks + Quarter / 2) / Quarter * Quarter, TimeSpan.TicksPerDay - Quarter));

    static DateTime WeekStart(DateTime d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)); // Monday

    /// <summary>Named periods (Time log and Reports): first and last day (inclusive) and a name.</summary>
    public static (DateTime From, DateTime To, string Name) Period(string tag, DateTime today)
    {
        today = today.Date;
        var ws = WeekStart(today);
        var ms = new DateTime(today.Year, today.Month, 1);
        return tag switch
        {
            "workweek"   => (ws, ws.AddDays(4), "this work week"),
            "week"       => (ws, ws.AddDays(6), "this week"),
            "lastweek"   => (ws.AddDays(-7), ws.AddDays(-1), "last week"),
            "last2weeks" => (ws.AddDays(-7), ws.AddDays(6), "the last 2 weeks"),
            "month"      => (ms, ms.AddMonths(1).AddDays(-1), "this month"),
            "lastmonth"  => (ms.AddMonths(-1), ms.AddDays(-1), "last month"),
            "year"       => (new DateTime(today.Year, 1, 1), new DateTime(today.Year, 12, 31), "this year"),
            _            => (today, today, "today"),
        };
    }

    /// <summary>"930", "9:30", "9.30", "09:30" -> 09:30</summary>
    public static TimeSpan? ParseTime(string? s)
    {
        s = s?.Trim().Replace('.', ':');
        if (string.IsNullOrEmpty(s)) return null;
        if (!s.Contains(':') && s.All(char.IsDigit) && s.Length is 3 or 4) s = s[..^2] + ":" + s[^2..];
        if (!s.Contains(':') && s.All(char.IsDigit) && s.Length <= 2) s += ":00";
        return TimeSpan.TryParseExact(s, [@"h\:mm", @"hh\:mm"], System.Globalization.CultureInfo.InvariantCulture, out var t)
               && t < TimeSpan.FromDays(1) ? t : null;
    }

    /// <summary>"WO 12345", "wo#12345", "12345" -> "12345"</summary>
    public static string? WO(string? s)
    {
        s = Clean(s);
        if (s == null) return null;
        s = System.Text.RegularExpressions.Regex.Replace(s, @"^\s*wo\s*#?\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return Clean(s);
    }
}
