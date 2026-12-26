using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WorkLog.Data;
using WorkLog.Services;

namespace WorkLog;

/// <summary>Calendar: days that have finished-task time are shown bold.</summary>
public class WorkDayConverter : IValueConverter
{
    public static HashSet<DateTime> Days { get; set; } = [];
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DateTime d && Days.Contains(d.Date);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Calendar: is this day today?</summary>
public class TodayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is DateTime d && d.Date == DateTime.Today;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Calendar day colour from all time logged that day (open + finished):
/// none = clear, under 8h = light red, 8h+ = light green; Saturday/Sunday always light grey.
/// </summary>
public class DayColorConverter : IValueConverter
{
    public static Dictionary<DateTime, TimeSpan> Hours { get; set; } = [];
    public static readonly Brush Weekend = Frozen(0xEC, 0xED, 0xEF), Under = Frozen(0xFD, 0xE2, 0xE1), Reached = Frozen(0xDC, 0xF5, 0xE3);

    static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not DateTime d) return Brushes.Transparent;
        if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return Weekend;
        if (!Hours.TryGetValue(d.Date, out var t) || t.TotalMinutes < 1) return Brushes.Transparent;
        return t.TotalHours >= 8 ? Reached : Under;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class MainWindow : Window
{
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly InboxService _inbox = new();
    TimeEntry? _running;
    TimeSpan _runningBefore; // earlier finished sessions on the running task
    List<QueueItem> _queueItems = [];
    int _seconds;

    App TheApp => (App)Application.Current;

    public MainWindow()
    {
        InitializeComponent();
        SServer.Text = $"{Db.Server}    database: {Db.Name}";
        SFolder.Text = Db.AppDir;

        foreach (var p in new[] { QPanel, LPanel })
        {
            p.Message += Say;
            p.StartRequested += StartTask;
            p.StatusRequested += SetTaskStatus;
            p.Changed += OnTaskChanged;
        }
        // duplicated on the Time log tab: the Queue tab shows the copy instead of a finished task
        LPanel.Duplicated += copy => { if (QPanel.Item is { Status: "Done" }) QPanel.Load(copy); };
        // Calendar keeps the mouse after a click; release it so the next click works
        LCal.PreviewMouseUp += (_, _) => { if (Mouse.Captured is System.Windows.Controls.Primitives.CalendarItem) Mouse.Capture(null); };
        LCal.SelectedDate = DateTime.Today;
        try { SetSideHidden(Repo.GetSetting("LogCalendarHidden") == "1", save: false); } catch { }
        try
        {
            _loadingShowOpen = true;
            LShowOpen.IsChecked = Repo.GetSetting("LogShowOpen") == "1";
        }
        catch { }
        finally { _loadingShowOpen = false; }

        Reports.Message += Say;
        Reports.OpenTask += id =>
        {
            if (Repo.GetQueueItem(id) is not { } q) return;
            Tabs.SelectedIndex = 0;
            QPanel.Load(q);
            RefreshQueue(selectId: q.Id);
            RefreshPlay();
        };
        Timeline.TaskClicked += OpenFromTimeline;
        Timeline.GapClicked += LogGap;
        Tabs.SelectionChanged += (_, e) => { if (e.OriginalSource == Tabs) RefreshTimeline(); };
        SRemindTime.TimeChanged += SaveReminder;
        Recurring.Message += Say;
        Recurring.Changed += () => OnTaskChanged(QPanel.Item?.Id ?? 0);
        LoadLists();
        MakeRecurring();
        Recurring.Refresh();
        RefreshRunning();
        RefreshQueue();
        RefreshUnassigned();
        RefreshLog();
        LoadSettings();

        _inbox.Imported += msg => Dispatcher.Invoke(() =>
        {
            Say(msg);
            TheApp.Balloon(msg);
            RefreshQueue();
            RefreshUnassigned();
            QPanel.Reload();
        });
        _inbox.Start();

        _tick.Tick += Tick;
        _tick.Start();
        Loaded += async (_, _) => await CheckBackup();
    }

    // ================= general =================
    void Say(string msg) => Status.Text = $"{DateTime.Now:HH:mm}  {msg}";

    void Error(Exception ex, string what)
    {
        var text = Fmt.FullMessage(ex);
        Say($"{what} failed: {text}");
        MessageBox.Show(this, $"{what} failed.\n\n{text}", "WorkLog", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    bool Ask(string question) =>
        MessageBox.Show(this, question, "WorkLog", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    void LoadLists()
    {
        var cats = Repo.Categories();
        var custs = Repo.Customers();
        QPanel.SetLists(cats, custs);
        LPanel.SetLists(cats, custs);
        Recurring.SetLists(cats, custs);
        SCategories.Text = string.Join(Environment.NewLine, cats);
    }

    /// <summary>A task was saved/started/stopped/finished/deleted in one of the panels.</summary>
    void OnTaskChanged(int id) => AfterChange(id, sessionsOnly: false);

    bool _keepPanelText; // reselecting a row in the Time log must not reload its panel

    void AfterChange(int id, bool sessionsOnly)
    {
        RefreshRunning();
        // highlight the task the Queue panel shows, not the one changed on the Time log tab
        RefreshQueue(selectId: QPanel.Item?.Id ?? 0);
        RefreshUnassigned();
        _keepPanelText = sessionsOnly;
        try { RefreshLog(); } finally { _keepPanelText = false; }
        LoadLists();
        if (Reports.IsVisible) Reports.Refresh();
        // the time just logged is taken now on both strips
        QPanel.RefreshStrip(); LPanel.RefreshStrip();
        // keep the other panel in step if it shows the same task
        if (LPanel.Item?.Id == id) { if (sessionsOnly) LPanel.ReloadSessions(); else LPanel.Reload(); }
        if (QPanel.Item?.Id == id && id != 0) { if (sessionsOnly) QPanel.ReloadSessions(); else QPanel.Reload(); }
        RefreshPlay();
    }

    async void Tick(object? sender, EventArgs e)
    {
        if (_running != null) { RunClock.Text = Clock(_running.Duration); RunMeta.Text = RunningMeta(); }
        else RefreshPlay(); // follows whichever task is open in the Queue panel
        if (++_seconds % 60 != 0) return;

        // once a minute
        if (_running != null) { RefreshQueueTimesOnly(); RefreshLogTotals(); }
        RefreshTimeline(); // running block grows, "now" line moves
        if (MakeRecurring()) { RefreshQueue(); RefreshLog(); Recurring.Refresh(); } // a new day while WorkLog is open
        CheckReminder();
        await CheckBackup();
        _ = _inbox.ScanAsync();
    }

    /// <summary>Once a weekday, at the reminder time: how much of the 8h is missing and where the gaps are.</summary>
    void CheckReminder()
    {
        try
        {
            if (DayGaps.Due(DateTime.Now, DayTargetHours) is not { } msg) return;
            Say(msg);
            TheApp.Balloon(msg, onClick: () => { TheApp.ShowMain(); Tabs.SelectedIndex = 0; }); // Queue tab: the bar shows today
        }
        catch (Exception ex) { Say("Reminder check failed: " + ex.Message); }
    }

    async Task CheckBackup()
    {
        try
        {
            var msg = await BackupService.RunIfDueAsync();
            if (msg != null) { Say(msg); TheApp.Balloon(msg); LoadSettings(); }
        }
        catch (Exception ex) { Say("Backup check failed: " + ex.Message); }
    }

    /// <summary>Make today's (and missed days') recurring tasks. True if any were made.</summary>
    bool MakeRecurring()
    {
        try
        {
            var made = Repo.MakeRecurringTasks(DateTime.Today);
            if (made.Count == 0) return false;
            var msg = made.Count == 1 ? $"Recurring task made: {made[0]} (in Waiting)." : $"{made.Count} recurring tasks made (in Waiting): {string.Join(", ", made)}.";
            Say(msg);
            return true;
        }
        catch (Exception ex) { Say("Making recurring tasks failed: " + ex.Message); return false; }
    }

    static string Clock(TimeSpan t) => $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";

    bool _trayHintShown;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!TheApp.Exiting)
        {
            // X hides WorkLog to the hidden icons (^); tray menu → Exit closes it for real
            e.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                TheApp.Balloon("WorkLog is still running in the hidden icons (^). Click the icon to open it; right-click → Exit to close.");
            }
            return;
        }
        _tick.Stop();
        _inbox.Dispose();
        base.OnClosing(e);
    }

    // ================= timer =================
    string RunningMeta() => _running == null ? "" : string.Join("  ·  ", new[]
    {
        _running.WO is { } w ? "WO " + w : null, _running.Customer,
        "this session since " + _running.StartText,
        "total on this task " + Fmt.Hours(_runningBefore + _running.Duration),
    }.Where(s => s != null));

    void RefreshRunning()
    {
        _running = Repo.Running();
        var on = _running != null;
        _runningBefore = on ? Repo.LoggedBefore(_running!) : TimeSpan.Zero;
        RunDot.Fill = on ? (Brush)FindResource("Run") : new SolidColorBrush(Color.FromRgb(0x5E, 0x68, 0x75));
        RunTask.Text = on ? _running!.Task : "No timer running";
        RunMeta.Text = on ? RunningMeta() : "Set a task to Now, then press ▶ on it.";
        RunClock.Text = on ? Clock(_running!.Duration) : "0:00:00";
        StopBtn.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        TheApp.SetTray(_running?.Task);
        RefreshPlay();
        RefreshTimeline();
    }

    // ================= day timeline (header) =================
    /// <summary>Time log tab with one day picked: that day. Otherwise today.</summary>
    void RefreshTimeline()
    {
        if (Timeline == null || LCal == null) return;
        var day = Tabs.SelectedIndex == 1 && LogIsOneDay ? LogFrom : DateTime.Today;
        Timeline.Show(day, day == DateTime.Today ? $"Today, {day:ddd d MMM}" : day.ToString("ddd d MMM yyyy"));
    }

    /// <summary>A free spot in the header was clicked: choose a task and log that time.</summary>
    void LogGap(DateTime start, DateTime end)
    {
        try
        {
            var dlg = new QuickLogWindow(start, end) { Owner = this };
            if (dlg.ShowDialog() != true) return;
            AfterChange(dlg.TaskId, sessionsOnly: true); // keep what is typed in the open task
            Say("Session added.");
        }
        catch (Exception ex) { Error(ex, "Logging time"); }
    }

    /// <summary>A block in the header was clicked: open its task in the tab you are on (Queue if not the Time log).</summary>
    void OpenFromTimeline(int id)
    {
        if (Repo.GetQueueItem(id) is not { } q) return;
        if (Tabs.SelectedIndex == 1)
        {
            var row = (LogGrid.ItemsSource as IEnumerable<QueueItem>)?.FirstOrDefault(x => x.Id == id && x.WorkDate == Timeline.Day)
                   ?? (LogGrid.ItemsSource as IEnumerable<QueueItem>)?.FirstOrDefault(x => x.Id == id);
            if (row != null) { LogGrid.SelectedItem = row; LogGrid.ScrollIntoView(row); }
            else { LogGrid.SelectedItem = null; LPanel.Load(q); }
            return;
        }
        Tabs.SelectedIndex = 0;
        QPanel.Load(q);
        RefreshQueue(selectId: q.Id);
        RefreshPlay();
        Say("Opened from the day bar: " + q.Title);
    }

    /// <summary>Task the top ▶ would start: the one open in the Queue panel, if it is Now and no timer runs.</summary>
    QueueItem? PlayTarget => _running == null && QPanel.Item is { Status: "Now" } q ? q : null;

    void RefreshPlay()
    {
        var q = PlayTarget;
        PlayBtn.Visibility = q != null ? Visibility.Visible : Visibility.Collapsed;
        PlayBtn.ToolTip = q != null ? "Start timer on: " + q.Title : null;
        if (_running == null)
            RunMeta.Text = q != null ? $"Press ▶ Start to time: {q.Title}" : "Set a task to Now, then press ▶ on it.";
    }

    void Play_Click(object sender, RoutedEventArgs e)
    {
        if (PlayTarget is { } q) StartTask(q);
    }

    /// <summary>Start a new session on this task. Only tasks in Now can be timed; one timer at a time.</summary>
    void StartTask(QueueItem q)
    {
        if (q.Status != "Now") { Say("Change the status to Now first, then press Start."); return; }
        try
        {
            var now = DateTime.Now;
            now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
            Repo.StopRunning(now);
            Repo.InsertEntry(new TimeEntry
            {
                StartTime = now, QueueItemId = q.Id,
                Task = q.Title, WO = q.WO, Customer = q.Customer, Category = q.Category,
            });
            Say($"Started: {q.Title}");
            OnTaskChanged(q.Id);
            if (QPanel.Item?.Id == q.Id) QPanel.Reload();
        }
        catch (Exception ex) { Error(ex, "Starting the timer"); }
    }

    public void StopTimer()
    {
        try
        {
            if (_running == null) return;
            var task = _running.Task;
            var id = _running.QueueItemId ?? 0;
            var s = Repo.StopRunning(DateTime.Now); // rounded to 15 minutes
            var session = s?.Duration ?? TimeSpan.Zero;
            var total = id > 0 ? Fmt.Logged(Repo.Sessions(id)) : session;
            OnTaskChanged(id);
            if (QPanel.Item?.Id == id) QPanel.Reload();
            Say($"Stopped: {task}. This session {s?.StartText}–{s?.EndText} ({Fmt.Hours(session)}), total on this task {Fmt.Hours(total)}. " +
                "Saved on the task; it moves to the Time log when you mark it Done.");
        }
        catch (Exception ex) { Error(ex, "Stopping the timer"); }
    }

    void Stop_Click(object sender, RoutedEventArgs e) => StopTimer();

    // ================= queue (open tasks) =================
    void RefreshQueue(int? selectId = null)
    {
        try
        {
            var items = Repo.Queue(ShowDone.IsChecked == true);
            FillStats(items);
            var keep = selectId ?? (QueueGrid.SelectedItem as QueueItem)?.Id;
            _queueItems = items;
            var view = new ListCollectionView(items);
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(QueueItem.Status)));
            // With a GroupStyle and no rows WPF has nowhere to measure the columns and squashes them to 20 px
            // (the header then shows as "˥ \"). So the group headers are only switched on when there are tasks.
            _groupStyle ??= QueueGrid.GroupStyle.FirstOrDefault();
            QueueGrid.GroupStyle.Clear();
            if (items.Count > 0 && _groupStyle != null) QueueGrid.GroupStyle.Add(_groupStyle);
            // reloading the list is not a click: don't let it load another task into the panel
            _selectingQuietly = true;
            QueueGrid.ItemsSource = view;
            _selectingQuietly = false;
            QueueEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (keep is > 0)
            {
                var sel = items.FirstOrDefault(x => x.Id == keep);
                _selectingQuietly = true;
                QueueGrid.SelectedItem = sel;
                _selectingQuietly = false;
            }
        }
        catch (Exception ex) { Say("Loading the queue failed: " + ex.Message); }
    }

    bool _selectingQuietly;
    GroupStyle? _groupStyle;



    static void FillStats(List<QueueItem> items)
    {
        var stats = Repo.TaskStats();
        var notes = Repo.NoteCountByQueueItem();
        foreach (var q in items)
        {
            if (stats.TryGetValue(q.Id, out var s)) { q.Logged = s.Total; q.Days = s.Days; }
            q.NoteCount = notes.TryGetValue(q.Id, out var n) ? n : 0;
        }
    }

    /// <summary>Running timer: update the Time column without rebuilding the list.</summary>
    void RefreshQueueTimesOnly()
    {
        try
        {
            var stats = Repo.TaskStats();
            foreach (var q in _queueItems)
                if (stats.TryGetValue(q.Id, out var s)) { q.Logged = s.Total; q.Days = s.Days; }
            QueueGrid.Items.Refresh();
        }
        catch { }
    }

    void ShowDone_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) RefreshQueue(); }

    void QueueGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_selectingQuietly && QPanel.Item != null) return; // a refresh, not a click
        if (QueueGrid.SelectedItem is QueueItem q) QPanel.Load(q);
        RefreshPlay();
    }

    void QNew_Click(object sender, RoutedEventArgs e)
    {
        QueueGrid.SelectedItem = null;
        QPanel.Load(null);
        QPanel.FocusTitle();
    }

    void QRowToNow_Click(object sender, RoutedEventArgs e) => QuickStatus(sender, "Now");
    void QRowToNext_Click(object sender, RoutedEventArgs e) => QuickStatus(sender, "Next");

    void QuickStatus(object sender, string status)
    {
        if ((sender as FrameworkElement)?.DataContext is QueueItem q) SetTaskStatus(q.Id, status);
    }

    /// <summary>
    /// Quick Now / Next: sets the status (the task goes to the end of that group), selects it and shows it in the panel.
    /// Leaving Now stops its timer.
    /// </summary>
    public void SetTaskStatus(int id, string status)
    {
        try
        {
            if (status != "Now" && _running?.QueueItemId == id) Repo.StopRunning(DateTime.Now);
            Repo.SetQueueStatus(id, status);
            var q = Repo.GetQueueItem(id);
            if (q != null) QPanel.Load(q);
            OnTaskChanged(id);
            RefreshPlay();
            Say(status == "Now" ? $"{q?.Title} is Now. Press ▶ to start the timer." : $"{q?.Title} moved to the end of Next.");
        }
        catch (Exception ex) { Error(ex, "Changing the status"); }
    }

    void QUp_Click(object sender, RoutedEventArgs e) => QMove(-1);
    void QDown_Click(object sender, RoutedEventArgs e) => QMove(1);

    void QMove(int dir)
    {
        if (QueueGrid.SelectedItem is not QueueItem q) { Say("Select a task first."); return; }
        var group = _queueItems.Where(x => x.Status == q.Status).ToList();
        var i = group.FindIndex(x => x.Id == q.Id);
        var j = i + dir;
        if (q.Status == "Done" || j < 0 || j >= group.Count) return;
        try
        {
            Repo.SwapOrder(q, group[j]);
            RefreshQueue(selectId: q.Id);
        }
        catch (Exception ex) { Error(ex, "Moving the task"); }
    }

    // ----- notes from Claude that matched no task -----
    List<QueueItem> _taskChoices = [];

    void RefreshUnassigned()
    {
        try
        {
            var notes = Repo.UnassignedNotes();
            _taskChoices = Repo.Queue(true);
            Unassigned.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UnassignedHead.Text = notes.Count == 1
                ? "1 note is not linked to a task yet. Pick its task and press Attach."
                : $"{notes.Count} notes are not linked to a task yet. Pick their task and press Attach.";
            UnassignedList.ItemsSource = notes;
        }
        catch (Exception ex) { Say("Loading unlinked notes failed: " + ex.Message); }
    }

    void UnassignedCombo_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is ComboBox cb) cb.ItemsSource = _taskChoices;
    }

    void UnassignedAttach_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not Note n) return;
        var cb = (fe.Parent as Grid)?.Children.OfType<ComboBox>().FirstOrDefault();
        if (cb?.SelectedItem is not QueueItem q) { Say("Pick the task for this note first."); cb?.Focus(); return; }
        try
        {
            Repo.AssignNote(n.Id, q.Id);
            Say($"Note attached to: {q.Title}");
            OnTaskChanged(q.Id);
        }
        catch (Exception ex) { Error(ex, "Attaching the note"); }
    }

    void UnassignedDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not Note n) return;
        if (!Ask($"Delete this note?\n\n{n.Preview}")) return;
        try { Repo.DeleteNote(n.Id); RefreshUnassigned(); Say("Note deleted."); }
        catch (Exception ex) { Error(ex, "Deleting the note"); }
    }

    // ================= time log (finished tasks) =================
    // Period shown on the Time log = the days selected in the calendar (one day, or a range).
    DateTime LogFrom => LCal.SelectedDates.Count > 0 ? LCal.SelectedDates.Min().Date : DateTime.Today;
    DateTime LogTo => (LCal.SelectedDates.Count > 0 ? LCal.SelectedDates.Max().Date : DateTime.Today).AddDays(1); // exclusive
    bool LogIsOneDay => LogTo == LogFrom.AddDays(1);
    string _periodName = "";   // e.g. "this work week"; empty = picked in the calendar
    bool _settingPeriod;

    string PeriodText()
    {
        if (LogIsOneDay)
            return LogFrom == DateTime.Today ? "today" : LogFrom.ToString("dddd d MMMM yyyy");
        var range = LogFrom.Year == LogTo.AddDays(-1).Year
            ? $"{LogFrom:d MMM} – {LogTo.AddDays(-1):d MMM yyyy}"
            : $"{LogFrom:d MMM yyyy} – {LogTo.AddDays(-1):d MMM yyyy}";
        return _periodName == "" ? range : $"{_periodName} ({range})";
    }

    void RefreshLog()
    {
        try
        {
            var open = LShowOpen.IsChecked == true;
            var items = Repo.DoneTaskDaysInRange(LogFrom, LogTo, open);
            FillStats(items);
            var keepItem = LogGrid.SelectedItem as QueueItem;
            LogGrid.ItemsSource = items;
            LogEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            LogEmpty.Text = open ? "No tasks with time in this period."
                                 : "No finished tasks with time in this period.\nTasks appear here once they are marked Done.";
            LHead.Text = $"{(open ? "Tasks" : "Finished tasks")} worked on {PeriodText()}";
            // (not when the panel has moved on to another task, e.g. a fresh duplicate)
            if (keepItem != null && LPanel.Item?.Id == keepItem.Id) LogGrid.SelectedItem = items.FirstOrDefault(x => x.Id == keepItem.Id && x.WorkDate == keepItem.WorkDate);
            RefreshLogTotals();
            SyncFilter();

            // bold days in the calendar
            WorkDayConverter.Days = Repo.DaysWithDoneWork(new DateTime(2000, 1, 1), DateTime.Today.AddYears(5), open);
            DayColorConverter.Hours = Repo.Entries(new DateTime(2000, 1, 1), DateTime.Today.AddYears(5))
                .GroupBy(x => x.StartTime.Date).ToDictionary(g => g.Key, g => Sum(g));
            var st = LCal.CalendarDayButtonStyle;
            LCal.CalendarDayButtonStyle = null;
            LCal.CalendarDayButtonStyle = st;
            RefreshTimeline();
        }
        catch (Exception ex) { Say("Loading the time log failed: " + ex.Message); }
    }

    static DateTime WeekStart(DateTime d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)); // Monday

    void RefreshLogTotals()
    {
        try
        {
            var period = Repo.Entries(LogFrom, LogTo);
            var name = LogIsOneDay ? (LogFrom == DateTime.Today ? "Today" : LogFrom.ToString("ddd d MMM")) : "Period";
            var total = Sum(period);
            LDayTotal.Text = $"{name}: {Fmt.Hours(total)}";

            // target: 8h for a day; for a range 8h per weekday (Mon-Fri) in it. Under = red, reached = green.
            var weekdays = 0;
            for (var dd = LogFrom; dd < LogTo; dd = dd.AddDays(1))
                if (dd.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday) weekdays++;
            var target = TimeSpan.FromHours(DayTargetHours * (LogIsOneDay ? 1 : Math.Max(1, weekdays)));
            var brush = new SolidColorBrush(total >= target ? Color.FromRgb(0x05, 0x96, 0x69) : Color.FromRgb(0xD9, 0x2D, 0x20));
            LTarget.Text = $"{Fmt.Hours(total)} / {target.TotalHours:0}h";
            LTarget.Foreground = LDayTotal.Foreground = brush;
            LTarget.ToolTip = $"All time logged in this period (open + finished). Target {target.TotalHours:0}h = {DayTargetHours}h"
                              + (LogIsOneDay ? "." : $" × {Math.Max(1, weekdays)} weekdays.");
            if (LogIsOneDay)
            {
                var ws = WeekStart(LogFrom);
                LWeekTotal.Text = $"Week of {ws:d MMM}: {Fmt.Hours(Sum(Repo.Entries(ws, ws.AddDays(7))))}";
            }
            else
            {
                var days = period.Select(x => x.StartTime.Date).Distinct().Count();
                LWeekTotal.Text = $"{days} day{(days == 1 ? "" : "s")} with time";
            }
        }
        catch { }
    }

    static TimeSpan Sum(IEnumerable<TimeEntry> list) => Fmt.Logged(list); // overlapping sessions of a task count once

    const int DayTargetHours = 8;

    void LCal_SelectedDatesChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _settingPeriod) return;
        _periodName = ""; // picked by hand in the calendar
        LogGrid.SelectedItem = null;
        RefreshLog();
        LPanel.Load(null);
    }

    void LCal_DisplayDateChanged(object? sender, CalendarDateChangedEventArgs e) { }

    /// <summary>Period dropdown under the calendar.</summary>
    void LFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _syncingFilter) return;
        var tag = (LFilter.SelectedItem as ComboBoxItem)?.Tag as string;
        if (tag is null or "custom") return; // "picked in the calendar" just describes a hand-picked range
        var (from, to, name) = Fmt.Period(tag, DateTime.Today); // same periods as the Reports tab
        SetPeriod(from, to, name);
    }

    /// <summary>Select [from, to] (inclusive) in the calendar and show it.</summary>
    void SetPeriod(DateTime from, DateTime to, string name)
    {
        _settingPeriod = true;
        try
        {
            LCal.SelectedDates.Clear();
            if (from == to) LCal.SelectedDate = from;
            else LCal.SelectedDates.AddRange(from, to);
            LCal.DisplayDate = from;
        }
        finally { _settingPeriod = false; }
        _periodName = name;
        LogGrid.SelectedItem = null;
        RefreshLog();
        LPanel.Load(null);
    }

    bool _syncingFilter;

    /// <summary>Show in the dropdown which period is on screen.</summary>
    void SyncFilter()
    {
        var tag = _periodName switch
        {
            "today" => "today", "this work week" => "workweek", "this week" => "week", "last week" => "lastweek",
            "the last 2 weeks" => "last2weeks", "this month" => "month", "last month" => "lastmonth",
            _ => LogIsOneDay && LogFrom == DateTime.Today ? "today" : "custom",
        };
        _syncingFilter = true;
        LFilter.SelectedItem = LFilter.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == tag);
        _syncingFilter = false;
    }
    void LSideToggle_Click(object sender, RoutedEventArgs e) => SetSideHidden(LSide.Visibility == Visibility.Visible, save: true);

    void SetSideHidden(bool hidden, bool save)
    {
        LSide.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        LSideBtn.Content = hidden ? "▶" : "◀  Calendar";
        if (save) try { Repo.SetSetting("LogCalendarHidden", hidden ? "1" : "0"); } catch { }
    }

    bool _loadingShowOpen;

    void LShowOpen_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingShowOpen) return;
        try { Repo.SetSetting("LogShowOpen", LShowOpen.IsChecked == true ? "1" : "0"); } catch { }
        RefreshLog();
    }

    void LogGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_keepPanelText && LogGrid.SelectedItem is QueueItem q) LPanel.Load(q);
    }

    /// <summary>Everything worked on in the period (open and finished), for a timesheet.</summary>
    void CopyDay_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var entries = Repo.Entries(LogFrom, LogTo);
            var tasks = Repo.Queue(true).ToDictionary(q => q.Id);
            var sb = new StringBuilder();
            if (!LogIsOneDay) sb.AppendLine($"{PeriodText()}   total {Fmt.Hours(Sum(entries))}").AppendLine();
            foreach (var day in entries.GroupBy(x => x.StartTime.Date).OrderBy(g => g.Key))
            {
                sb.AppendLine($"{day.Key:dddd yyyy-MM-dd}   total {Fmt.Hours(Sum(day))}");
                foreach (var g in day.GroupBy(x => x.QueueItemId ?? 0).OrderBy(g => g.Min(x => x.StartTime)))
                {
                    tasks.TryGetValue(g.Key, out var q);
                    var title = q?.Title ?? g.First().Task;
                    var parts = new[] { q?.WO is { } w ? "WO " + w : null, q?.Customer, q?.Category }.Where(s => s != null);
                    var state = q?.Status == "Done" ? "" : "  (open)";
                    sb.AppendLine($"{Fmt.Hours(Sum(g)),-8} {title}{(parts.Any() ? "  [" + string.Join(" | ", parts) + "]" : "")}{state}");
                }
                if (!LogIsOneDay) sb.AppendLine();
            }
            if (entries.Count == 0) sb.AppendLine($"No time logged on {PeriodText()}.");
            Clipboard.SetText(sb.ToString());
            Say(LogIsOneDay ? "Day copied to clipboard." : "Period copied to clipboard.");
        }
        catch (Exception ex) { Error(ex, "Copying"); }
    }
    // ================= settings =================
    void LoadSettings()
    {
        SEmail.Text = Repo.GetSetting(BackupService.KeyEmail) ?? "";
        var stored = Repo.GetSetting(BackupService.KeyPassword);
        var pwd = Secret.Unprotect(stored);
        SPasswordState.Text = pwd != null ? "An app password is saved for this PC. Leave blank to keep it."
            : string.IsNullOrEmpty(stored) ? "No app password saved yet."
            : "The saved password came from another PC or Windows user. Enter it again here.";
        STime.Text = BackupService.BackupTime.ToString(@"hh\:mm");
        SLast.Text = Repo.GetSetting(BackupService.KeyLastResult) ?? "No backup yet.";
        _loadingReminder = true;
        SRemind.IsChecked = DayGaps.ReminderOn;
        SRemindTime.Text = DayGaps.ReminderTime.ToString(@"hh\:mm");
        _loadingReminder = false;
        LoadListAge();
    }

    bool _loadingListAge;

    void LoadListAge()
    {
        _loadingListAge = true;
        SDoneMonths.Text = TaskPicker.DoneMonths.ToString();
        SRecurringWeeks.Text = TaskPicker.RecurringWeeks.ToString();
        _loadingListAge = false;
    }

    /// <summary>Saved as you type, when it is a usable number.</summary>
    void SListAge_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loadingListAge || !IsLoaded) return;
        var months = sender == SDoneMonths;
        var max = months ? TaskPicker.MaxMonths : TaskPicker.MaxWeeks;
        if (!int.TryParse(((TextBox)sender).Text, out var n) || n < 1 || n > max) { Say($"Enter a whole number from 1 to {max}."); return; }
        try
        {
            Repo.SetSetting(months ? TaskPicker.KeyDoneMonths : TaskPicker.KeyRecurringWeeks, n.ToString());
            Say($"Log time list: {(months ? "finished" : "recurring")} tasks from the last {n} {(months ? "month" : "week")}{(n == 1 ? "" : "s")}.");
        }
        catch (Exception ex) { Error(ex, "Saving the setting"); }
    }

    void SListAge_LostFocus(object sender, RoutedEventArgs e) => LoadListAge(); // back to the saved number if not usable

    bool _loadingReminder;

    void SRemind_Changed(object sender, RoutedEventArgs e) => SaveReminder();

    void SaveReminder()
    {
        if (_loadingReminder || Fmt.ParseTime(SRemindTime.Text) is not { } t) return;
        try
        {
            var on = SRemind.IsChecked == true;
            Repo.SetSetting(DayGaps.KeyOn, on ? "1" : "0");
            Repo.SetSetting(DayGaps.KeyTime, t.ToString(@"hh\:mm"));
            if (t > DateTime.Now.TimeOfDay) Repo.SetSetting(DayGaps.KeyLast, null); // moved later: remind again today
            Say(on ? $@"Reminder on: weekdays at {t:hh\:mm} if under {DayTargetHours}h." : "Reminder off.");
        }
        catch (Exception ex) { Error(ex, "Saving the reminder"); }
    }

    bool SaveSettings()
    {
        var time = Fmt.ParseTime(STime.Text);
        if (time == null) { Say("Backup time should look like 18:00."); STime.Focus(); return false; }
        var email = Fmt.Clean(SEmail.Text);
        if (email != null && !email.Contains('@')) { Say("That email address doesn't look right."); SEmail.Focus(); return false; }
        try
        {
            Repo.SetSetting(BackupService.KeyEmail, email);
            Repo.SetSetting(BackupService.KeyTime, time.Value.ToString(@"hh\:mm"));
            if (SPassword.Password.Length > 0)
                Repo.SetSetting(BackupService.KeyPassword, Secret.Protect(SPassword.Password.Replace(" ", "")));
            SPassword.Clear();
            LoadSettings();
            return true;
        }
        catch (Exception ex) { Error(ex, "Saving settings"); return false; }
    }

    void SSave_Click(object sender, RoutedEventArgs e) { if (SaveSettings()) Say("Settings saved."); }

    async void STest_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveSettings()) return;
        var email = Repo.GetSetting(BackupService.KeyEmail);
        var pwd = Secret.Unprotect(Repo.GetSetting(BackupService.KeyPassword));
        if (email == null || pwd == null) { Say("Enter your Gmail address and app password first."); return; }
        Say("Sending test email…");
        try { await BackupService.SendAsync(email, pwd, null); Say($"Test email sent to {email}."); }
        catch (Exception ex) { Error(ex, "Sending the test email"); }
    }

    void SBackupNow_Click(object sender, RoutedEventArgs e) => BackupNow();

    public async void BackupNow()
    {
        Say("Backing up…");
        var msg = await BackupService.RunNowAsync();
        Say(msg);
        TheApp.Balloon(msg);
        LoadSettings();
    }

    void SRestore_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a WorkLog backup",
            Filter = "WorkLog backup (*.zip;*.bak)|*.zip;*.bak",
            InitialDirectory = Directory.Exists(BackupService.BackupDir) ? BackupService.BackupDir : Db.AppDir,
        };
        if (dlg.ShowDialog(this) != true) return;
        if (!Ask($"Replace ALL WorkLog data with this backup?\n\n{dlg.FileName}\n\nYour current data is backed up first, so you can undo this by restoring that file.")) return;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var msg = BackupService.Restore(dlg.FileName);
            QPanel.Load(null); LPanel.Load(null);
            LoadLists(); RefreshRunning(); RefreshQueue(); RefreshUnassigned(); RefreshLog(); LoadSettings();
            Say(msg);
            MessageBox.Show(this, msg, "WorkLog", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { Error(ex, "Restoring"); }
        finally { Mouse.OverrideCursor = null; }
    }

    void SCategories_Click(object sender, RoutedEventArgs e)
    {
        var names = SCategories.Text.Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        if (names.Count == 0) { Say("Keep at least one category."); return; }
        try { Repo.SaveCategories(names); LoadLists(); Say("Categories saved."); }
        catch (Exception ex) { Error(ex, "Saving categories"); }
    }

    static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    void SOpenFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(Db.AppDir);
    void SOpenInbox_Click(object sender, RoutedEventArgs e) => OpenFolder(InboxService.InboxDir);
    void SOpenBackups_Click(object sender, RoutedEventArgs e) => OpenFolder(BackupService.BackupDir);
}
