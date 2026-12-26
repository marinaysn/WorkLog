// 'Custom Code - MY - 2026-12-19 - WO-none
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WorkLog.Data;

namespace WorkLog;

/// <summary>Note types, templates and screenshots.</summary>
public partial class TaskPanel
{
    readonly ObservableCollection<NoteImage> _images = [];
    string _typeClean = NoteTypes.None;
    bool _settingType;

    void InitNoteExtras()
    {
        NType.ItemsSource = NoteTypes.All;
        NImages.ItemsSource = _images;
        NBody.PreviewKeyDown += (_, e) =>
        {
            // Ctrl+V with a picture on the clipboard; text is pasted as usual
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && !Clipboard.ContainsText() && Clipboard.ContainsImage())
            {
                PasteImage();
                e.Handled = true;
            }
        };
    }

    string? SelectedType => NType.SelectedItem is string t && t != NoteTypes.None ? t : null;

    bool HasNewImages => _images.Any(i => i.Id == 0);

    /// <summary>Something in the note editor is not saved yet. An untouched template doesn't count.</summary>
    bool NoteDirty => NBody.Text.Trim() != _noteClean.Trim() || HasNewImages
                      || (_note != null && (NType.SelectedItem as string) != _typeClean);

    /// <summary>Show the type and screenshots of the note being edited (null = new note).</summary>
    void ShowNoteExtras(Note? n)
    {
        _settingType = true;
        NType.SelectedItem = _typeClean = n?.Type ?? NoteTypes.None;
        _settingType = false;
        _images.Clear();
        if (n != null)
            foreach (var i in Repo.Images(n.Id)) _images.Add(i);
    }

    void NType_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // a template only goes into a new note with nothing typed in it
        if (_settingType || _note != null || NBody.Text.Trim() != _noteClean.Trim()) return;
        NBody.Text = _noteClean = NoteTypes.Template(SelectedType, _item?.WO, _item?.Customer);
    }

    void NPaste_Click(object sender, RoutedEventArgs e) => PasteImage();

    void PasteImage()
    {
        try
        {
            var img = Clipboard.ContainsImage() ? Clipboard.GetImage() : null;
            if (img == null) { Say("No picture on the clipboard. Take one with Win+Shift+S first."); return; }
            _images.Add(new NoteImage { Data = NoteImage.Encode(img) });
            Say("Screenshot added. Press Add note / Save changes to keep it.");
        }
        catch (Exception ex) { Error(ex, "Pasting the screenshot"); }
    }

    void NImageOpen_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not NoteImage i) return;
        // 'Custom Code - MY - 2026-12-22 - WO-none: shared with the task details window
        ShowScreenshot(i, Owner);
    }

    public static void ShowScreenshot(NoteImage i, Window? owner)
    {
        // '-- End Custom Code
        var full = i.Full;
        var copy = new Button { Content = "Copy picture", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8) };
        copy.Click += (_, _) => Clipboard.SetImage(full);
        DockPanel.SetDock(copy, Dock.Top);
        var panel = new DockPanel();
        panel.Children.Add(copy);
        panel.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Image { Source = full, Stretch = Stretch.None },
        });
        new Window
        {
            // 'Custom Code - MY - 2026-12-22 - WO-none
            // Title = "Screenshot", Owner = Owner, Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Title = "Screenshot", Owner = owner, Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(full.Width + 40, SystemParameters.WorkArea.Width * 0.9),
            Height = Math.Min(full.Height + 100, SystemParameters.WorkArea.Height * 0.9),
        }.Show();
    }

    void NImageRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null || (sender as FrameworkElement)?.DataContext is not NoteImage i) return;
        if (!Ask("Delete this screenshot?")) return;
        try
        {
            if (i.Id != 0) Repo.DeleteImage(i.Id);
            _images.Remove(i);
            if (i.Id != 0 && NoteList.ItemsSource is List<Note> list && _note != null)
            {
                _note.ImageCount--;
                NoteList.Items.Refresh();
            }
            Say("Screenshot deleted.");
        }
        catch (Exception ex) { Error(ex, "Deleting the screenshot"); }
    }
}
// '-- End Custom Code
