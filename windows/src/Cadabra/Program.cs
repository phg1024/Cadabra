using Microsoft.Win32;

namespace Cadabra.App;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // One Cadabra per user session: a second launch just opens the first one's settings.
        using var single = new Mutex(true, @"Local\Cadabra.SingleInstance", out bool first);
        if (!first)
        {
            using var signal = EventWaitHandle.TryOpenExisting(@"Local\Cadabra.ShowSettings", out var e) ? e : null;
            signal?.Set();
            return 0;
        }
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System);
        if (args.Length == 2 && args[0] == "--snapshot")
        {
            // Pictures of every window and of the recording bar, for checking the look (the tests run it).
            Ui.Start();
            Snapshots.Take(args[1]);
            return 0;
        }
        Ui.Start();
        Cadabra.Log.Write($"Cadabra {typeof(Program).Assembly.GetName().Version} starting");
        var prefs = Preferences.Load();
        Preferences.Current = prefs;
        using var tray = new Tray(prefs);
        Application.Run(tray);
        return 0;
    }
}

/// <summary>Starting with Windows, through the user's Run key.</summary>
internal static class Startup
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue("Cadabra") is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            if (value) key.SetValue("Cadabra", $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("Cadabra", false);
        }
    }
}

/// <summary>The tray icon, its panel and menu; the application's context.</summary>
internal sealed class Tray : ApplicationContext
{
    public static Tray? Current { get; private set; }

    readonly NotifyIcon icon;
    readonly AppController app;
    readonly ToolStripMenuItem status, toggle, history, settings, quit;
    readonly Icon normal, recording;
    readonly EventWaitHandle showSettings = new(false, EventResetMode.AutoReset, @"Local\Cadabra.ShowSettings");
    readonly ToolStripMenuItem update;
    readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 60_000 };
    string? announced;   // the update version a balloon already told about
    SettingsWindow? settingsWindow;
    HistoryWindow? historyWindow;
    TrayPanel? panel;
    // A hidden window that owns the UI thread's synchronization context before anything else needs it.
    readonly Control marshal = new();

    public Tray(Preferences prefs)
    {
        Current = this;
        marshal.CreateControl();
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        using (var stream = typeof(Tray).Assembly.GetManifestResourceStream("Cadabra.ico")!) normal = new Icon(stream, SystemInformation.SmallIconSize);
        recording = WithDot(normal);
        app = new AppController(prefs, new HistoryStore(HistoryStore.DefaultPath));
        status = new ToolStripMenuItem { Enabled = false };
        toggle = new ToolStripMenuItem("", null, (_, _) => app.ToggleFromMenu());
        history = new ToolStripMenuItem("", null, (_, _) => ShowHistory());
        settings = new ToolStripMenuItem("", null, (_, _) => ShowSettings());
        quit = new ToolStripMenuItem("", null, (_, _) => ExitThread());
        update = new ToolStripMenuItem("", null, (_, _) => InstallUpdate()) { Visible = false };
        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[] { status, new ToolStripSeparator(), toggle, history, settings, update, new ToolStripSeparator(), quit });
        icon = new NotifyIcon { Icon = normal, ContextMenuStrip = menu, Visible = true, Text = "Cadabra" };
        icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowPanel(); };
        app.Changed += Refresh;
        Refresh();
        app.Launch();
        // A second launch asks for Settings.
        ThreadPool.RegisterWaitForSingleObject(showSettings, (_, _) => marshal.BeginInvoke(new Action(ShowSettings)), null, -1, false);
        if (!prefs.Onboarded)
        {
            prefs.Onboarded = true;
            prefs.Save();
            icon.ShowBalloonTip(8000, "Cadabra", S.T($"Cadabra 在后台运行。按住 {prefs.Hotkey.Title()} 说话，松开后文字会打到光标处。",
                                                     $"Cadabra runs in the background. Hold {prefs.Hotkey.Title()} and talk; release and the text goes where the cursor is."), ToolTipIcon.Info);
        }
        if (Environment.GetEnvironmentVariable("CADABRA_SHOW_SETTINGS") == "1") ShowSettings();

        Updater.Shared.Changed += () => marshal.BeginInvoke(new Action(UpdateChanged));
        if (Updater.FinishPending() is { } pending)
        {
            var (version, done) = pending;
            icon.ShowBalloonTip(6000, "Cadabra", done ? S.T($"已更新到 {version}。", $"Updated to {version}.")
                                                      : S.T($"没能更新到 {version}，还是 {Updater.Current}。详情见日志。", $"The update to {version} didn't take; still {Updater.Current}. See the log."),
                                done ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
        icon.BalloonTipClicked += (_, _) => { if (Updater.Shared.Status == Updater.State.Ready) ShowPanel(); };
        // The weekly check: a minute after starting, then every hour it looks whether a week has passed.
        updateTimer.Tick += (_, _) => { updateTimer.Interval = 3_600_000; WeeklyCheck(); };
        updateTimer.Start();
    }

    void WeeklyCheck()
    {
        var prefs = app.Prefs;
        if (!prefs.CheckUpdatesWeekly || DateTime.UtcNow - (prefs.LastUpdateCheck ?? DateTime.MinValue) < TimeSpan.FromDays(7)) return;
        prefs.LastUpdateCheck = DateTime.UtcNow;
        prefs.Save();
        _ = Updater.Shared.CheckAsync(manual: false);
    }

    /// <summary>Check for Updates in Settings.</summary>
    public void CheckForUpdates()
    {
        app.Prefs.LastUpdateCheck = DateTime.UtcNow;
        app.Prefs.Save();
        _ = Updater.Shared.CheckAsync(manual: true);
    }

    void UpdateChanged()
    {
        Refresh();
        var updater = Updater.Shared;
        if (updater.Status == Updater.State.Ready && updater.Release is { } release && announced != release.Version)
        {
            announced = release.Version;
            icon.ShowBalloonTip(8000, "Cadabra", S.T($"Cadabra {release.Version} 已下载好。点托盘图标，再点「重启并更新」。", $"Cadabra {release.Version} is downloaded. Click the tray icon, then Restart and Update."), ToolTipIcon.Info);
        }
    }

    /// <summary>Restart and Update: hands over to the install script and quits.</summary>
    public void InstallUpdate()
    {
        var updater = Updater.Shared;
        if (updater.Status != Updater.State.Ready) return;
        if (app.IsRecording || app.Pending > 0)
        {
            icon.ShowBalloonTip(4000, "Cadabra", S.T("正在听写，结束后再更新。", "Dictating: update when it's done."), ToolTipIcon.Info);
            return;
        }
        if (updater.Install(AppContext.BaseDirectory))
        {
            ExitThread();
            return;
        }
        // Under Program Files, say: the new version stays unpacked for copying by hand.
        Ui.Open(updater.ReadyFolder!);
        icon.ShowBalloonTip(10000, "Cadabra", S.T($"Cadabra 所在的文件夹不能写入：新版本已解压在打开的文件夹里，退出 Cadabra 后把里面的文件复制到 {AppContext.BaseDirectory}。",
                                                  $"Cadabra's folder can't be written to. The new version is unpacked in the folder that opened: quit Cadabra and copy its files to {AppContext.BaseDirectory}."), ToolTipIcon.Warning);
    }

    static Icon WithDot(Icon source)
    {
        using var bitmap = source.ToBitmap();
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int d = bitmap.Width / 2;
            using var red = new SolidBrush(Color.FromArgb(255, 69, 58));
            g.FillEllipse(red, bitmap.Width - d, bitmap.Height - d, d, d);
        }
        return Icon.FromHandle(bitmap.GetHicon());
    }

    void Refresh()
    {
        status.Text = app.StatusLine;
        toggle.Text = app.IsRecording ? S.T("结束听写", "Finish dictation") : S.T("开始听写", "Start dictation");
        toggle.Enabled = app.Model == AppController.ModelState.Ready;
        history.Text = S.T("历史记录…", "History…");
        settings.Text = S.T("设置…", "Settings…");
        quit.Text = S.T("退出 Cadabra", "Quit Cadabra");
        update.Visible = Updater.Shared.Status == Updater.State.Ready;
        update.Text = S.T($"重启并更新到 {Updater.Shared.Release?.Version}", $"Restart and update to {Updater.Shared.Release?.Version}");
        icon.Icon = app.IsRecording ? recording : normal;
        var tip = $"Cadabra — {app.StatusLine}";
        icon.Text = tip.Length > 63 ? tip[..63] : tip;
        settingsWindow?.UpdateFrom(app);
        if (panel is { IsVisible: true }) panel.UpdateFrom();
    }

    void ShowPanel()
    {
        panel ??= new TrayPanel(app);
        if (panel.IsVisible) { panel.Hide(); return; }
        panel.ShowNearTray();
    }

    public void ShowSettings()
    {
        if (settingsWindow == null)
        {
            settingsWindow = new SettingsWindow(app);
            settingsWindow.Closed += (_, _) => settingsWindow = null;
        }
        settingsWindow.Show();
        if (settingsWindow.WindowState == System.Windows.WindowState.Minimized) settingsWindow.WindowState = System.Windows.WindowState.Normal;
        settingsWindow.Activate();
    }

    public void ShowHistory()
    {
        if (historyWindow == null)
        {
            historyWindow = new HistoryWindow(app);
            historyWindow.Closed += (_, _) => historyWindow = null;
        }
        historyWindow.Show();
        historyWindow.Activate();
    }

    public void Quit() => ExitThread();

    protected override void ExitThreadCore()
    {
        settingsWindow?.Close();
        historyWindow?.Close();
        panel?.Close();
        updateTimer.Stop();
        icon.Visible = false;
        app.Dispose();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { updateTimer.Dispose(); icon.Dispose(); marshal.Dispose(); showSettings.Dispose(); }
        base.Dispose(disposing);
    }
}
