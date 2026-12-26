using System.Windows;
using System.Windows.Controls;
using WorkLog.Data;
using WorkLog.Services;

namespace WorkLog;

/// <summary>New task with its first session, saved together.</summary>
public partial class NewTaskWindow : Window
{
    readonly DateTime _day;
    public int TaskId { get; private set; }

    public NewTaskWindow(DateTime day, string start, string end, string title, string note)
    {
        InitializeComponent();
        _day = day.Date;
        Head.Text = $"New task with time on {_day:ddd d MMM}";
        CategoryBox.ItemsSource = Repo.Categories();
        CustomerBox.ItemsSource = Repo.Customers();
        TitleBox.Text = title.Trim();
        StartBox.Text = start;
        EndBox.Text = end;
        NoteBox.Text = note;
        StatusBox.Text = TaskPicker.DefaultStatus(_day + (Fmt.ParseTime(end) ?? TimeSpan.Zero));
        Loaded += (_, _) => { TitleBox.Focus(); TitleBox.CaretIndex = TitleBox.Text.Length; };
    }

    bool Refuse(string why)
    {
        Problem.Text = why;
        Problem.Visibility = Visibility.Visible;
        return false;
    }

    /// <summary>Save the task and its session. False (with the reason shown) if something is missing or the time is taken.</summary>
    public bool Save()
    {
        if (Fmt.Clean(TitleBox.Text) is not { } title) { TitleBox.Focus(); return Refuse("Title is needed."); }
        try
        {
            if (TaskPicker.ReadTime(_day, StartBox, EndBox, out var s, out var e) is { } why) return Refuse(why);
            TaskId = TaskPicker.AddTask(new QueueItem
            {
                Title = title, WO = Fmt.WO(WOBox.Text), Customer = Fmt.Clean(CustomerBox.Text), Category = Fmt.Clean(CategoryBox.Text),
                Status = (StatusBox.SelectedItem as ComboBoxItem)?.Content as string ?? "Waiting",
            }, s, e, NoteBox.Text);
            return true;
        }
        catch (Exception ex) { return Refuse("Saving failed: " + Fmt.FullMessage(ex)); }
    }

    void Save_Click(object sender, RoutedEventArgs e) { if (Save()) DialogResult = true; }
}
