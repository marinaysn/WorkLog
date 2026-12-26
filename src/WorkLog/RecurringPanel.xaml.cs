using System.Windows;
using System.Windows.Controls;
using WorkLog.Data;

namespace WorkLog;

/// <summary>Settings: the list of recurring tasks (stand-ups, weekly meetings) and a form to add / change one.</summary>
public partial class RecurringPanel : UserControl
{
    RecurringTask? _item;

    /// <summary>Short message for the status line.</summary>
    public event Action<string>? Message;
    /// <summary>A template was saved: tasks may have been made, refresh the lists.</summary>
    public event Action? Changed;

    public RecurringPanel()
    {
        InitializeComponent();
        New();
    }

    void Say(string m) => Message?.Invoke(m);

    public void SetLists(List<string> categories, List<string> customers)
    {
        foreach (var (cb, items) in new[] { (RCategory, categories), (RCustomer, customers) })
        {
            var text = cb.Text;
            cb.ItemsSource = items;
            cb.Text = text;
        }
    }

    public void Refresh()
    {
        try
        {
            var keep = _item?.Id;
            var list = Repo.RecurringTasks();
            RGrid.ItemsSource = list;
            RGrid.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            REmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (keep != null) RGrid.SelectedItem = list.FirstOrDefault(x => x.Id == keep);
        }
        catch (Exception ex) { Say("Loading recurring tasks failed: " + ex.Message); }
    }

    IEnumerable<CheckBox> DayBoxes => RDays.Children.OfType<CheckBox>();

    void New()
    {
        _item = null;
        RGrid.SelectedItem = null;
        Show(new RecurringTask { StartTime = TimeSpan.FromHours(8.25), EndTime = TimeSpan.FromHours(8.5), Category = "Meeting" });
    }

    void Show(RecurringTask t)
    {
        RHead.Text = _item == null ? "New recurring task" : "Change: " + t.Title;
        RTitle.Text = t.Title;
        RWO.Text = t.WO ?? "";
        RCustomer.Text = t.Customer ?? "";
        RCategory.Text = t.Category ?? "";
        RDetails.Text = t.Notes ?? "";
        RStart.Text = t.StartTime.ToString(@"hh\:mm");
        REnd.Text = t.EndTime.ToString(@"hh\:mm");
        foreach (var cb in DayBoxes) cb.IsChecked = t.Days.Contains((string)cb.Tag);
        RPaused.IsChecked = t.Paused;
        RSaveBtn.Content = _item == null ? "Add" : "Save";
        RDeleteBtn.IsEnabled = _item != null;
    }

    void RGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RGrid.SelectedItem is not RecurringTask t) return;
        _item = t;
        Show(t);
    }

    void RNew_Click(object sender, RoutedEventArgs e)
    {
        New();
        RTitle.Focus();
    }

    void RSave_Click(object sender, RoutedEventArgs e)
    {
        var title = Fmt.Clean(RTitle.Text);
        if (title == null) { Say("Title is needed."); RTitle.Focus(); return; }
        RStart.Commit(); REnd.Commit();
        var start = Fmt.ParseTime(RStart.Text);
        var end = Fmt.ParseTime(REnd.Text);
        if (start == null) { Say("Start should look like 08:15."); RStart.Focus(); return; }
        if (end == null) { Say("End should look like 08:30."); REnd.Focus(); return; }
        var days = string.Concat(DayBoxes.Where(cb => cb.IsChecked == true).Select(cb => (string)cb.Tag));
        if (days.Length == 0) { Say("Pick at least one day."); return; }

        var t = _item ?? new RecurringTask();
        var wasPaused = _item?.Paused == true;
        t.Title = title;
        t.WO = Fmt.WO(RWO.Text);
        t.Customer = Fmt.Clean(RCustomer.Text);
        t.Category = Fmt.Clean(RCategory.Text);
        t.Notes = Fmt.Clean(RDetails.Text);
        t.StartTime = start.Value;
        t.EndTime = end.Value;
        t.Days = days;
        t.Paused = RPaused.IsChecked == true;
        // back from a pause: start again today (unless today's was already made before the pause)
        if (wasPaused && !t.Paused && t.LastCreated >= DateTime.Today)
            t.LastCreated = Repo.HasTaskSession(t.Title, DateTime.Today) ? DateTime.Today : DateTime.Today.AddDays(-1);
        try
        {
            var isNew = t.Id == 0;
            if (isNew) t.Id = Repo.InsertRecurring(t); else Repo.UpdateRecurring(t);
            _item = t;
            var made = Repo.MakeRecurringTasks(DateTime.Today);
            Refresh();
            Show(Repo.RecurringTasks().FirstOrDefault(x => x.Id == t.Id) ?? t);
            Changed?.Invoke();
            Say((isNew ? "Recurring task added." : "Recurring task saved.")
                + (made.Count > 0 ? " Made: " + string.Join(", ", made) + " (in Waiting)." : " Tasks already made are not changed."));
        }
        catch (Exception ex)
        {
            Say("Saving the recurring task failed: " + ex.Message);
            MessageBox.Show(Window.GetWindow(this)!, "Saving the recurring task failed.\n\n" + Fmt.FullMessage(ex), "WorkLog", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void RDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null) return;
        if (MessageBox.Show(Window.GetWindow(this)!, $"Delete the recurring task?\n\n{_item.Title}  ({_item.DaysText} {_item.TimeText})\n\nNo new tasks will be made. Tasks already made stay.",
                "WorkLog", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            Repo.DeleteRecurring(_item.Id);
            Say($"Recurring task deleted: {_item.Title}");
            New();
            Refresh();
        }
        catch (Exception ex) { Say("Deleting the recurring task failed: " + ex.Message); }
    }
}
