// 'Custom Code - MY - 2026-12-22 - WO-none (new file)
using System.Windows;
using System.Windows.Input;
using WorkLog.Data;

namespace WorkLog;

/// <summary>Everything about one task, read-only: fields, all time sessions and every note in full.</summary>
public partial class TaskDetailsWindow : Window
{
    public record NoteView(Note Note, List<NoteImage> Images)
    {
        public string Head => string.Join("  ·  ", new[] { Note.CreatedAt.ToString("ddd d MMM yyyy HH:mm"), Note.Type, Note.Source }.Where(x => !string.IsNullOrEmpty(x)));
        public Visibility TitleVisibility => string.IsNullOrEmpty(Note.Title) ? Visibility.Collapsed : Visibility.Visible;
    }

    readonly int _id;

    /// <summary>"Open in Queue to edit" was pressed (task id).</summary>
    public event Action<int>? EditRequested;

    public TaskDetailsWindow(QueueItem q)
    {
        InitializeComponent();
        _id = q.Id;
        Title = "Task details: " + q.Title;
        DTitle.Text = q.Title;
        DWO.Text = q.WO ?? "–";
        DCustomer.Text = q.Customer ?? "–";
        DCategory.Text = q.Category ?? "–";
        DStatus.Text = q.Status == "Done" && q.DoneAt != null ? $"Done ({q.DoneAt:ddd d MMM yyyy})" : q.Status;
        DNext.Text = q.NextStep ?? "";
        NextArea.Visibility = q.NextStep == null ? Visibility.Collapsed : Visibility.Visible;
        DDetails.Text = q.Notes ?? "";
        DetailsArea.Visibility = q.Notes == null ? Visibility.Collapsed : Visibility.Visible;

        var sessions = Repo.Sessions(q.Id).OrderByDescending(s => s.StartTime).ToList();
        var days = sessions.Select(s => s.StartTime.Date).Distinct().Count();
        DTotals.Text = $"Total {Fmt.Hours(Fmt.Logged(sessions))}  ·  {days} day{(days == 1 ? "" : "s")}" // overlapping sessions count once
            + (sessions.Count == 0 ? "" : $"  ·  {sessions[^1].StartTime:d MMM yyyy} – {sessions[0].StartTime:d MMM yyyy}");
        SessionsHead.Text = sessions.Count == 0 ? "No time sessions" : $"Time sessions ({sessions.Count})";
        DSessions.ItemsSource = sessions;
        DSessions.Visibility = sessions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var notes = Repo.NotesFor(q.Id).OrderBy(n => n.CreatedAt).ThenBy(n => n.Id).Select(n => new NoteView(n, Repo.Images(n.Id))).ToList();
        NotesHead.Text = notes.Count == 0 ? "No notes" : $"Notes ({notes.Count})";
        DNotes.ItemsSource = notes;
    }

    // the grid would keep the mouse wheel for itself: always scroll the whole window
    void Scroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    void Image_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is NoteImage i) TaskPanel.ShowScreenshot(i, this);
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Edit_Click(object sender, RoutedEventArgs e)
    {
        Close();
        EditRequested?.Invoke(_id);
    }
}
// '-- End Custom Code
