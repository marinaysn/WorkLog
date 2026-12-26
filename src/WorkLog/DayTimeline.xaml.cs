using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WorkLog.Data;
using WorkLog.Services;

namespace WorkLog;

/// <summary>
/// The sessions of one day as coloured blocks (a colour per task). Overlapping sessions go on separate rows.
/// Hover a block for the task and its times; click it to open the task.
/// </summary>
public partial class DayTimeline : UserControl
{
    public record Block(int TaskId, string Title, string? WO, DateTime Start, DateTime End, bool Running, int Lane)
    {
        public string Tip => $"{Title}{(WO is { } w ? "  ·  WO " + w : "")}\n{Start:HH:mm} – {(Running ? "now (running)" : End.ToString("HH:mm"))}  ({Fmt.Hours(End - Start)})";
    }

    /// <summary>A block was clicked: open this task.</summary>
    public event Action<int>? TaskClicked;

    /// <summary>A free spot was clicked: log time there (start, end).</summary>
    public event Action<DateTime, DateTime>? GapClicked;

    public DateTime Day { get; private set; } = DateTime.Today;
    public List<Block> Items { get; private set; } = [];
    int _firstHour = 7, _lastHour = 19, _lanes = 1;
    string _head = "";
    Border? _gapMark;

    // readable on the dark header, neighbours differ
    static readonly Color[] Palette =
    [
        Color.FromRgb(0x4C, 0x9A, 0xFF), Color.FromRgb(0xF5, 0x9E, 0x0B), Color.FromRgb(0x10, 0xB9, 0x81), Color.FromRgb(0xEC, 0x48, 0x99),
        Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0x06, 0xB6, 0xD4), Color.FromRgb(0xEF, 0x44, 0x44), Color.FromRgb(0x84, 0xCC, 0x16),
        Color.FromRgb(0xF9, 0x73, 0x16), Color.FromRgb(0xA7, 0x8B, 0xFA),
    ];
    readonly Dictionary<int, Color> _colors = [];

    /// <summary>Same task, same colour while WorkLog is open.</summary>
    public Color ColorOf(int taskId)
    {
        if (!_colors.TryGetValue(taskId, out var c)) _colors[taskId] = c = Palette[_colors.Count % Palette.Length];
        return c;
    }

    public DayTimeline()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Layout();
    }

    /// <summary>Load a day's sessions (all tasks) and draw them.</summary>
    public void Show(DateTime day, string label)
    {
        Day = day.Date;
        try
        {
            var tasks = Repo.Queue(true).ToDictionary(q => q.Id);
            var from = Day; var to = Day.AddDays(1);
            var list = Repo.Entries(Day.AddDays(-1), Day.AddDays(1))
                .Select(e => (e, end: e.EndTime ?? DateTime.Now))
                .Where(x => x.end > from && x.e.StartTime < to)
                .OrderBy(x => x.e.StartTime).ToList();

            // greedy rows: a session goes on the first row that is free at its start
            var laneEnds = new List<DateTime>();
            Items = [];
            foreach (var (e, end) in list)
            {
                var s = e.StartTime < from ? from : e.StartTime;
                var en = end > to ? to : end;
                var lane = laneEnds.FindIndex(x => x <= s);
                if (lane < 0) { lane = laneEnds.Count; laneEnds.Add(en); } else laneEnds[lane] = en;
                var id = e.QueueItemId ?? 0;
                tasks.TryGetValue(id, out var q);
                Items.Add(new Block(id, q?.Title ?? e.Task, q?.WO ?? e.WO, s, en, e.EndTime == null, lane));
            }
            _lanes = Math.Max(1, laneEnds.Count);

            _firstHour = 7; _lastHour = 19;
            foreach (var b in Items)
            {
                _firstHour = Math.Min(_firstHour, (b.Start - Day).Hours);
                _lastHour = Math.Max(_lastHour, (int)Math.Ceiling((b.End - Day).TotalHours));
            }
            _lastHour = Math.Min(24, Math.Max(_lastHour, _firstHour + 1));

            var total = Fmt.Logged(list.Select(x => x.e));
            _head = Items.Count == 0 ? label : $"{label}  ·  {Fmt.Hours(total)} logged";
        }
        catch (Exception ex) { Items = []; _head = label + "  ·  can't load: " + ex.Message; }
        Head.Text = _head;
        Empty.Visibility = Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Layout();
    }

    double X(DateTime t, double w) => Math.Clamp(((t - Day).TotalHours - _firstHour) / (_lastHour - _firstHour), 0, 1) * w;

    void Layout()
    {
        _gapMark = null;
        Blocks.Children.Clear(); Lines.Children.Clear(); Ticks.Children.Clear();
        var w = Blocks.ActualWidth;
        if (w <= 0) return;
        const double barH = 22;
        var laneH = barH / _lanes;

        var step = (_lastHour - _firstHour) > 14 ? 2 : 1; // fewer labels on a long day
        for (var h = _firstHour; h <= _lastHour; h++)
        {
            var x = X(Day.AddHours(h), w);
            if (h > _firstHour && h < _lastHour)
                Lines.Children.Add(Pos(new Border { Width = 1, Height = barH, Background = new SolidColorBrush(Color.FromRgb(0x38, 0x42, 0x50)) }, x, 0));
            if ((h - _firstHour) % step == 0 && h < _lastHour)
                Ticks.Children.Add(Pos(new TextBlock { Text = h.ToString("00"), FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x94, 0xA3)) }, x + 1, 0));
        }
        // now, if this is today
        if (Day == DateTime.Today && DateTime.Now.Hour >= _firstHour && DateTime.Now.Hour < _lastHour)
            Lines.Children.Add(Pos(new Border { Width = 1.5, Height = barH, Background = Brushes.White, Opacity = 0.6 }, X(DateTime.Now, w), 0));

        foreach (var b in Items)
        {
            var x1 = X(b.Start, w); var x2 = X(b.End, w);
            var c = ColorOf(b.TaskId);
            var r = new Border
            {
                Width = Math.Max(2, x2 - x1 - 1),
                Height = Math.Max(3, laneH - 1),
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(b.Running ? Color.FromArgb(0x70, c.R, c.G, c.B) : c),
                BorderBrush = b.Running ? Brushes.White : null,
                BorderThickness = new Thickness(b.Running ? 1 : 0),
                ToolTip = b.Tip,
                Cursor = b.TaskId > 0 ? Cursors.Hand : null,
                Tag = b.TaskId,
            };
            ToolTipService.SetInitialShowDelay(r, 150);
            r.MouseLeftButtonUp += (_, _) => Open(b.TaskId);
            Blocks.Children.Add(Pos(r, x1, b.Lane * laneH));
        }
    }

    /// <summary>Same as clicking a block of this task.</summary>
    public void Open(int taskId) { if (taskId > 0) TaskClicked?.Invoke(taskId); }

    /// <summary>Free time offered at this moment of the day, or null if it is taken.</summary>
    public (DateTime Start, DateTime End)? GapAt(DateTime t) =>
        DayGaps.At(t, Items.Select(b => (b.Start, b.End)), Day.AddHours(_firstHour), Day.AddHours(_lastHour), DateTime.Now);

    /// <summary>Same as clicking the bar at this moment. False if it is taken.</summary>
    public bool ClickAt(DateTime t)
    {
        if (GapAt(t) is not { } g) return false;
        GapClicked?.Invoke(g.Start, g.End);
        return true;
    }

    DateTime TimeAt(MouseEventArgs e) =>
        Day.AddHours(_firstHour + e.GetPosition(Blocks).X / Math.Max(1, Blocks.ActualWidth) * (_lastHour - _firstHour));

    void Blocks_MouseMove(object sender, MouseEventArgs e)
    {
        ClearGap();
        if (e.OriginalSource != Blocks || GapAt(TimeAt(e)) is not { } g) return;
        var w = Blocks.ActualWidth;
        var x = X(g.Start, w);
        _gapMark = new Border { Width = Math.Max(2, X(g.End, w) - x), Height = 22, Background = Brushes.White, Opacity = 0.25, CornerRadius = new CornerRadius(2) };
        Lines.Children.Add(Pos(_gapMark, x, 0));
        Blocks.Cursor = Cursors.Hand;
        Head.Text = $"{g.Start:HH:mm} – {g.End:HH:mm} free  ·  click to log time";
    }

    void ClearGap()
    {
        if (_gapMark != null) Lines.Children.Remove(_gapMark);
        _gapMark = null;
        Blocks.Cursor = null;
        Head.Text = _head;
    }

    void Blocks_MouseLeave(object sender, MouseEventArgs e) => ClearGap();

    void Blocks_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Blocks) ClickAt(TimeAt(e)); // on a block: its own click opens the task
    }

    static UIElement Pos(UIElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); return e; }
}
