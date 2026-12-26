using Microsoft.Data.SqlClient;

namespace WorkLog.Data;

/// <summary>All SQL lives here. Plain ADO.NET, parameterised.</summary>
// 'Custom Code - MY - 2026-12-19 - WO-none
// public static class Repo
public static partial class Repo
// '-- End Custom Code
{
    // ---------- helpers ----------
    static SqlCommand Cmd(SqlConnection c, string sql, params (string name, object? value)[] ps)
    {
        var cmd = new SqlCommand(sql, c);
        foreach (var (name, value) in ps)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    static int Exec(string sql, params (string, object?)[] ps)
    {
        using var c = Db.Open();
        using var cmd = Cmd(c, sql, ps);
        return cmd.ExecuteNonQuery();
    }

    static object? Scalar(string sql, params (string, object?)[] ps)
    {
        using var c = Db.Open();
        using var cmd = Cmd(c, sql, ps);
        var v = cmd.ExecuteScalar();
        return v == DBNull.Value ? null : v;
    }

    static List<T> Query<T>(Func<SqlDataReader, T> map, string sql, params (string, object?)[] ps)
    {
        using var c = Db.Open();
        using var cmd = Cmd(c, sql, ps);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    static string? S(SqlDataReader r, string col) => r[col] as string;
    static DateTime? D(SqlDataReader r, string col) => r[col] as DateTime?;
    static int? I(SqlDataReader r, string col) => r[col] as int?;

    // ---------- settings ----------
    public static string? GetSetting(string name) =>
        Scalar("SELECT Value FROM dbo.Setting WHERE Name = @n", ("@n", name)) as string;

    public static void SetSetting(string name, string? value) =>
        Exec("""
             UPDATE dbo.Setting SET Value = @v WHERE Name = @n;
             IF @@ROWCOUNT = 0 INSERT dbo.Setting (Name, Value) VALUES (@n, @v);
             """, ("@n", name), ("@v", value));

    // ---------- categories ----------
    public static List<string> Categories() =>
        Query(r => (string)r["Name"], "SELECT Name FROM dbo.Category ORDER BY SortOrder, Name");

    public static void SaveCategories(IEnumerable<string> names)
    {
        using var c = Db.Open();
        using var tx = c.BeginTransaction();
        using (var del = new SqlCommand("DELETE dbo.Category", c, tx)) del.ExecuteNonQuery();
        var i = 1;
        foreach (var n in names.Select(Fmt.Clean).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            using var ins = new SqlCommand("INSERT dbo.Category (Name, SortOrder) VALUES (@n, @s)", c, tx);
            ins.Parameters.AddWithValue("@n", n);
            ins.Parameters.AddWithValue("@s", i++);
            ins.ExecuteNonQuery();
        }
        tx.Commit();
    }

    // ---------- time entries ----------
    static TimeEntry MapEntry(SqlDataReader r) => new()
    {
        Id = (int)r["Id"],
        StartTime = (DateTime)r["StartTime"],
        EndTime = D(r, "EndTime"),
        WO = S(r, "WO"),
        Customer = S(r, "Customer"),
        Category = S(r, "Category"),
        Task = (string)r["Task"],
        Note = S(r, "Note"),
        QueueItemId = I(r, "QueueItemId"),
    };

    const string EntryCols = "Id, StartTime, EndTime, WO, Customer, Category, Task, Note, QueueItemId";

    /// <summary>Entries that start in [from, to).</summary>
    public static List<TimeEntry> Entries(DateTime from, DateTime to) =>
        Query(MapEntry, $"SELECT {EntryCols} FROM dbo.TimeEntry WHERE StartTime >= @f AND StartTime < @t ORDER BY StartTime",
              ("@f", from), ("@t", to));

    public static TimeEntry? Running() =>
        Query(MapEntry, $"SELECT TOP 1 {EntryCols} FROM dbo.TimeEntry WHERE EndTime IS NULL ORDER BY StartTime DESC").FirstOrDefault();

    public static int InsertEntry(TimeEntry e) => Convert.ToInt32(Scalar("""
        INSERT dbo.TimeEntry (StartTime, EndTime, WO, Customer, Category, Task, Note, QueueItemId)
        OUTPUT inserted.Id
        VALUES (@s, @e, @wo, @cu, @ca, @t, @n, @q)
        """, EntryParams(e)));

    public static void UpdateEntry(TimeEntry e) => Exec("""
        UPDATE dbo.TimeEntry SET StartTime = @s, EndTime = @e, WO = @wo, Customer = @cu, Category = @ca,
               Task = @t, Note = @n, QueueItemId = @q
        WHERE Id = @id
        """, [.. EntryParams(e), ("@id", e.Id)]);

    static (string, object?)[] EntryParams(TimeEntry e) =>
    [
        ("@s", e.StartTime), ("@e", e.EndTime), ("@wo", e.WO), ("@cu", e.Customer), ("@ca", e.Category),
        ("@t", e.Task), ("@n", e.Note), ("@q", e.QueueItemId),
    ];

    public static void DeleteEntry(int id) => Exec("DELETE dbo.TimeEntry WHERE Id = @id", ("@id", id));

    /// <summary>
    /// Stops the running timer (every one, there should only ever be one) and rounds its start and end
    /// to the nearest 15 minutes, with at least 15 minutes. Returns the saved session.
    /// </summary>
    public static TimeEntry? StopRunning(DateTime end)
    {
        TimeEntry? stopped = null;
        while (Running() is { } r)
        {
            r.StartTime = Fmt.RoundQuarter(r.StartTime);
            var e = Fmt.RoundQuarter(end);
            r.EndTime = e > r.StartTime ? e : r.StartTime.AddMinutes(15);
            UpdateEntry(r);
            stopped ??= r;
        }
        return stopped;
    }

    public static List<string> Customers() =>
        Query(r => (string)r["Customer"], """
            SELECT Customer FROM dbo.TimeEntry WHERE Customer IS NOT NULL
            UNION SELECT Customer FROM dbo.QueueItem WHERE Customer IS NOT NULL
            UNION SELECT Customer FROM dbo.Note WHERE Customer IS NOT NULL
            ORDER BY Customer
            """);

    /// <summary>Per task: total time (closed + running; overlapping sessions count once) and number of days with time.</summary>
    public static Dictionary<int, (TimeSpan Total, int Days)> TaskStats() =>
        Query(MapEntry, $"SELECT {EntryCols} FROM dbo.TimeEntry WHERE QueueItemId IS NOT NULL")
            .GroupBy(x => x.QueueItemId!.Value)
            .ToDictionary(g => g.Key, g => (Fmt.Logged(g), g.Select(x => x.StartTime.Date).Distinct().Count()));

    /// <summary>Set DayLogged on each row from its sessions in [from, to) (overlaps count once).
    /// Rows with WorkDate get that day's time only.</summary>
    static List<QueueItem> FillPeriodTime(List<QueueItem> rows, DateTime from, DateTime to)
    {
        var byTask = Entries(from, to).Where(x => x.QueueItemId != null).ToLookup(x => x.QueueItemId!.Value);
        foreach (var q in rows)
            q.DayLogged = Fmt.Logged(byTask[q.Id].Where(x => q.WorkDate == null || x.StartTime.Date == q.WorkDate));
        return rows;
    }

    /// <summary>All sessions of one task, newest first.</summary>
    public static List<TimeEntry> Sessions(int queueItemId) =>
        Query(MapEntry, $"SELECT {EntryCols} FROM dbo.TimeEntry WHERE QueueItemId = @q ORDER BY StartTime DESC", ("@q", queueItemId));

    /// <summary>Finished (Done) tasks that have time on this day, with the time for that day.</summary>
    public static List<QueueItem> DoneTasksOnDay(DateTime day) => DoneTasksInRange(day.Date, day.Date.AddDays(1));

    /// <summary>Finished (Done) tasks that have time in [from, to), with the time in that period (in DayLogged).</summary>
    public static List<QueueItem> DoneTasksInRange(DateTime from, DateTime to)
    {
        var items = Query(r =>
        {
            var q = MapQueue(r);
            q.DayLogged = TimeSpan.FromSeconds(Convert.ToDouble(r["DaySecs"]));
            return q;
        }, """
            SELECT q.*, d.DaySecs
            FROM dbo.QueueItem q
            JOIN (SELECT QueueItemId, SUM(CAST(DATEDIFF(SECOND, StartTime, ISNULL(EndTime, SYSDATETIME())) AS bigint)) AS DaySecs
                  FROM dbo.TimeEntry WHERE StartTime >= @f AND StartTime < @t GROUP BY QueueItemId) d
              ON d.QueueItemId = q.Id
            WHERE q.Status = N'Done'
            ORDER BY q.DoneAt DESC, q.Id DESC
            """, ("@f", from), ("@t", to));
        return FillPeriodTime(items, from, to); // overlapping sessions count once
    }

    /// <summary>Time log rows: one per finished task per day with time in [from, to), newest day first.
    /// DayLogged = the time on that day.</summary>
    public static List<QueueItem> DoneTaskDaysInRange(DateTime from, DateTime to, bool includeOpen = false) => FillPeriodTime( // overlapping sessions count once
        Query(r =>
        {
            var q = MapQueue(r);
            q.WorkDate = (DateTime)r["WorkDate"];
            q.DayLogged = TimeSpan.FromSeconds(Convert.ToDouble(r["DaySecs"]));
            return q;
        }, """
            SELECT q.*, d.WorkDate, d.DaySecs
            FROM dbo.QueueItem q
            JOIN (SELECT QueueItemId, CAST(StartTime AS date) AS WorkDate,
                         SUM(CAST(DATEDIFF(SECOND, StartTime, ISNULL(EndTime, SYSDATETIME())) AS bigint)) AS DaySecs
                  FROM dbo.TimeEntry WHERE StartTime >= @f AND StartTime < @t
                  GROUP BY QueueItemId, CAST(StartTime AS date)) d
              ON d.QueueItemId = q.Id
            WHERE q.Status = N'Done' OR @open = 1 -- open tasks (Now/Next/Waiting) too when asked
            ORDER BY d.WorkDate DESC, q.DoneAt DESC, q.Id DESC
            """, ("@f", from), ("@t", to), ("@open", includeOpen ? 1 : 0)), from, to);

    /// <summary>Days in [from, to) that have time on finished tasks (bold in the calendar).</summary>
    public static HashSet<DateTime> DaysWithDoneWork(DateTime from, DateTime to, bool includeOpen = false) =>
        Query(r => (DateTime)r["D"], """
            SELECT DISTINCT CAST(e.StartTime AS date) AS D
            FROM dbo.TimeEntry e JOIN dbo.QueueItem q ON q.Id = e.QueueItemId AND (q.Status = N'Done' OR @open = 1)
            WHERE e.StartTime >= @f AND e.StartTime < @t
            """, ("@f", from), ("@t", to), ("@open", includeOpen ? 1 : 0)).ToHashSet();

    public static QueueItem? GetQueueItem(int id) =>
        Query(MapQueue, "SELECT * FROM dbo.QueueItem WHERE Id = @id", ("@id", id)).FirstOrDefault();

    // ---------- queue ----------
    static QueueItem MapQueue(SqlDataReader r) => new()
    {
        Id = (int)r["Id"],
        Title = (string)r["Title"],
        WO = S(r, "WO"),
        Customer = S(r, "Customer"),
        Category = S(r, "Category"),
        Status = (string)r["Status"],
        SortOrder = (int)r["SortOrder"],
        Notes = S(r, "Notes"),
        CreatedAt = (DateTime)r["CreatedAt"],
        DoneAt = D(r, "DoneAt"),
        StatusSince = D(r, "StatusSince"),
        // 'Custom Code - MY - 2026-12-19 - WO-none
        NextStep = S(r, "NextStep"),
        // '-- End Custom Code
    };

    public static List<QueueItem> Queue(bool includeDone) =>
        Query(MapQueue, """
            SELECT * FROM dbo.QueueItem
            WHERE @all = 1 OR Status <> N'Done'
            ORDER BY CASE Status WHEN N'Now' THEN 1 WHEN N'Next' THEN 2 WHEN N'Waiting' THEN 3 ELSE 4 END,
                     CASE WHEN Status = N'Done' THEN DATEDIFF(SECOND, '2000-01-01', DoneAt) * -1 ELSE SortOrder END, Id
            """, ("@all", includeDone ? 1 : 0));

    // 'Custom Code - MY - 2026-12-19 - WO-none
    // public static int InsertQueue(QueueItem q) => Convert.ToInt32(Scalar("""
    //     INSERT dbo.QueueItem (Title, WO, Customer, Category, Status, Notes, SortOrder, DoneAt, StatusSince)
    //     OUTPUT inserted.Id
    //     VALUES (@t, @wo, @cu, @ca, @st, @n,
    //             (SELECT ISNULL(MAX(SortOrder), 0) + 1 FROM dbo.QueueItem WHERE Status = @st),
    //             CASE WHEN @st = N'Done' THEN SYSDATETIME() END, SYSDATETIME())
    //     """, ("@t", q.Title), ("@wo", q.WO), ("@cu", q.Customer), ("@ca", q.Category), ("@st", q.Status), ("@n", q.Notes)));
    public static int InsertQueue(QueueItem q) => Convert.ToInt32(Scalar("""
        INSERT dbo.QueueItem (Title, WO, Customer, Category, Status, Notes, SortOrder, DoneAt, StatusSince, NextStep)
        OUTPUT inserted.Id
        VALUES (@t, @wo, @cu, @ca, @st, @n,
                (SELECT ISNULL(MAX(SortOrder), 0) + 1 FROM dbo.QueueItem WHERE Status = @st),
                CASE WHEN @st = N'Done' THEN SYSDATETIME() END, SYSDATETIME(), @ns)
        """, ("@t", q.Title), ("@wo", q.WO), ("@cu", q.Customer), ("@ca", q.Category), ("@st", q.Status), ("@n", q.Notes), ("@ns", q.NextStep)));
    // '-- End Custom Code

    // 'Custom Code - MY - 2026-12-19 - WO-none
    // public static void UpdateQueue(QueueItem q) => Exec("""
    //     UPDATE dbo.QueueItem SET
    //         SortOrder = CASE WHEN Status <> @st THEN (SELECT ISNULL(MAX(SortOrder), 0) + 1 FROM dbo.QueueItem WHERE Status = @st) ELSE SortOrder END,
    //         DoneAt    = CASE WHEN @st = N'Done' THEN ISNULL(DoneAt, SYSDATETIME()) END,
    //         StatusSince = CASE WHEN Status <> @st THEN SYSDATETIME() ELSE StatusSince END,
    //         Title = @t, WO = @wo, Customer = @cu, Category = @ca, Status = @st, Notes = @n, UpdatedAt = SYSDATETIME()
    //     WHERE Id = @id
    //     """, ("@t", q.Title), ("@wo", q.WO), ("@cu", q.Customer), ("@ca", q.Category), ("@st", q.Status), ("@n", q.Notes), ("@id", q.Id));
    public static void UpdateQueue(QueueItem q) => Exec("""
        UPDATE dbo.QueueItem SET
            SortOrder = CASE WHEN Status <> @st THEN (SELECT ISNULL(MAX(SortOrder), 0) + 1 FROM dbo.QueueItem WHERE Status = @st) ELSE SortOrder END,
            DoneAt    = CASE WHEN @st = N'Done' THEN ISNULL(DoneAt, SYSDATETIME()) END,
            StatusSince = CASE WHEN Status <> @st THEN SYSDATETIME() ELSE StatusSince END,
            Title = @t, WO = @wo, Customer = @cu, Category = @ca, Status = @st, Notes = @n, NextStep = @ns, UpdatedAt = SYSDATETIME()
        WHERE Id = @id
        """, ("@t", q.Title), ("@wo", q.WO), ("@cu", q.Customer), ("@ca", q.Category), ("@st", q.Status), ("@n", q.Notes), ("@id", q.Id), ("@ns", q.NextStep));
    // '-- End Custom Code

    public static void SetQueueStatus(int id, string status) => Exec("""
        UPDATE dbo.QueueItem SET
            SortOrder = CASE WHEN Status <> @st THEN (SELECT ISNULL(MAX(SortOrder), 0) + 1 FROM dbo.QueueItem WHERE Status = @st) ELSE SortOrder END,
            DoneAt    = CASE WHEN @st = N'Done' THEN ISNULL(DoneAt, SYSDATETIME()) END,
            StatusSince = CASE WHEN Status <> @st THEN SYSDATETIME() ELSE StatusSince END,
            Status = @st, UpdatedAt = SYSDATETIME()
        WHERE Id = @id
        """, ("@st", status), ("@id", id));

    public static void DeleteQueue(int id) => Exec("DELETE dbo.QueueItem WHERE Id = @id", ("@id", id));

    /// <summary>Swap the order of two items in the same status group.</summary>
    public static void SwapOrder(QueueItem a, QueueItem b)
    {
        // Equal sort orders (old data) would not move; give them distinct values first.
        var sa = a.SortOrder; var sb = b.SortOrder;
        if (sa == sb) sb = sa + 1;
        Exec("""
             UPDATE dbo.QueueItem SET SortOrder = @sb WHERE Id = @a;
             UPDATE dbo.QueueItem SET SortOrder = @sa WHERE Id = @b;
             """, ("@a", a.Id), ("@b", b.Id), ("@sa", sa), ("@sb", sb));
    }

    // ---------- recurring tasks ----------
    static RecurringTask MapRecurring(SqlDataReader r) => new()
    {
        Id = (int)r["Id"],
        Title = (string)r["Title"],
        WO = S(r, "WO"),
        Customer = S(r, "Customer"),
        Category = S(r, "Category"),
        Notes = S(r, "Notes"),
        StartTime = (TimeSpan)r["StartTime"],
        EndTime = (TimeSpan)r["EndTime"],
        Days = (string)r["Days"],
        Paused = (bool)r["Paused"],
        LastCreated = D(r, "LastCreated"),
    };

    public static List<RecurringTask> RecurringTasks() =>
        Query(MapRecurring, "SELECT * FROM dbo.RecurringTask ORDER BY StartTime, Title");

    static (string, object?)[] RecurringParams(RecurringTask t) =>
    [
        ("@t", t.Title), ("@wo", t.WO), ("@cu", t.Customer), ("@ca", t.Category), ("@n", t.Notes),
        ("@s", t.StartTime), ("@e", t.EndTime), ("@d", t.Days), ("@p", t.Paused), ("@lc", t.LastCreated),
    ];

    public static int InsertRecurring(RecurringTask t) => Convert.ToInt32(Scalar("""
        INSERT dbo.RecurringTask (Title, WO, Customer, Category, Notes, StartTime, EndTime, Days, Paused, LastCreated)
        OUTPUT inserted.Id VALUES (@t, @wo, @cu, @ca, @n, @s, @e, @d, @p, @lc)
        """, RecurringParams(t)));

    public static void UpdateRecurring(RecurringTask t) => Exec("""
        UPDATE dbo.RecurringTask SET Title = @t, WO = @wo, Customer = @cu, Category = @ca, Notes = @n,
               StartTime = @s, EndTime = @e, Days = @d, Paused = @p, LastCreated = @lc
        WHERE Id = @id
        """, [.. RecurringParams(t), ("@id", t.Id)]);

    public static void DeleteRecurring(int id) => Exec("DELETE dbo.RecurringTask WHERE Id = @id", ("@id", id));

    /// <summary>A task with this title has a session that day (e.g. today's stand-up was already made).</summary>
    public static bool HasTaskSession(string title, DateTime day) => Scalar("""
        SELECT TOP 1 1 FROM dbo.TimeEntry e JOIN dbo.QueueItem q ON q.Id = e.QueueItemId
        WHERE q.Title = @t AND e.StartTime >= @d AND e.StartTime < DATEADD(DAY, 1, @d)
        """, ("@t", title), ("@d", day.Date)) != null;

    /// <summary>Most days caught up after WorkLog was closed for a while.</summary>
    public const int RecurringCatchUpDays = 14;

    /// <summary>
    /// For every recurring task: make the tasks of the days not handled yet, up to today (never future days).
    /// Each day = a separate task in Waiting with that day's session. A day is handled once, so a task
    /// deleted later (meeting didn't happen) is not made again. Paused: days pass without tasks.
    /// Returns the titles made.
    /// </summary>
    public static List<string> MakeRecurringTasks(DateTime today)
    {
        today = today.Date;
        var made = new List<string>();
        foreach (var t in RecurringTasks())
        {
            var from = t.LastCreated?.AddDays(1) ?? today;
            if (from < today.AddDays(-RecurringCatchUpDays + 1)) from = today.AddDays(-RecurringCatchUpDays + 1);
            for (var day = from; day <= today; day = day.AddDays(1))
            {
                if (!t.Paused && t.On(day))
                {
                    var q = new QueueItem { Title = t.Title, WO = t.WO, Customer = t.Customer, Category = t.Category, Notes = t.Notes, Status = "Waiting" };
                    q.Id = InsertQueue(q);
                    var end = day + t.EndTime;
                    if (t.EndTime <= t.StartTime) end = end.AddDays(1); // past midnight
                    InsertEntry(new TimeEntry
                    {
                        StartTime = day + t.StartTime, EndTime = end, QueueItemId = q.Id,
                        Task = t.Title, WO = t.WO, Customer = t.Customer, Category = t.Category,
                    });
                    made.Add($"{t.Title} ({day:ddd d MMM})");
                }
                Exec("UPDATE dbo.RecurringTask SET LastCreated = @d WHERE Id = @id", ("@d", day), ("@id", t.Id));
            }
        }
        return made;
    }

    // ---------- notes ----------
    static Note MapNote(SqlDataReader r) => new()
    {
        Id = (int)r["Id"],
        CreatedAt = (DateTime)r["CreatedAt"],
        WO = S(r, "WO"),
        Customer = S(r, "Customer"),
        Title = S(r, "Title"),
        Body = (string)r["Body"],
        Source = (string)r["Source"],
        QueueItemId = I(r, "QueueItemId"),
        QueueTitle = S(r, "QueueTitle"),
        // 'Custom Code - MY - 2026-12-19 - WO-none
        Type = S(r, "Type"),
        // '-- End Custom Code
    };

    /// <summary>
    /// Notes, newest first. With <paramref name="item"/>: only notes of that queue item
    /// (linked to it, or with the same WO number).
    /// </summary>
    public static List<Note> Notes(string? search, QueueItem? item = null)
    {
        var s = Fmt.Clean(search);
        return Query(MapNote, """
            SELECT TOP 1000 n.*, q.Title AS QueueTitle
            FROM dbo.Note n LEFT JOIN dbo.QueueItem q ON q.Id = n.QueueItemId
            WHERE (@s IS NULL OR n.Body LIKE @like OR n.Title LIKE @like OR n.WO LIKE @like OR n.Customer LIKE @like OR q.Title LIKE @like)
              AND (@q IS NULL OR n.QueueItemId = @q OR (@wo IS NOT NULL AND n.WO = @wo))
            ORDER BY n.CreatedAt DESC, n.Id DESC
            """, ("@s", s), ("@like", s == null ? null : "%" + s.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%"),
                 ("@q", item?.Id), ("@wo", item?.WO));
    }

    // 'Custom Code - MY - 2026-12-19 - WO-none
    // public static int InsertNote(Note n) => Convert.ToInt32(Scalar("""
    //     INSERT dbo.Note (CreatedAt, WO, Customer, Title, Body, Source, QueueItemId)
    //     OUTPUT inserted.Id
    //     VALUES (@c, @wo, @cu, @t, @b, @src, @q)
    //     """, ("@c", n.CreatedAt == default ? DateTime.Now : n.CreatedAt), ("@wo", n.WO), ("@cu", n.Customer),
    //          ("@t", n.Title), ("@b", n.Body), ("@src", n.Source), ("@q", n.QueueItemId)));
    public static int InsertNote(Note n) => Convert.ToInt32(Scalar("""
        INSERT dbo.Note (CreatedAt, WO, Customer, Title, Body, Source, QueueItemId, Type)
        OUTPUT inserted.Id
        VALUES (@c, @wo, @cu, @t, @b, @src, @q, @ty)
        """, ("@c", n.CreatedAt == default ? DateTime.Now : n.CreatedAt), ("@wo", n.WO), ("@cu", n.Customer),
             ("@t", n.Title), ("@b", n.Body), ("@src", n.Source), ("@q", n.QueueItemId), ("@ty", n.Type)));
    // '-- End Custom Code

    // 'Custom Code - MY - 2026-12-19 - WO-none
    // public static void UpdateNote(Note n) => Exec(
    //     "UPDATE dbo.Note SET WO = @wo, Customer = @cu, Title = @t, Body = @b, QueueItemId = @q WHERE Id = @id",
    //     ("@wo", n.WO), ("@cu", n.Customer), ("@t", n.Title), ("@b", n.Body), ("@q", n.QueueItemId), ("@id", n.Id));
    public static void UpdateNote(Note n) => Exec(
        "UPDATE dbo.Note SET WO = @wo, Customer = @cu, Title = @t, Body = @b, QueueItemId = @q, Type = @ty WHERE Id = @id",
        ("@wo", n.WO), ("@cu", n.Customer), ("@t", n.Title), ("@b", n.Body), ("@q", n.QueueItemId), ("@id", n.Id), ("@ty", n.Type));
    // '-- End Custom Code

    // 'Custom Code - MY - 2026-12-19 - WO-none
    // public static void DeleteNote(int id) => Exec("DELETE dbo.Note WHERE Id = @id", ("@id", id));
    public static void DeleteNote(int id)
    {
        DeleteImages("NoteId = @id", id);
        Exec("DELETE dbo.Note WHERE Id = @id", ("@id", id));
    }
    // '-- End Custom Code

    public static List<Note> NotesFor(int queueItemId) =>
        Query(MapNote, """
            SELECT n.*, CAST(NULL AS nvarchar(200)) AS QueueTitle FROM dbo.Note n
            WHERE n.QueueItemId = @q ORDER BY n.CreatedAt DESC, n.Id DESC
            """, ("@q", queueItemId));

    public static List<Note> UnassignedNotes() =>
        Query(MapNote, """
            SELECT n.*, CAST(NULL AS nvarchar(200)) AS QueueTitle FROM dbo.Note n
            WHERE n.QueueItemId IS NULL ORDER BY n.CreatedAt DESC, n.Id DESC
            """);

    public static void AssignNote(int noteId, int queueItemId) =>
        Exec("UPDATE dbo.Note SET QueueItemId = @q WHERE Id = @id", ("@q", queueItemId), ("@id", noteId));

    /// <summary>Open task with this WO# (else newest done one), for linking imported notes.</summary>
    public static int? TaskIdForWO(string? wo) => wo == null ? null :
        Scalar("""
            SELECT TOP 1 Id FROM dbo.QueueItem WHERE WO = @wo
            ORDER BY CASE WHEN Status <> N'Done' THEN 0 ELSE 1 END, Id DESC
            """, ("@wo", wo)) as int?;

    // 'Custom Code - MY - 2026-12-19 - WO-none
    // public static void DeleteTaskCompletely(int queueItemId) => Exec("""
    //     DELETE dbo.TimeEntry WHERE QueueItemId = @q;
    //     DELETE dbo.Note WHERE QueueItemId = @q;
    //     DELETE dbo.QueueItem WHERE Id = @q;
    //     """, ("@q", queueItemId));
    public static void DeleteTaskCompletely(int queueItemId)
    {
        DeleteImages("NoteId IN (SELECT Id FROM dbo.Note WHERE QueueItemId = @id)", queueItemId);
        Exec("""
            DELETE dbo.TimeEntry WHERE QueueItemId = @q;
            DELETE dbo.Note WHERE QueueItemId = @q;
            DELETE dbo.QueueItem WHERE Id = @q;
            """, ("@q", queueItemId));
    }
    // '-- End Custom Code

    /// <summary>Notes per queue item: linked to it, or with the same WO number.</summary>
    public static Dictionary<int, int> NoteCountByQueueItem() =>
        Query(r => ((int)r["Id"], (int)r["Cnt"]), """
            SELECT q.Id, COUNT(n.Id) AS Cnt
            FROM dbo.QueueItem q
            JOIN dbo.Note n ON n.QueueItemId = q.Id
            GROUP BY q.Id
            """).ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>Time already logged (finished sessions; overlaps count once) on the same task.</summary>
    public static TimeSpan LoggedBefore(TimeEntry e) =>
        Fmt.Logged(Query(MapEntry, $"""
            SELECT {EntryCols} FROM dbo.TimeEntry
            WHERE EndTime IS NOT NULL AND Id <> @id
              AND ((@q IS NOT NULL AND QueueItemId = @q) OR (@q IS NULL AND QueueItemId IS NULL AND Task = @t))
            """, ("@id", e.Id), ("@q", e.QueueItemId), ("@t", e.Task)));
}
