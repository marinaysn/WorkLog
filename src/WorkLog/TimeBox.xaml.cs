using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WorkLog.Data;

namespace WorkLog;

/// <summary>
/// Time of day as HH:MM with a fixed colon. Type 0815 / 815 / 1700, use ↑ ↓ (15 minutes) or the ▾ list.
/// What the user enters is rounded to the nearest 15 minutes when leaving; a loaded time that
/// isn't touched stays exactly as it was.
/// </summary>
public partial class TimeBox : UserControl
{
    /// <summary>The user changed the time (left the box, ↑ ↓, or the minutes list).</summary>
    public event Action? TimeChanged;

    bool _loading; // setting the boxes from code, not by the user
    bool _edited;

    public TimeBox()
    {
        InitializeComponent();
        foreach (var box in new[] { HourBox, MinBox })
        {
            InputMethod.SetIsInputMethodEnabled(box, false);
            box.PreviewTextInput += Box_PreviewTextInput;
            box.PreviewKeyDown += Box_PreviewKeyDown;
            box.GotKeyboardFocus += (_, _) => box.SelectAll();
            box.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (box.IsKeyboardFocused) return;
                box.Focus(); // first click selects the part, so typing replaces it
                e.Handled = true;
            };
            box.TextChanged += (_, _) => { if (!_loading) _edited = true; };
            DataObject.AddPastingHandler(box, Box_Pasting);
        }
        IsKeyboardFocusWithinChanged += (_, _) =>
        {
            if (IsKeyboardFocusWithin) ShowBorder(false);
            else Commit();
        };
    }

    /// <summary>"08:15", "" when blank, or something that doesn't parse (":15") when the hour is missing.</summary>
    public string Text
    {
        get
        {
            string h = HourBox.Text.Trim(), m = MinBox.Text.Trim();
            if (h.Length == 0 && m.Length == 0) return "";
            if (m.Length == 0) m = "00";
            else if (m.Length == 1) m = m[0] > '5' ? "0" + m : m + "0"; // 08:3 -> 08:30
            return (h.Length == 1 ? "0" + h : h) + ":" + m;
        }
        set
        {
            var t = Fmt.ParseTime(value);
            SetBoxes(t?.Hours.ToString("00") ?? "", t?.Minutes.ToString("00") ?? "");
            _edited = false;
            ShowBorder(false);
        }
    }

    public new bool Focus() => HourBox.Focus();

    /// <summary>Tidy up what was typed: two digits each, nearest 15 minutes. Red border if it isn't a time.</summary>
    public void Commit()
    {
        var t = Fmt.ParseTime(Text);
        var changed = t != null && _edited;
        if (changed) SetTime(Fmt.RoundQuarter(t!.Value));
        ShowBorder(bad: t == null && Text.Length > 0);
        if (changed) TimeChanged?.Invoke();
    }

    void SetTime(TimeSpan t) => SetBoxes(t.Hours.ToString("00"), t.Minutes.ToString("00"));

    void SetBoxes(string hour, string min)
    {
        _loading = true;
        HourBox.Text = hour;
        MinBox.Text = min;
        _loading = false;
    }

    /// <summary>Red border with a reason (e.g. the time is taken).</summary>
    public void MarkBad(string reason)
    {
        Frame.BorderBrush = Brushes.Red;
        ToolTip = reason;
    }

    void ShowBorder(bool bad)
    {
        Frame.BorderBrush = bad ? Brushes.Red
            : IsKeyboardFocusWithin ? (Brush)FindResource("Accent")
            : new SolidColorBrush(Color.FromRgb(0xC5, 0xCB, 0xD3));
        ToolTip = bad ? "Not a time. Type it like 0815 or 1700." : "Type 0815 or 1700. ↑ / ↓ = 15 minutes.";
    }

    void Box_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = true; // everything is placed by hand, so the colon can stay fixed
        foreach (var c in e.Text)
        {
            if (c is >= '0' and <= '9')
            {
                if (sender == HourBox) sender = TypeHour(c); else TypeMinute(c);
            }
            else if (c is ':' or '.' && sender == HourBox && HourBox.Text.Length > 0) sender = GoToMinutes();
        }
    }

    /// <summary>The box text with the digit typed at the cursor (replacing any selection).</summary>
    static string Typed(TextBox box, char c)
    {
        var s = box.Text.Remove(box.SelectionStart, box.SelectionLength).Insert(box.SelectionStart, c.ToString());
        return s.Length > 2 ? c.ToString() : s; // already full: start over
    }

    /// <summary>Returns the box the next digit belongs to.</summary>
    TextBox TypeHour(char c)
    {
        var s = Typed(HourBox, c);
        if (s.Length == 1 && s[0] < '3') // 0, 1, 2: a second digit can follow
        {
            HourBox.Text = s;
            HourBox.CaretIndex = 1;
            return HourBox;
        }
        if (s.Length == 2 && int.Parse(s) > 23) // "245" = 2:45
        {
            HourBox.Text = "0" + s[0];
            GoToMinutes();
            TypeMinute(s[1]);
            return MinBox;
        }
        HourBox.Text = s.PadLeft(2, '0'); // "8" can only be 08
        return GoToMinutes();
    }

    void TypeMinute(char c)
    {
        var s = Typed(MinBox, c);
        if (s[0] > '5') s = "0" + s[0];
        MinBox.Text = s;
        MinBox.CaretIndex = s.Length;
    }

    TextBox GoToMinutes()
    {
        MinBox.Focus();
        MinBox.SelectAll();
        return MinBox;
    }

    void Box_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        var box = (TextBox)sender;
        switch (e.Key)
        {
            case Key.Up: Step(15); break;
            case Key.Down: Step(-15); break;
            case Key.Space: if (box == HourBox) GoToMinutes(); break;
            case Key.Right when box == HourBox && box.CaretIndex + box.SelectionLength >= box.Text.Length: GoToMinutes(); break;
            case Key.Left when box == MinBox && box.SelectionStart == 0:
            case Key.Back when box == MinBox && box.SelectionStart == 0 && box.SelectionLength == 0:
                HourBox.Focus();
                break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>↑ ↓: next / previous quarter hour (from a blank box: the current time).</summary>
    void Step(int minutes)
    {
        var t = Fmt.ParseTime(Text);
        int now;
        if (t == null) now = (int)Fmt.RoundQuarter(DateTime.Now.TimeOfDay).TotalMinutes;
        else
        {
            now = (int)t.Value.TotalMinutes;
            now = minutes > 0 ? now / 15 * 15 + 15 : (now + 14) / 15 * 15 - 15;
        }
        SetTime(TimeSpan.FromMinutes((now + 1440) % 1440));
        _edited = true;
        TimeChanged?.Invoke();
        if (Keyboard.FocusedElement is TextBox b) b.SelectAll();
    }

    void ListBtn_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = Frame, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var m in new[] { "00", "15", "30", "45" })
        {
            var item = new MenuItem { Header = m, IsChecked = MinBox.Text == m };
            item.Click += (_, _) => PickMinutes(m);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    public void PickMinutes(string m)
    {
        if (HourBox.Text.Length == 0) HourBox.Text = DateTime.Now.ToString("HH");
        MinBox.Text = m;
        _edited = true;
        Commit();
    }

    void Box_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        e.CancelCommand();
        var t = Fmt.ParseTime(e.DataObject.GetData(DataFormats.UnicodeText) as string);
        if (t == null) return;
        SetTime(t.Value);
        _edited = true;
    }

    void Frame_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        HourBox.Focus();
        e.Handled = true;
    }
}
