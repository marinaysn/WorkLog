using System.Windows;
using WorkLog.Data;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace WorkLog;

public partial class App : Application
{
    Mutex? _single;
    EventWaitHandle? _showSignal;
    Forms.NotifyIcon? _tray;
    MainWindow? _main;
    public bool Exiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // One copy per database. A second start of the same exe brings the first window up;
        // a different exe (e.g. Visual Studio build vs the published app) closes the first copy and takes over.
        var id = "WorkLog_" + Db.Name;
        _single = new Mutex(true, id, out var first);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, id + "_show");
        var exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, id + "_exit");
        if (!first)
        {
            if (!OtherCopyIsDifferentExe())
            {
                _showSignal.Set();
                Shutdown();
                return;
            }
            exitSignal.Set();
            try { first = _single.WaitOne(15000); }
            catch (AbandonedMutexException) { first = true; }
            if (!first)
            {
                MessageBox.Show("Another WorkLog is still running. Right-click its icon in the hidden icons (^) → Exit, then start again.",
                    "WorkLog", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown();
                return;
            }
        }
        new Thread(() => { while (_showSignal.WaitOne()) Dispatcher.Invoke(ShowMain); }) { IsBackground = true }.Start();
        new Thread(() => { if (exitSignal.WaitOne()) Dispatcher.Invoke(ExitApp); }) { IsBackground = true }.Start();

        try
        {
            Db.EnsureDatabase();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "WorkLog could not open its database.\n\n" + ex.Message +
                $"\n\nWorkLog uses SQL Server \"{Db.Server}\" with your Windows login. " +
                $"If this PC's SQL Server has another name (e.g. .\\SQLEXPRESS), change \"Server\" in:\n{Db.ConfigPath}",
                "WorkLog", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        CreateTray();
        _main = new MainWindow();
        _main.Show();
    }

    static bool OtherCopyIsDifferentExe()
    {
        var me = System.Diagnostics.Process.GetCurrentProcess();
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(me.ProcessName))
        {
            if (p.Id == me.Id) continue;
            try
            {
                if (!string.Equals(p.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { /* can't read it: treat as the same app */ }
        }
        return false;
    }

    void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open WorkLog", null, (_, _) => ShowMain());
        menu.Items.Add("Stop timer", null, (_, _) => _main?.StopTimer());
        menu.Items.Add("Back up now", null, (_, _) => _main?.BackupNow());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApp());

        _tray = new Forms.NotifyIcon
        {
            Text = "WorkLog",
            Icon = MakeIcon(false),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) ShowMain(); };
        _tray.BalloonTipClicked += (_, _) => _balloonClick?.Invoke();
    }

    public void ShowMain()
    {
        if (_main == null) return;
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    public void SetTray(string? runningTask)
    {
        if (_tray == null) return;
        var text = runningTask == null ? "WorkLog - no timer running" : "WorkLog - " + runningTask;
        _tray.Text = text.Length > 63 ? text[..62] + "…" : text;
        var old = _tray.Icon;
        _tray.Icon = MakeIcon(runningTask != null);
        old?.Dispose();
    }

    Action? _balloonClick; // what clicking the last message does

    public void Balloon(string text, Action? onClick = null)
    {
        if (_tray == null) return;
        _balloonClick = onClick;
        _tray.ShowBalloonTip(4000, "WorkLog", text, Forms.ToolTipIcon.Info);
    }

    /// <summary>Clock face: red when a timer is running, grey when not.</summary>
    static Drawing.Icon MakeIcon(bool running)
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var fill = running ? Drawing.Color.FromArgb(230, 38, 31) : Drawing.Color.FromArgb(94, 104, 117);
            using var b = new Drawing.SolidBrush(fill);
            g.FillEllipse(b, 1, 1, 30, 30);
            using var p = new Drawing.Pen(Drawing.Color.White, 3) { StartCap = Drawing.Drawing2D.LineCap.Round, EndCap = Drawing.Drawing2D.LineCap.Round };
            g.DrawLine(p, 16, 16, 16, 7);
            g.DrawLine(p, 16, 16, 23, 19);
        }
        var h = bmp.GetHicon();
        using var tmp = Drawing.Icon.FromHandle(h);
        var icon = (Drawing.Icon)tmp.Clone();
        DestroyIcon(h);
        return icon;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (_tray != null) _tray.Visible = false;
        base.OnSessionEnding(e);
    }

    public void ExitApp()
    {
        Exiting = true;
        _main?.Close();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        Shutdown();
    }
}
