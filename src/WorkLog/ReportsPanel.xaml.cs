using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WorkLog.Data;

namespace WorkLog;

/// <summary>
/// Reports tab: where the time went in a period, grouped by customer / category / WO / task / day.
/// Click a row for its tasks; double-click a task for its details window. Copy as text or export a CSV for Excel.
/// </summary>
public partial class ReportsPanel : UserControl
{
    /// <summary>Short message for the status line.</summary>
    public event Action<string>? Message;
    /// <summary>Open this task in the Queue to edit it (from its details window; task id).</summary>
    public event Action<int>? OpenTask;

    bool _loading = true;   // settings being restored / dates being set from the period list
    List<TimeEntry> _entries = [];
    Dictionary<int, QueueItem> _tasks = [];

    const int DayTargetHours = 8;

    public ReportsPanel()
    {
        InitializeComponent();
        try
        {
            SelectTag(RPeriod, Repo.GetSetting("ReportPeriod") ?? "month");
            var g = Repo.GetSetting("ReportGroup") ?? "customer";
            foreach (var rb in RGroups.Children.OfType<RadioButton>()) rb.IsChecked = (string)rb.Tag == g;
            ROpen.IsChecked = Repo.GetSetting("ReportOpen") != "0";
            SetSideHidden(Repo.GetSetting("ReportSideHidden") == "1"); // 'Custom Code - MY - 2026-12-22 - WO-none
        }
        catch { SelectTag(RPeriod, "month"); }
        if (!RGroups.Children.OfType<RadioButton>().Any(r => r.IsChecked == true)) RGroups.Children.OfType<RadioButton>().First().IsChecked = true;
        ApplyPeriod();
        _loading = false;
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
    }

    void Say(string m) => Message?.Invoke(m);

    static void SelectTag(ComboBox cb, string tag) =>
        cb.SelectedItem = cb.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? cb.Items[0];

    string PeriodTag => (RPeriod.SelectedItem as ComboBoxItem)?.Tag as string ?? "month";
    string GroupTag => RGroups.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "customer";
    DateTime From => (RFrom.SelectedDate ?? DateTime.Today).Date;
    DateTime To => (RTo.SelectedDate ?? From).Date; // inclusive

    void Save(string name, string value) { if (!_loading) try { Repo.SetSetting(name, value); } catch { } }

    /// <summary>Fill From / To from the period list.</summary>
    void ApplyPeriod()
    {
        if (PeriodTag == "custom") return;
        var (from, to, _) = Fmt.Period(PeriodTag, DateTime.Today);
        var was = _loading;
        _loading = true;
        RFrom.SelectedDate = from;
        RTo.SelectedDate = to;
        _loading = was;
    }

    void RPeriod_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RFrom == null) return; // still building the form
        ApplyPeriod();
        Save("ReportPeriod", PeriodTag);
        if (!_loading) Refresh();
    }

    void RDates_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        // dates picked by hand
        _loading = true;
        SelectTag(RPeriod, "custom");
        _loading = false;
        Refresh();
    }

    void ROpen_Changed(object sender, RoutedEventArgs e)
    {
        Save("ReportOpen", ROpen.IsChecked == true ? "1" : "0");
        if (!_loading) Refresh();
    }

    void RGroup_Checked(object sender, RoutedEventArgs e)
    {
        Save("ReportGroup", GroupTag);
        if (!_loading) Refresh();
    }

    // ================= data =================

    /// <summary>Name of the group a session belongs to (uses the task's current customer / category / WO).</summary>
    (string Key, string Name) GroupOf(TimeEntry e)
    {
        _tasks.TryGetValue(e.QueueItemId ?? 0, out var q);
        return GroupTag switch
        {
            "category" => One(q?.Category ?? e.Category, "(no category)"),
            "wo" => One(q?.WO ?? e.WO, "(no WO)"),
            "task" => ("t" + (e.QueueItemId?.ToString() ?? e.Task), q?.Title ?? e.Task),
            "day" => (e.StartTime.ToString("yyyy-MM-dd"), e.StartTime.ToString("ddd d MMM yyyy")),
            _ => One(q?.Customer ?? e.Customer, "(no customer)"),
        };
        static (string, string) One(string? v, string none) => v == null ? ("", none) : (v.ToUpperInvariant(), v);
    }

    public void Refresh()
    {
        if (!IsLoaded && !IsVisible) return;
        try
        {
            var open = ROpen.IsChecked == true;
            _tasks = Repo.Queue(true).ToDictionary(q => q.Id);
            _entries = Repo.Entries(From, To.AddDays(1))
                .Where(e => open || (_tasks.TryGetValue(e.QueueItemId ?? 0, out var q) && q.Status == "Done")).ToList();
            var total = Fmt.Logged(_entries); // overlapping sessions of a task count once

            var rows = _entries.GroupBy(GroupOf).Select(g => new ReportRow
            {
                Key = g.Key.Key,
                Name = g.Key.Name,
                Total = Fmt.Logged(g),
                Entries = g.ToList(),
            }).ToList();
            foreach (var r in rows) r.Percent = total.TotalMinutes > 0 ? r.Total.TotalMinutes / total.TotalMinutes * 100 : 0;
            rows = GroupTag == "day"
                ? rows.OrderBy(r => r.Key).ToList()
                : rows.OrderByDescending(r => r.Total).ThenBy(r => r.Name).ToList();

            var keep = (RSummary.SelectedItem as ReportRow)?.Key;
            RSummary.ItemsSource = rows;
            REmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RHead.Text = $"Where your time went, by {GroupName.ToLowerInvariant()}: {PeriodText}";

            // target: 8h per weekday in the period
            var weekdays = 0;
            for (var d = From; d <= To; d = d.AddDays(1))
                if (d.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday) weekdays++;
            var target = TimeSpan.FromHours(DayTargetHours * Math.Max(1, weekdays));
            RTotal.Text = $"{Fmt.Hours(total)} / {target.TotalHours:0}h";
            RTotal.Foreground = new SolidColorBrush(total >= target ? Color.FromRgb(0x05, 0x96, 0x69) : Color.FromRgb(0xD9, 0x2D, 0x20));
            RTotal.ToolTip = $"All time in this period{(open ? " (open + finished tasks)" : " (finished tasks)")}. Target {DayTargetHours}h × {Math.Max(1, weekdays)} weekdays.";

            RSummary.SelectedItem = rows.FirstOrDefault(r => r.Key == keep);
            if (RSummary.SelectedItem == null) ShowDetail(null);
        }
        catch (Exception ex) { Say("Loading the report failed: " + ex.Message); }
    }

    string GroupName => RGroups.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Content as string ?? "Customer";

    string PeriodText
    {
        get
        {
            var name = (RPeriod.SelectedItem as ComboBoxItem)?.Content as string;
            var range = From == To ? From.ToString("ddd d MMM yyyy")
                : From.Year == To.Year ? $"{From:d MMM} – {To:d MMM yyyy}" : $"{From:d MMM yyyy} – {To:d MMM yyyy}";
            return PeriodTag == "custom" || name == null ? range : $"{name.ToLowerInvariant()} ({range})";
        }
    }

    /// <summary>Tasks behind one summary row, most time first.</summary>
    List<ReportRow> TasksOf(IEnumerable<TimeEntry> entries) =>
        entries.GroupBy(e => e.QueueItemId ?? 0).Select(g =>
        {
            _tasks.TryGetValue(g.Key, out var q);
            return new ReportRow
            {
                Key = g.Key.ToString(), TaskId = g.Key, Name = q?.Title ?? g.First().Task,
                WO = q?.WO ?? g.First().WO, Status = q?.Status ?? "", Total = Fmt.Logged(g), Entries = g.ToList(),
            };
        }).OrderByDescending(r => r.Total).ThenBy(r => r.Name).ToList();

    void ShowDetail(ReportRow? row)
    {
        if (row == null)
        {
            RDetail.ItemsSource = null;
            RDetailHead.Text = "Click a row to see its tasks";
            return;
        }
        var tasks = TasksOf(row.Entries);
        RDetail.ItemsSource = tasks;
        RDetailHead.Text = $"{row.Name}: {tasks.Count} task{(tasks.Count == 1 ? "" : "s")}, {Fmt.Hours(row.Total)}";
    }

    void RSummary_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowDetail(RSummary.SelectedItem as ReportRow);

    void RDetail_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // 'Custom Code - MY - 2026-12-22 - WO-none: read-only details in their own window
        // if (RDetail.SelectedItem is ReportRow { TaskId: > 0 } r) OpenTask?.Invoke(r.TaskId);
        if (OnRow(e) && RDetail.SelectedItem is ReportRow { TaskId: > 0 } r) ShowTask(r.TaskId);
    }

    /// <summary>Grouped by task, the rows on the left are tasks too.</summary>
    void RSummary_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (OnRow(e) && GroupTag == "task" && RSummary.SelectedItem is ReportRow r && r.Entries[0].QueueItemId is { } id) ShowTask(id);
    }

    /// <summary>Not the column header or the scroll bar.</summary>
    static bool OnRow(MouseButtonEventArgs? e)
    {
        if (e == null) return true;
        for (var x = e.OriginalSource as DependencyObject; x != null; x = x is Visual ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is DataGridRow) return true;
        return false;
    }

    /// <summary>The details window opened last.</summary>
    public TaskDetailsWindow? Details { get; private set; }

    void ShowTask(int id)
    {
        try
        {
            if (Repo.GetQueueItem(id) is not { } q) { Say("This task no longer exists."); return; }
            Details = new TaskDetailsWindow(q) { Owner = Window.GetWindow(this) };
            Details.EditRequested += x => OpenTask?.Invoke(x);
            Details.Show();
        }
        catch (Exception ex) { Say("Opening the task failed: " + ex.Message); }
    }

    void RSideToggle_Click(object sender, RoutedEventArgs e)
    {
        var hide = RSide.Visibility == Visibility.Visible;
        SetSideHidden(hide);
        Save("ReportSideHidden", hide ? "1" : "0");
    }

    void SetSideHidden(bool hidden)
    {
        RSide.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        RSideBtn.Content = hidden ? "▶" : "◀  Period";
    }
    // '-- End Custom Code

    // ================= copy / export =================

    void RCopy_Click(object sender, RoutedEventArgs e)
    {
        if (RSummary.ItemsSource is not List<ReportRow> rows) return;
        var sb = new StringBuilder();
        sb.AppendLine(RHead.Text);
        sb.AppendLine($"Total {Fmt.Hours(Fmt.Logged(_entries))}");
        sb.AppendLine();
        foreach (var r in rows) sb.AppendLine($"{r.TotalText,-9} {r.Percent,3:0}%  {r.Name}");
        try { Clipboard.SetText(sb.ToString()); Say("Report copied."); }
        catch (Exception ex) { Say("Copying failed: " + ex.Message); }
    }

    void RExport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export to Excel",
            Filter = "CSV for Excel (*.csv)|*.csv",
            FileName = $"WorkLog {From:yyyy-MM-dd} to {To:yyyy-MM-dd}.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, Csv(), new UTF8Encoding(true)); // BOM: Excel reads the accents right
            Say($"Exported to {dlg.FileName}");
        }
        catch (Exception ex) { Say("Export failed: " + ex.Message); }
    }

    /// <summary>One line per task per day, so Excel can sum it any way (pivot table).</summary>
    public string Csv()
    {
        var sb = new StringBuilder("Date,Task,WO,Customer,Category,Status,Hours\r\n");
        foreach (var day in _entries.GroupBy(x => x.StartTime.Date).OrderBy(g => g.Key))
            foreach (var t in TasksOf(day).OrderBy(t => t.Name))
            {
                _tasks.TryGetValue(t.TaskId, out var q);
                var first = t.Entries[0];
                sb.AppendLine(string.Join(",", day.Key.ToString("yyyy-MM-dd"), Q(t.Name), Q(t.WO), Q(q?.Customer ?? first.Customer),
                    Q(q?.Category ?? first.Category), Q(t.Status), t.Total.TotalHours.ToString("0.00", CultureInfo.InvariantCulture)));
            }
        return sb.ToString();
        static string Q(string? s) => s == null ? "" : "\"" + s.Replace("\"", "\"\"") + "\"";
    }
}

/// <summary>A line in the report: a group (customer, day…) or a task in it.</summary>
public class ReportRow
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public int TaskId { get; set; }
    public string? WO { get; set; }
    public string Status { get; set; } = "";
    public TimeSpan Total { get; set; }
    public double Percent { get; set; }
    public List<TimeEntry> Entries { get; set; } = [];
    public string TotalText => Fmt.Hours(Total);
}
