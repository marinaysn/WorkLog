using System.Windows;
using System.Windows.Controls;
using WorkLog.Data;

namespace WorkLog;

/// <summary>
/// Everything about one task: its fields, its timed sessions (with totals and days) and its notes.
/// Used on the Queue tab and on the Time log tab.
/// </summary>
public partial class TaskPanel : UserControl
{
    QueueItem? _item;
    TimeEntry? _session;
    Note? _note;

    /// <summary>Short message for the status line.</summary>
    public event Action<string>? Message;
    /// <summary>Something was saved; refresh lists. Argument: the task id (0 if deleted).</summary>
    public event Action<int>? Changed;
    /// <summary>User pressed Start on this task.</summary>
    public event Action<QueueItem>? StartRequested;
    /// <summary>Quick Now / Next button: (task id, new status).</summary>
    public event Action<int, string>? StatusRequested;

    /// <summary>A task was duplicated; argument: the copy. Raised before Changed.</summary>
    public event Action<QueueItem>? Duplicated;

    public QueueItem? Item => _item;

    public TaskPanel()
    {
        InitializeComponent();
        // 'Custom Code - MY - 2026-12-19 - WO-none
        InitNoteExtras();
        // '-- End Custom Code
        SStrip.Picked += (s, e) =>
        {
            SStart.Text = s.ToString(@"hh\:mm");
            SEnd.Text = e.ToString(@"hh\:mm");
            Say($@"Session time {s:hh\:mm} – {(e.TotalHours >= 24 ? "24:00" : e.ToString(@"hh\:mm"))}. Press + Add session (or Save session) to keep it.");
        };
        SStart.TimeChanged += RefreshStrip;
        SEnd.TimeChanged += RefreshStrip;
        SDate.SelectedDateChanged += (_, _) => DateChanged();
        Load(null);
    }

    public void SetLists(List<string> categories, List<string> customers)
    {
        Fill(TCategory, categories);
        Fill(TCustomer, customers);
    }

    static void Fill(ComboBox cb, List<string> items)
    {
        var text = cb.Text;
        cb.ItemsSource = items;
        cb.Text = text;
    }

    void Say(string m) => Message?.Invoke(m);
    Window? Owner => Window.GetWindow(this);

    bool Ask(string q) =>
        MessageBox.Show(Owner!, q, "WorkLog", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    void Error(Exception ex, string what)
    {
        Say($"{what} failed: {ex.Message}");
        MessageBox.Show(Owner!, $"{what} failed.\n\n{ex.Message}", "WorkLog", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // ================= task =================

    /// <summary>Show a task (or an empty form for a new one when null).</summary>
    public void Load(QueueItem? item, string defaultStatus = "Next")
    {
        _item = item == null ? null : Repo.GetQueueItem(item.Id) ?? item;
        var isNew = _item == null;
        Head.Text = isNew ? "New task" : _item!.Title;
        TTitle.Text = _item?.Title ?? "";
        SelectStatus(_item?.Status ?? defaultStatus);
        TWO.Text = _item?.WO ?? "";
        TCustomer.Text = _item?.Customer ?? "";
        TCategory.Text = _item?.Category ?? "";
        TDetails.Text = _item?.Notes ?? "";
        // 'Custom Code - MY - 2026-12-19 - WO-none
        TNext.Text = _item?.NextStep ?? "";
        // '-- End Custom Code

        StartBtn.Visibility = !isNew && _item!.Status == "Now" ? Visibility.Visible : Visibility.Collapsed; // only Now tasks can be timed
        ToNowBtn.Visibility = !isNew && _item!.Status == "Next" ? Visibility.Visible : Visibility.Collapsed;
        ToNextBtn.Visibility = StartBtn.Visibility;
        WaitingWarnText.Text = _item?.WaitingText ?? "";
        WaitingWarn.Visibility = _item?.WaitingTooLong == true ? Visibility.Visible : Visibility.Collapsed;
        DoneBtn.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
        DoneBtn.Content = _item?.Status == "Done" ? "↺  Reopen" : "✓  Done";
        DeleteBtn.Visibility = DuplicateBtn.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
        SessionsArea.Visibility = NotesArea.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;

        LoadSessions();
        LoadNotes();
        Totals.Foreground = (System.Windows.Media.Brush)FindResource(isNew ? "Muted" : "Accent");
        if (isNew) Totals.Text = "Fill in a title and press Save. Only the title is required.";
    }

    /// <summary>Reload sessions/totals of the current task (e.g. after the timer stopped).</summary>
    public void Reload()
    {
        if (_item != null) Load(_item);
    }

    /// <summary>Show new sessions without touching anything typed but not saved yet.</summary>
    public void ReloadSessions()
    {
        if (_item != null && SessionFields == _sessionClean) LoadSessions();
    }

    public void FocusTitle() => TTitle.Focus();

    void SelectStatus(string s) =>
        TStatus.SelectedItem = TStatus.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Content == s);

    string SelectedStatus => (TStatus.SelectedItem as ComboBoxItem)?.Content as string ?? "Next";

    QueueItem? SaveTask()
    {
        var title = Fmt.Clean(TTitle.Text);
        if (title == null) { Say("Title is needed."); TTitle.Focus(); return null; }
        var q = _item ?? new QueueItem();
        q.Title = title;
        q.Status = SelectedStatus;
        q.WO = Fmt.WO(TWO.Text);
        q.Customer = Fmt.Clean(TCustomer.Text);
        q.Category = Fmt.Clean(TCategory.Text);
        q.Notes = Fmt.Clean(TDetails.Text);
        // 'Custom Code - MY - 2026-12-19 - WO-none
        q.NextStep = Fmt.Clean(TNext.Text);
        // '-- End Custom Code
        try
        {
            if (q.Id == 0) q.Id = Repo.InsertQueue(q); else Repo.UpdateQueue(q);
            if (q.Status != "Now") StopIfRunningHere(q.Id); // leaving Now stops its timer
            // Save also keeps what was typed in the session / note boxes instead of wiping it
            var wasNew = _item == null;
            // 'Custom Code - MY - 2026-12-19 - WO-none
            // var pendingNote = !wasNew && NBody.Text.Trim() != _noteClean.Trim() && SaveNoteText();
            var pendingNote = !wasNew && NoteDirty && SaveNoteText();
            // '-- End Custom Code
            var sessionChanged = !wasNew && SessionFields != _sessionClean;
            if (!SavePendingSession())
            {
                // bad time: keep the boxes as typed so it can be fixed
                Head.Text = q.Title;
                Changed?.Invoke(q.Id);
                if (pendingNote) LoadNotes();
                Say("Task saved, but the session was not: " + (_sessionError ?? "check the Start / End times."));
                return _item;
            }
            Load(q);
            Changed?.Invoke(q.Id);
            Say("Task saved." + (sessionChanged ? " Session saved." : "") + (pendingNote ? " Note saved." : ""));
            return _item;
        }
        catch (Exception ex) { Error(ex, "Saving the task"); return null; }
    }

    void Save_Click(object sender, RoutedEventArgs e) => SaveTask();

    void Start_Click(object sender, RoutedEventArgs e)
    {
        var q = SaveTask();
        if (q != null) StartRequested?.Invoke(q);
    }

    void ToNow_Click(object sender, RoutedEventArgs e) => QuickStatus("Now");
    void ToNext_Click(object sender, RoutedEventArgs e) => QuickStatus("Next");

    void QuickStatus(string status)
    {
        // save typed changes first, then switch the status
        var q = SaveTask();
        if (q != null) StatusRequested?.Invoke(q.Id, status);
    }

    static void StopIfRunningHere(int id)
    {
        var r = Repo.Running();
        if (r?.QueueItemId == id) Repo.StopRunning(DateTime.Now);
    }

    void Done_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null) return;
        try
        {
            if (_item.Status == "Done")
            {
                Repo.SetQueueStatus(_item.Id, "Next");
                Say($"Reopened: {_item.Title}. It is back in the Queue (Next).");
            }
            else
            {
                StopIfRunningHere(_item.Id);
                Repo.SetQueueStatus(_item.Id, "Done");
                Say($"Done: {_item.Title}. It is now on the Time log tab.");
            }
            var id = _item.Id;
            Load(_item);
            Changed?.Invoke(id);
        }
        catch (Exception ex) { Error(ex, "Changing the status"); }
    }

    /// <summary>For recurring tasks: a fresh copy in Waiting, opened in this panel. Sessions and notes stay on the original.</summary>
    void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        var q = SaveTask(); // typed changes are kept on the original
        if (q == null || SessionFields != _sessionClean) return; // title or session not valid: message already shown
        try
        {
            var id = Repo.InsertQueue(new QueueItem
            {
                Title = q.Title, WO = q.WO, Customer = q.Customer, Category = q.Category, Notes = q.Notes, Status = "Waiting",
            });
            Load(Repo.GetQueueItem(id));
            Duplicated?.Invoke(_item!);
            Changed?.Invoke(id);
            Say($"Duplicated: {q.Title}. This is the copy, in Waiting. Add its day and time below.");
        }
        catch (Exception ex) { Error(ex, "Duplicating the task"); }
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null) return;
        var sessions = (SessionGrid.ItemsSource as List<TimeEntry>)?.Count ?? 0;
        var notes = (NoteList.ItemsSource as List<Note>)?.Count ?? 0;
        if (!Ask($"Delete this task?\n\n{_item.Title}\n\nIts {sessions} time session(s) and {notes} note(s) are deleted too.")) return;
        try
        {
            Repo.DeleteTaskCompletely(_item.Id);
            Say($"Deleted: {_item.Title}");
            Load(null);
            Changed?.Invoke(0);
        }
        catch (Exception ex) { Error(ex, "Deleting the task"); }
    }

    // ================= sessions =================
    void LoadSessions()
    {
        var list = _item == null ? [] : Repo.Sessions(_item.Id);
        SessionGrid.ItemsSource = list;
        SessionGrid.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoSessions.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_item != null)
        {
            var total = Fmt.Logged(list); // overlapping / duplicate sessions count once
            var days = list.Select(s => s.StartTime.Date).Distinct().Count();
            var parts = new List<string> { $"Total {Fmt.Hours(total)}", days == 1 ? "1 day" : $"{days} days" };
            if (list.Count > 0) parts.Add($"{list.Min(s => s.StartTime):d MMM} – {list.Max(s => s.StartTime):d MMM}");
            if (_item.Status == "Done" && _item.DoneAt != null) parts.Add($"done {_item.DoneAt:ddd d MMM}");
            else parts.Add(_item.Status);
            Totals.Text = string.Join("  ·  ", parts);
        }
        SessionNew();
    }

    void SessionNew()
    {
        _session = null;
        SessionGrid.SelectedItem = null;
        _settingDefaults = true;
        SDate.SelectedDate = DateTime.Today;
        _settingDefaults = false;
        SetDefaultTimes();
        SNote.Text = "";
        SSaveBtn.IsEnabled = SDeleteBtn.IsEnabled = false;
        _sessionClean = SessionFields;
        RefreshStrip();
    }

    bool _settingDefaults;
    string _defaultTimes = "";

    /// <summary>A new session starts on the first free hour of its day: after the day's last session, or the hour before now.</summary>
    void SetDefaultTimes()
    {
        var day = SDate.SelectedDate?.Date ?? DateTime.Today;
        var busy = BusyOn(day);
        var last = busy.Where(b => b.End <= day.AddHours(23)).Select(b => b.End).DefaultIfEmpty().Max();
        var start = last > day ? Fmt.RoundQuarter(last) : Fmt.RoundQuarter(DateTime.Now).AddHours(-1);
        if (start.Date != day) start = day.AddHours(8);
        // first free hour from there; if the rest of the day is full, from 07:00
        DateTime? found = null;
        foreach (var from in new[] { start, day.AddHours(7) })
        {
            for (var s = from; s <= day.AddHours(23) && found == null; s = s.AddMinutes(15))
                if (DayStrip.Clash(busy, s, s.AddHours(1)) == null) found = s;
            if (found != null) break;
        }
        var st = found ?? start;
        SStart.Text = st.ToString("HH:mm");
        SEnd.Text = st.AddHours(1).ToString("HH:mm");
        _defaultTimes = SStart.Text + "|" + SEnd.Text;
    }

    /// <summary>Sessions of every task on that day, except the one being edited. A running timer is taken up to now.</summary>
    List<DayStrip.Busy> BusyOn(DateTime day) => DayStrip.BusyOn(day, _session?.Id);

    public void RefreshStrip()
    {
        if (_item == null) return;
        var day = SDate.SelectedDate?.Date ?? DateTime.Today;
        var s = Fmt.ParseTime(SStart.Text);
        var e = Fmt.ParseTime(SEnd.Text);
        if (e != null && s != null && e <= s) e = e.Value.Add(TimeSpan.FromDays(1)); // ends at / after midnight
        SStrip.Show(day, BusyOn(day), s, e);
    }

    void DateChanged()
    {
        if (_settingDefaults) return;
        // a new session whose times weren't touched: move them to the first free hour of the new day
        if (_session == null && SStart.Text + "|" + SEnd.Text == _defaultTimes) SetDefaultTimes();
        RefreshStrip();
    }

    // session fields as loaded: anything else is an unsaved change
    string _sessionClean = "";
    string SessionFields => $"{SDate.SelectedDate:yyyy-MM-dd}|{SStart.Text.Trim()}|{SEnd.Text.Trim()}|{SNote.Text.Trim()}";

    /// <summary>
    /// Saves a session the user typed but did not add/save (e.g. then pressed the task's Save).
    /// True if there was nothing to save or it was saved; false (with a message) if the fields are not valid.
    /// </summary>
    bool SavePendingSession()
    {
        SStart.Commit(); SEnd.Commit();
        if (_item == null || SessionFields == _sessionClean) return true;
        var r = ReadSession(allowRunning: _session?.IsRunning ?? false);
        if (r == null) return false;
        if (_session == null)
            Repo.InsertEntry(new TimeEntry
            {
                StartTime = r.Value.start, EndTime = r.Value.end, QueueItemId = _item.Id,
                Task = _item.Title, WO = _item.WO, Customer = _item.Customer, Category = _item.Category,
                Note = Fmt.Clean(SNote.Text),
            });
        else
        {
            _session.StartTime = r.Value.start;
            _session.EndTime = r.Value.end;
            _session.Note = Fmt.Clean(SNote.Text);
            Repo.UpdateEntry(_session);
        }
        return true;
    }

    void SessionGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SessionGrid.SelectedItem is not TimeEntry t) return;
        _session = t;
        SDate.SelectedDate = t.StartTime.Date;
        SStart.Text = t.StartText;
        SEnd.Text = t.EndTime?.ToString("HH:mm") ?? "";
        SNote.Text = t.Note ?? "";
        SSaveBtn.IsEnabled = SDeleteBtn.IsEnabled = true;
        _sessionClean = SessionFields;
        RefreshStrip();
    }

    /// <summary>Reads the session fields; null (with a message) if not valid.</summary>
    string? _sessionError; // why the last ReadSession refused

    (DateTime start, DateTime? end)? ReadSession(bool allowRunning)
    {
        _sessionError = null;
        SStart.Commit(); SEnd.Commit(); // round typed times even if the cursor is still in the box
        var day = SDate.SelectedDate?.Date ?? DateTime.Today;
        var start = Fmt.ParseTime(SStart.Text);
        var endBlank = string.IsNullOrWhiteSpace(SEnd.Text);
        var end = Fmt.ParseTime(SEnd.Text);
        if (start == null) { Say("Session start should look like 09:30."); SStart.Focus(); return null; }
        if (endBlank && !allowRunning) { Say("Session end is needed, like 10:45."); SEnd.Focus(); return null; }
        if (!endBlank && end == null) { Say("Session end should look like 10:45."); SEnd.Focus(); return null; }
        var s = day + start.Value;
        DateTime? en = endBlank ? null : day + end!.Value;
        if (en != null && en <= s) en = en.Value.AddDays(1); // past midnight
        // taken time can't be used twice (the session being edited doesn't count)
        // unchanged times of a session being edited (e.g. only its note changed) are not checked again
        static DateTime Min(DateTime d) => d.AddTicks(-(d.Ticks % TimeSpan.TicksPerMinute));
        var sameTimes = _session != null && Min(_session.StartTime) == s && (_session.EndTime is { } oe ? Min(oe) == en : en == null);
        if (en != null && !sameTimes && DayStrip.Clash(BusyOn(day).Concat(BusyOn(day.AddDays(1))), s, en.Value) is { } c)
        {
            _sessionError = $"{c.Start:HH:mm} – {c.End:HH:mm} is taken by {c.Title}. Pick a free time (white on the strip).";
            Say(_sessionError);
            SStart.MarkBad(_sessionError);
            SEnd.MarkBad(_sessionError);
            RefreshStrip();
            return null;
        }
        return (s, en);
    }

    void SAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null) return;
        var r = ReadSession(allowRunning: false);
        if (r == null) return;
        try
        {
            Repo.InsertEntry(new TimeEntry
            {
                StartTime = r.Value.start, EndTime = r.Value.end, QueueItemId = _item.Id,
                Task = _item.Title, WO = _item.WO, Customer = _item.Customer, Category = _item.Category,
                Note = Fmt.Clean(SNote.Text),
            });
            Load(_item);
            Changed?.Invoke(_item.Id);
            Say("Session added.");
        }
        catch (Exception ex) { Error(ex, "Adding the session"); }
    }

    void SSave_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null || _session == null) return;
        var r = ReadSession(allowRunning: _session.IsRunning);
        if (r == null) return;
        try
        {
            _session.StartTime = r.Value.start;
            _session.EndTime = r.Value.end;
            _session.Note = Fmt.Clean(SNote.Text);
            Repo.UpdateEntry(_session);
            Load(_item);
            Changed?.Invoke(_item.Id);
            Say("Session saved.");
        }
        catch (Exception ex) { Error(ex, "Saving the session"); }
    }

    void SDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null || _session == null) return;
        if (!Ask($"Delete this session?\n\n{_session.DateText}  {_session.StartText}–{_session.EndText}  ({_session.DurationText})")) return;
        try
        {
            Repo.DeleteEntry(_session.Id);
            Load(_item);
            Changed?.Invoke(_item.Id);
            Say("Session deleted.");
        }
        catch (Exception ex) { Error(ex, "Deleting the session"); }
    }

    // ================= notes =================
    void LoadNotes()
    {
        var list = _item == null ? [] : Repo.NotesFor(_item.Id);
        // 'Custom Code - MY - 2026-12-19 - WO-none
        var counts = _item == null ? [] : Repo.ImageCounts(_item.Id);
        foreach (var n in list) n.ImageCount = counts.GetValueOrDefault(n.Id);
        // '-- End Custom Code
        NoteList.ItemsSource = list;
        NoteList.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoNotes.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NotesHead.Text = list.Count == 0 ? "Notes" : $"Notes ({list.Count})";
        NCopyAllBtn.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoteNew();
    }

    /// <summary>Empty editor for a new note.</summary>
    void NoteNew()
    {
        _note = null;
        NoteList.SelectedItem = null;
        NBody.Text = _noteClean = "";
        // 'Custom Code - MY - 2026-12-19 - WO-none
        ShowNoteExtras(null);
        // '-- End Custom Code
        NEditLabel.Text = "New note";
        NSaveBtn.Content = "Add note";
        NDeleteBtn.IsEnabled = false;
    }

    string _noteClean = ""; // editor text as loaded: anything else is unsaved

    void NoteList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NoteList.SelectedItem is not Note n) return;
        _note = n;
        NBody.Text = _noteClean = n.Body;
        // 'Custom Code - MY - 2026-12-19 - WO-none
        ShowNoteExtras(n);
        // '-- End Custom Code
        NEditLabel.Text = $"Editing the note of {n.CreatedAt:ddd d MMM HH:mm}";
        NSaveBtn.Content = "Save changes";
        NDeleteBtn.IsEnabled = true;
    }

    void NNew_Click(object sender, RoutedEventArgs e)
    {
        NoteNew();
        NBody.Focus();
    }

    /// <summary>Adds the editor text as a new note, or saves the edited note. False if nothing to save.</summary>
    bool SaveNoteText()
    {
        var body = NBody.Text.Trim();
        // 'Custom Code - MY - 2026-12-19 - WO-none
        // if (body.Length == 0) return false;
        // if (_note == null)
        //     Repo.InsertNote(new Note { Body = body, QueueItemId = _item!.Id, WO = _item.WO, Customer = _item.Customer, Source = "Me" });
        // else
        // {
        //     _note.Body = body;
        //     Repo.UpdateNote(_note);
        // }
        // an untouched template is not a note; a note with only screenshots is
        if (_note == null && body == NoteTypes.Template(SelectedType, _item?.WO, _item?.Customer).Trim()) body = "";
        if (body.Length == 0 && _images.Count == 0) return false;
        int noteId;
        if (_note == null)
            noteId = Repo.InsertNote(new Note { Body = body, Type = SelectedType, QueueItemId = _item!.Id, WO = _item.WO, Customer = _item.Customer, Source = "Me" });
        else
        {
            _note.Body = body;
            _note.Type = SelectedType;
            Repo.UpdateNote(_note);
            noteId = _note.Id;
        }
        foreach (var img in _images.Where(i => i.Id == 0)) img.Id = Repo.InsertImage(noteId, img.Data);
        // '-- End Custom Code
        return true;
    }

    void NSave_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null) return;
        // 'Custom Code - MY - 2026-12-19 - WO-none
        // if (NBody.Text.Trim().Length == 0)
        // {
        var untouched = _note == null && NBody.Text.Trim() == NoteTypes.Template(SelectedType, _item.WO, _item.Customer).Trim();
        if (_images.Count == 0 && (untouched || NBody.Text.Trim().Length == 0))
        {
        // '-- End Custom Code
            Say(_note == null ? "Type the note first." : "A note can't be empty. Use Delete note instead.");
            NBody.Focus();
            return;
        }
        try
        {
            var added = _note == null;
            SaveNoteText();
            LoadNotes();
            Changed?.Invoke(_item.Id);
            Say(added ? "Note added." : "Note saved.");
        }
        catch (Exception ex) { Error(ex, "Saving the note"); }
    }

    void NCopy_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Note n) return;
        Clipboard.SetText(n.Body);
        Say("Note copied.");
    }

    void NCopyAll_Click(object sender, RoutedEventArgs e)
    {
        if (NoteList.ItemsSource is not List<Note> list || list.Count == 0) return;
        // oldest first, so it reads in the order it happened
        Clipboard.SetText(string.Join(Environment.NewLine + Environment.NewLine,
            // 'Custom Code - MY - 2026-12-19 - WO-none
            // list.OrderBy(n => n.CreatedAt).Select(n => $"{n.CreatedAt:ddd d MMM yyyy HH:mm}{Environment.NewLine}{n.Body}")));
            list.OrderBy(n => n.CreatedAt).Select(n => $"{n.CreatedAt:ddd d MMM yyyy HH:mm}{(n.Type == null ? "" : "  " + n.Type)}{Environment.NewLine}{n.Body}")));
            // '-- End Custom Code
        Say($"{list.Count} notes copied.");
    }

    void NDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null || _note == null) return;
        if (!Ask("Delete this note?")) return;
        try
        {
            Repo.DeleteNote(_note.Id);
            LoadNotes();
            Changed?.Invoke(_item.Id);
            Say("Note deleted.");
        }
        catch (Exception ex) { Error(ex, "Deleting the note"); }
    }
}
