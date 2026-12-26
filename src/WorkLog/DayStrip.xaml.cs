using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WorkLog.Data;

namespace WorkLog;

/// <summary>
/// The sessions of one day as 15-minute slots. Taken slots (any task) are grey and can't be picked;
/// click a free slot (15 min) or drag across free slots to pick a time. A drag stops at the first taken slot.
/// </summary>
public partial class DayStrip : UserControl
{
    public record Busy(DateTime Start, DateTime End, string Title);

    /// <summary>User picked a free time on the strip (start, end).</summary>
    public event Action<TimeSpan, TimeSpan>? Picked;

    const int SlotMin = 15;
    int _firstHour = 7, _lastHour = 19;     // shown hours [first, last)
    string?[] _takenBy = [];                // per slot: who has it (null = free)
    List<Busy> _busy = [];
    TimeSpan? _selStart, _selEnd;           // what the Start / End boxes say
    int? _anchor, _dragEnd;                 // drag in progress (slot indexes)
    readonly List<Border> _cells = [];

    static readonly Brush Free = Brushes.White, Taken = Frozen(0xC9, 0xCE, 0xD6), Sel = Frozen(0x0A, 0x5C, 0xFF),
        SelLight = Frozen(0xBF, 0xD3, 0xFF), ClashBrush = Frozen(0xE6, 0x26, 0x1F), Line = Frozen(0xDD, 0xE1, 0xE6);

    static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    public DayStrip() => InitializeComponent();

    int Count => (_lastHour - _firstHour) * 60 / SlotMin;
    TimeSpan TimeOf(int slot) => TimeSpan.FromMinutes(_firstHour * 60 + slot * SlotMin);
    int SlotOf(TimeSpan t) => (int)Math.Floor((t.TotalMinutes - _firstHour * 60) / SlotMin);

    /// <summary>Show a day: sessions already there (the one being edited left out) and the time in the Start / End boxes.</summary>
    public void Show(DateTime day, IEnumerable<Busy> busy, TimeSpan? selStart, TimeSpan? selEnd)
    {
        day = day.Date;
        _busy = busy.Select(b => new Busy(b.Start < day ? day : b.Start, b.End > day.AddDays(1) ? day.AddDays(1) : b.End, b.Title))
                    .Where(b => b.End > b.Start).ToList();
        _selStart = selStart; _selEnd = selEnd;

        // 07:00-19:00, wider if something is outside
        _firstHour = 7; _lastHour = 19;
        foreach (var b in _busy)
        {
            _firstHour = Math.Min(_firstHour, (b.Start - day).Hours);
            _lastHour = Math.Max(_lastHour, (int)Math.Ceiling((b.End - day).TotalHours));
        }
        if (selStart is { } s) _firstHour = Math.Min(_firstHour, s.Hours);
        if (selEnd is { } e && selEnd > selStart) _lastHour = Math.Max(_lastHour, (int)Math.Ceiling(e.TotalHours));
        _lastHour = Math.Min(24, _lastHour);

        _takenBy = new string?[Count];
        for (var i = 0; i < Count; i++)
        {
            var a = day + TimeOf(i);
            var hit = _busy.FirstOrDefault(b => b.Start < a.AddMinutes(SlotMin) && b.End > a);
            if (hit != null) _takenBy[i] = $"{hit.Title}  {hit.Start:HH:mm}–{hit.End:HH:mm}";
        }
        Build();
        Paint();
    }

    void Build()
    {
        Slots.Children.Clear();
        Slots.ColumnDefinitions.Clear();
        _cells.Clear();
        for (var i = 0; i < Count; i++) Slots.ColumnDefinitions.Add(new ColumnDefinition());
        for (var h = _firstHour; h < _lastHour; h++)
        {
            var label = new TextBlock { Text = h.ToString("00"), FontSize = 11, Foreground = Brushes.Gray, Margin = new Thickness(1, 0, 0, 1) };
            Grid.SetColumn(label, (h - _firstHour) * 4);
            Grid.SetColumnSpan(label, 4);
            Slots.Children.Add(label);
        }
        for (var i = 0; i < Count; i++)
        {
            var c = new Border
            {
                BorderBrush = Line,
                // a darker line on the hour
                BorderThickness = new Thickness(i % 4 == 0 ? 1 : 0.5, 1, i == Count - 1 ? 1 : 0, 1),
                ToolTip = _takenBy[i] ?? TimeOf(i).ToString(@"hh\:mm"),
                Cursor = _takenBy[i] != null ? Cursors.No : Cursors.Hand,
            };
            Grid.SetRow(c, 1);
            Grid.SetColumn(c, i);
            Slots.Children.Add(c);
            _cells.Add(c);
        }
    }

    (int a, int b)? Selection()
    {
        if (_anchor is { } x && _dragEnd is { } y) return (Math.Min(x, y), Math.Max(x, y));
        if (_selStart is { } s && _selEnd is { } e && e > s) return (SlotOf(s), SlotOf(e - TimeSpan.FromTicks(1)));
        return null;
    }

    void Paint()
    {
        var sel = Selection();
        var clash = false;
        for (var i = 0; i < _cells.Count; i++)
        {
            var inSel = sel is { } r && i >= r.a && i <= r.b;
            var taken = _takenBy[i] != null;
            if (inSel && taken) clash = true;
            _cells[i].Background = inSel ? (taken ? ClashBrush : _anchor != null ? SelLight : Sel) : taken ? Taken : Free;
        }
        if (_anchor is { } a2 && _dragEnd is { } d2)
            Info.Text = RangeText(TimeOf(Math.Min(a2, d2)), TimeOf(Math.Max(a2, d2) + 1));
        else if (_selStart is { } s && _selEnd is { } e && e > s)
            Info.Text = RangeText(s, e) + (clash ? "  — overlaps a taken time" : "");
        else Info.Text = "Pick a time: click or drag over the white slots";
        Info.Foreground = clash ? ClashBrush : (Brush)FindResource("Ink");
    }

    static string RangeText(TimeSpan s, TimeSpan e) => $@"{s:hh\:mm} – {(e.TotalHours >= 24 ? "24:00" : e.ToString(@"hh\:mm"))}  ({Fmt.Hours(e - s)})";

    int SlotAt(MouseEventArgs e)
    {
        var x = e.GetPosition(Slots).X;
        return Math.Clamp((int)(x / Math.Max(1, Slots.ActualWidth) * Count), 0, Count - 1);
    }

    /// <summary>From the anchor towards the slot under the mouse, stopping before the first taken slot.</summary>
    int Reach(int anchor, int to)
    {
        var step = to >= anchor ? 1 : -1;
        var last = anchor;
        for (var i = anchor + step; step > 0 ? i <= to : i >= to; i += step)
        {
            if (_takenBy[i] != null) break;
            last = i;
        }
        return last;
    }

    void Slots_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var i = SlotAt(e);
        if (_takenBy[i] != null) { Info.Text = "Taken: " + _takenBy[i]; Info.Foreground = ClashBrush; return; }
        _anchor = _dragEnd = i;
        Slots.CaptureMouse();
        Paint();
    }

    void Slots_MouseMove(object sender, MouseEventArgs e)
    {
        var i = SlotAt(e);
        if (_anchor is { } a)
        {
            _dragEnd = Reach(a, i);
            Paint();
        }
        else if (e.LeftButton == MouseButtonState.Released)
        {
            Info.Text = _takenBy[i] != null ? "Taken: " + _takenBy[i] : $@"{TimeOf(i):hh\:mm}  free — click or drag";
            Info.Foreground = _takenBy[i] != null ? ClashBrush : (Brush)FindResource("Ink");
        }
    }

    void Slots_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_anchor is not { } a || _dragEnd is not { } d) return;
        Slots.ReleaseMouseCapture();
        _anchor = _dragEnd = null;
        PickSlots(Math.Min(a, d), Math.Max(a, d));
    }

    void Slots_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_anchor == null) Paint();
    }

    void PickSlots(int a, int b)
    {
        _selStart = TimeOf(a);
        _selEnd = TimeOf(b + 1);
        Paint();
        Picked?.Invoke(_selStart.Value, _selEnd.Value); // 24:00 shows as 00:00 = midnight
    }

    /// <summary>Same as a drag from <paramref name="from"/> towards <paramref name="to"/> (stops at a taken slot). False if the start is taken.</summary>
    public bool Pick(TimeSpan from, TimeSpan to)
    {
        var a = SlotOf(from);
        if (a < 0 || a >= Count || _takenBy[a] != null) return false;
        var b = Reach(a, Math.Clamp(to > from ? SlotOf(to - TimeSpan.FromTicks(1)) : SlotOf(to), 0, Count - 1));
        PickSlots(Math.Min(a, b), Math.Max(a, b));
        return true;
    }

    /// <summary>Sessions of every task on that day, except one being edited. A running timer is taken up to now.</summary>
    public static List<Busy> BusyOn(DateTime day, int? exceptId = null)
    {
        try
        {
            var titles = Repo.Queue(true).ToDictionary(q => q.Id, q => q.Title);
            return Repo.Entries(day.AddDays(-1), day.AddDays(1))
                .Where(e => e.Id != exceptId)
                .Select(e => new Busy(e.StartTime, e.EndTime ?? DateTime.Now,
                    e.QueueItemId is { } q && titles.TryGetValue(q, out var t) ? t : e.Task))
                .Where(b => b.End > day && b.Start < day.AddDays(1)).ToList();
        }
        catch { return []; }
    }

    /// <summary>A session in the list taken by another one, or null if [start, end) is free.</summary>
    public static Busy? Clash(IEnumerable<Busy> busy, DateTime start, DateTime end) =>
        busy.FirstOrDefault(b => b.Start < end && b.End > start);
}
