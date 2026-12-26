using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WorkLog.Data;
using WorkLog.Services;

namespace WorkLog;

/// <summary>Log time from a free spot in the day bar: make a new task, or find one, adjust the time, add.</summary>
public partial class QuickLogWindow : Window
{
    readonly DateTime _day;
    readonly List<QueueItem> _tasks;
    readonly List<TimeEntry> _entries;
    readonly List<string> _recurring;
    readonly int _months = TaskPicker.DoneMonths, _weeks = TaskPicker.RecurringWeeks;

    /// <summary>Task the session was added to (after <see cref="Save"/> or + New task).</summary>
    public int TaskId { get; private set; }

    public QuickLogWindow(DateTime start, DateTime end)
    {
        InitializeComponent();
        _day = start.Date;
        Head.Text = $"Log time on {_day:ddd d MMM}";
        StartBox.Text = start.ToString("HH:mm");
        EndBox.Text = end.ToString("HH:mm");

        _tasks = Repo.Queue(true);
        _entries = Repo.Entries(new DateTime(2000, 1, 1), DateTime.Today.AddYears(5));
        _recurring = Repo.RecurringTasks().Select(t => t.Title).ToList();
        FillList();

        Strip.Picked += (s, e) => { StartBox.Text = s.ToString(@"hh\:mm"); EndBox.Text = e.ToString(@"hh\:mm"); };
        StartBox.TimeChanged += RefreshStrip;
        EndBox.TimeChanged += RefreshStrip;
        RefreshStrip();
        Loaded += (_, _) => SearchBox.Focus();
    }

    void FillList()
    {
        var keep = (TaskList.SelectedItem as TaskPicker.Choice)?.Task.Id;
        var search = Fmt.Clean(SearchBox.Text);
        var list = TaskPicker.Find(search, _day, DateTime.Today, _tasks, _entries, _recurring, _months, _weeks);
        TaskList.ItemsSource = list;
        TaskList.SelectedItem = list.FirstOrDefault(c => c.Task.Id == keep);
        ListHint.Text = list.Count == 0 && search != null ? "Nothing found. Press + New task to create it."
            : $"All open tasks. Finished tasks: last {_months} month{(_months == 1 ? "" : "s")}, repeated ones: last {_weeks} week{(_weeks == 1 ? "" : "s")} (Settings).";
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => FillList();

    void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // ↓ ↑ choose in the list without leaving the box
        if (e.Key is not (Key.Down or Key.Up) || TaskList.Items.Count == 0) return;
        TaskList.SelectedIndex = Math.Clamp(TaskList.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, TaskList.Items.Count - 1);
        TaskList.ScrollIntoView(TaskList.SelectedItem);
        e.Handled = true;
    }

    void TaskList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var copy = TaskList.SelectedItem is TaskPicker.Choice { MakeCopy: true };
        if (copy && CopyArea.Visibility != Visibility.Visible)
            CopyStatus.Text = TaskPicker.DefaultStatus(_day + (Fmt.ParseTime(EndBox.Text) ?? TimeSpan.Zero));
        CopyArea.Visibility = copy ? Visibility.Visible : Visibility.Hidden;
    }

    void RefreshStrip()
    {
        var s = Fmt.ParseTime(StartBox.Text);
        var e = Fmt.ParseTime(EndBox.Text);
        if (s != null && e != null && e <= s) e = e.Value.Add(TimeSpan.FromDays(1));
        Strip.Show(_day, DayStrip.BusyOn(_day), s, e);
    }

    bool Refuse(string why)
    {
        Problem.Text = why;
        Problem.Visibility = Visibility.Visible;
        return false;
    }

    /// <summary>Add the session. False (with the reason shown) if something is missing or the time is taken.</summary>
    public bool Save()
    {
        if (TaskList.SelectedItem is not TaskPicker.Choice c) return Refuse("Choose a task in the list, or press + New task.");
        try
        {
            if (TaskPicker.ReadTime(_day, StartBox, EndBox, out var s, out var e) is { } why) return Refuse(why);
            if (c.MakeCopy)
                TaskId = TaskPicker.AddTask(new QueueItem
                {
                    Title = c.Task.Title, WO = c.Task.WO, Customer = c.Task.Customer, Category = c.Task.Category, Notes = c.Task.Notes,
                    Status = (CopyStatus.SelectedItem as ComboBoxItem)?.Content as string ?? "Waiting",
                }, s, e, NoteBox.Text);
            else
            {
                TaskPicker.AddSession(c.Task, s, e, NoteBox.Text);
                TaskId = c.Task.Id;
            }
            return true;
        }
        catch (Exception ex) { return Refuse("Adding the session failed: " + Fmt.FullMessage(ex)); }
    }

    void Add_Click(object sender, RoutedEventArgs e) { if (Save()) DialogResult = true; }

    /// <summary>The New task window with the time, note and typed text carried over.</summary>
    public NewTaskWindow MakeNewTask()
    {
        StartBox.Commit(); EndBox.Commit();
        return new NewTaskWindow(_day, StartBox.Text, EndBox.Text, SearchBox.Text, NoteBox.Text);
    }

    void New_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = MakeNewTask();
            dlg.Owner = this;
            if (dlg.ShowDialog() != true) return;
            TaskId = dlg.TaskId;
            DialogResult = true;
        }
        catch (Exception ex) { Refuse("Opening the new task window failed: " + Fmt.FullMessage(ex)); }
    }
}
