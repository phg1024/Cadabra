using System.Diagnostics;

namespace Cadabra.App;

/// <summary>Settings: changes apply at once and are saved as they are made.</summary>
internal sealed class SettingsForm : Form
{
    readonly AppController app;
    Preferences Prefs => app.Prefs;
    readonly Label statusLabel = new() { AutoSize = true, Font = new Font("Segoe UI", 10f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 8) };
    readonly Label correctionStatus = new() { AutoSize = true, MaximumSize = new Size(560, 0) };
    readonly Button downloadButton = new() { AutoSize = true };
    readonly ProgressBar progress = new() { Width = 360, Height = 14, Visible = false };
    readonly ListView learnedList = new() { View = View.Details, FullRowSelect = true, Width = 560, Height = 220, HideSelection = false };
    bool loading;

    public SettingsForm(AppController app)
    {
        this.app = app;
        Text = S.T("Cadabra 设置", "Cadabra Settings");
        using (var stream = typeof(SettingsForm).Assembly.GetManifestResourceStream("Cadabra.ico")!) Icon = new Icon(stream);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(640, 600);
        MinimumSize = new Size(560, 480);
        Font = new Font("Segoe UI", 9.5f);
        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 6) };
        tabs.TabPages.Add(Page(S.T("通用", "General"), General()));
        tabs.TabPages.Add(Page(S.T("纠错", "Correction"), Correction()));
        tabs.TabPages.Add(Page(S.T("词汇", "Vocabulary"), Vocabulary()));
        tabs.TabPages.Add(Page(S.T("关于", "About"), About()));
        Controls.Add(tabs);
        UpdateFrom(app);
        Learned_Changed();
        app.Learned.Changed += OnLearnedChanged;
        FormClosed += (_, _) => app.Learned.Changed -= OnLearnedChanged;
    }

    void OnLearnedChanged() { if (IsHandleCreated) BeginInvoke(new Action(Learned_Changed)); }

    static TabPage Page(string title, Control content)
    {
        var page = new TabPage(title) { Padding = new Padding(16), AutoScroll = true };
        content.Dock = DockStyle.Top;
        page.Controls.Add(content);
        return page;
    }

    static FlowLayoutPanel Column() => new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };

    static Label Heading(string text) => new() { Text = text, AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Margin = new Padding(0, 12, 0, 4) };

    static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(0, 8, 0, 2) };

    static Label Note(string text) => new() { Text = text, AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(0, 0, 0, 6) };

    ComboBox Choice<T>(IEnumerable<T> values, Func<T, string> title, T current, Action<T> set) where T : notnull
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360 };
        var list = values.ToList();
        foreach (var v in list) box.Items.Add(title(v));
        box.SelectedIndex = Math.Max(0, list.IndexOf(current));
        box.SelectedIndexChanged += (_, _) => { if (!loading && box.SelectedIndex >= 0) { set(list[box.SelectedIndex]); app.PrefsChanged(); } };
        return box;
    }

    void SelectQuietly(ComboBox? box, int index)
    {
        if (box == null) return;
        loading = true;
        try { box.SelectedIndex = index; } finally { loading = false; }
    }

    CheckBox Toggle(string text, bool value, Action<bool> set)
    {
        var box = new CheckBox { Text = text, Checked = value, AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(0, 2, 0, 2) };
        box.CheckedChanged += (_, _) => { if (!loading) { set(box.Checked); app.PrefsChanged(); } };
        return box;
    }

    Control General()
    {
        var c = Column();
        c.Controls.Add(statusLabel);
        c.Controls.Add(Heading(S.T("听写键", "Dictation key")));
        var triggerNote = Note(Prefs.Trigger.Detail(Prefs.Hotkey));
        ComboBox? editBox = null;
        c.Controls.Add(Choice(Enum.GetValues<Hotkey>(), k => k.Title(), Prefs.Hotkey, k =>
        {
            Prefs.Hotkey = k;
            triggerNote.Text = Prefs.Trigger.Detail(k);
            if (Prefs.EditHotkey == k) { Prefs.EditHotkey = null; SelectQuietly(editBox, 0); }   // one key can't do both
        }));
        c.Controls.Add(Choice(Enum.GetValues<TriggerMode>(), m => m.Title(), Prefs.Trigger, m => { Prefs.Trigger = m; triggerNote.Text = m.Detail(Prefs.Hotkey); }));
        c.Controls.Add(triggerNote);
        c.Controls.Add(Note(S.T("录音时按 Esc 取消。", "Press Esc to cancel a recording.")));

        c.Controls.Add(Caption(S.T("改写键", "Rewrite key")));
        int[] editKeys = [-1, .. Enum.GetValues<Hotkey>().Select(k => (int)k)];
        editBox = Choice(editKeys, i => i < 0 ? S.T("关闭", "Off") : ((Hotkey)i).Title(), Prefs.RewriteKey is { } e ? (int)e : -1, i =>
        {
            if (i >= 0 && (Hotkey)i == Prefs.Hotkey) { Prefs.EditHotkey = null; SelectQuietly(editBox, 0); return; }
            Prefs.EditHotkey = i < 0 ? null : (Hotkey)i;
        });
        c.Controls.Add(editBox);
        c.Controls.Add(Note(S.T("改写：选中一段文字，按住改写键说要怎么改（「翻译成英文」「写正式一点」「整理成三条」），松开后替换选中的文字；没选中文字时，就按你说的在光标处写一段。要用到「纠错」里的本机大模型。不能和听写键相同。",
                                "Rewrite: select some text, hold the rewrite key and say how to change it (“translate to English”, “make it more formal”, “turn it into three bullet points”); when you let go, the selection is replaced. With nothing selected, it writes what you ask at the cursor. Uses the local model under Correction. It can’t be the dictation key.")));

        c.Controls.Add(Heading(S.T("识别", "Recognition")));
        c.Controls.Add(Choice(Enum.GetValues<Language>(), l => l.Title(), Prefs.Language, l => { Prefs.Language = l; app.LoadModel(); }));
        var mics = new List<string> { "" };
        mics.AddRange(AudioRecorder.Devices());
        if (Prefs.Microphone.Length > 0 && !mics.Contains(Prefs.Microphone)) mics.Add(Prefs.Microphone);
        c.Controls.Add(Choice(mics, m => m.Length == 0 ? S.T("系统默认麦克风", "System default microphone") : m, Prefs.Microphone, m => Prefs.Microphone = m));

        c.Controls.Add(Heading(S.T("输入", "Typing")));
        c.Controls.Add(Caption(S.T("说话时显示文字", "Show the words while you talk")));
        c.Controls.Add(Choice(Enum.GetValues<LivePreview>(), m => m.Title(), Prefs.LivePreview, m => Prefs.LivePreview = m));
        c.Controls.Add(Toggle(S.T("自动打到光标处（关掉的话只复制）", "Type into the field at the cursor (off: copy only)"), Prefs.AutoPaste, v => Prefs.AutoPaste = v));
        c.Controls.Add(Toggle(S.T("粘贴后恢复原来的剪贴板", "Put the clipboard back after pasting"), Prefs.RestoreClipboard, v => Prefs.RestoreClipboard = v));
        c.Controls.Add(Toggle(S.T("去掉句末的句号", "Drop the period at the end"), Prefs.DropTrailingPeriod, v => Prefs.DropTrailingPeriod = v));
        c.Controls.Add(Toggle(S.T("提示音", "Sounds"), Prefs.Sounds, v => Prefs.Sounds = v));

        c.Controls.Add(Heading(S.T("其他", "Other")));
        var startup = new CheckBox { Text = S.T("开机时启动", "Start with Windows"), Checked = Startup.Enabled, AutoSize = true };
        startup.CheckedChanged += (_, _) => { if (!loading) Startup.Enabled = startup.Checked; };
        c.Controls.Add(startup);
        c.Controls.Add(Toggle(S.T("保存历史记录", "Keep a history of dictations"), Prefs.SaveHistory, v => Prefs.SaveHistory = v));
        c.Controls.Add(Choice(Enum.GetValues<UILanguage>(), l => l.Title(), Prefs.UiLanguage, l => Prefs.UiLanguage = l));
        c.Controls.Add(Note(S.T("界面语言在重新打开窗口后生效。", "The interface language applies to windows opened from now on.")));
        return c;
    }

    Control Correction()
    {
        var c = Column();
        c.Controls.Add(Note(S.T("识别完再用本机的大模型检查一遍，改正听错的词（同音字、听错的英文、专有名词）。模型在这台电脑上运行，文字不会发到任何地方；只有下载模型时会联网。",
                                "After recognition, a language model on this computer checks the text for misheard words (homophones, English heard wrong, names). It runs here and nothing is sent anywhere; the only network use is downloading the model.")));
        c.Controls.Add(Toggle(S.T("用大模型纠错", "Correct with a language model"), Prefs.Correction, v => { Prefs.Correction = v; app.ApplyCorrection(); }));
        c.Controls.Add(Choice(Enum.GetValues<CorrectionModel>(), m => m.Title(), Prefs.CorrectionModel, m => { Prefs.CorrectionModel = m; app.ApplyCorrection(); }));
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        downloadButton.Click += (_, _) =>
        {
            if (Corrector.Shared.Status == Corrector.State.Downloading) Corrector.Shared.CancelDownload();
            else Corrector.Shared.StartDownload(Prefs.CorrectionModel);
        };
        row.Controls.Add(downloadButton);
        row.Controls.Add(progress);
        c.Controls.Add(row);
        c.Controls.Add(correctionStatus);
        c.Controls.Add(Note(S.T("有显卡时模型跑在显卡上（Vulkan），没有就用 CPU，会慢一些。纠错超过十几秒没结果就用原文。",
                                "With a graphics card the model runs on it (Vulkan); without one it uses the CPU, which is slower. If correction takes more than about ten seconds, the text goes in as recognized.")));
        return c;
    }

    Control Vocabulary()
    {
        var c = Column();
        c.Controls.Add(Heading(S.T("常用词", "Your words")));
        c.Controls.Add(Note(S.T("人名、产品名、术语，用逗号或换行隔开。识别时会优先认出这些词，纠错时也会参考。",
                                "Names, products, terms, separated by commas or new lines. Recognition favours them, and correction takes them into account.")));
        var words = new TextBox { Multiline = true, Width = 560, Height = 90, ScrollBars = ScrollBars.Vertical, Text = Prefs.Vocabulary.Replace("\n", "\r\n") };
        words.Leave += (_, _) => { Prefs.Vocabulary = words.Text.Replace("\r\n", "\n"); app.PrefsChanged(); };
        c.Controls.Add(words);
        c.Controls.Add(Toggle(S.T("识别时优先认出这些词和学到的英文词", "Favour these words and learned English words while recognizing"), Prefs.Hotwords, v => Prefs.Hotwords = v));
        c.Controls.Add(Toggle(S.T("参考光标附近的文字（只用于这一次，不保存）", "Use the text around the cursor (for that dictation only, never kept)"), Prefs.UseContext, v => Prefs.UseContext = v));

        c.Controls.Add(Heading(S.T("学到的修正", "Learned fixes")));
        c.Controls.Add(Toggle(S.T("从我对听写结果的修改中学习", "Learn from my fixes to dictated text"), Prefs.LearnFromEdits, v => Prefs.LearnFromEdits = v));
        c.Controls.Add(Note(S.T("刚打进去的字被你改掉时，Cadabra 记下改了什么（只记改动的词）。同样的修改做过两次就会自动套用。可以把 Mac 上的 learned.json 复制到下面的文件夹。",
                                "When you fix words right after they were typed, Cadabra notes the change (just those words). A fix made twice is applied from then on. A learned.json from the Mac can be copied into the folder below.")));
        learnedList.Columns.Add(S.T("识别成", "Heard"), 200);
        learnedList.Columns.Add(S.T("改成", "Meant"), 240);
        learnedList.Columns.Add(S.T("次数", "Times"), 80);
        c.Controls.Add(learnedList);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var delete = new Button { Text = S.T("删除选中", "Delete selected"), AutoSize = true };
        delete.Click += (_, _) =>
        {
            foreach (ListViewItem item in learnedList.SelectedItems) app.Learned.Delete((Guid)item.Tag!);
        };
        var folder = new Button { Text = S.T("打开数据文件夹", "Open data folder"), AutoSize = true };
        folder.Click += (_, _) => { Directory.CreateDirectory(Paths.Data); Process.Start(new ProcessStartInfo(Paths.Data) { UseShellExecute = true }); };
        buttons.Controls.Add(delete);
        buttons.Controls.Add(folder);
        c.Controls.Add(buttons);
        return c;
    }

    Control About()
    {
        var c = Column();
        var version = typeof(SettingsForm).Assembly.GetName().Version;
        c.Controls.Add(new Label { Text = $"Cadabra {version?.ToString(3)}", AutoSize = true, Font = new Font("Segoe UI", 14f, FontStyle.Bold) });
        c.Controls.Add(Note(S.T("本机运行的语音输入：SenseVoice 识别，可选本机大模型纠错。录音和文字都不离开这台电脑。",
                                "Dictation that runs on this computer: SenseVoice for speech, an optional local model for correction. Neither the audio nor the text leaves this computer.")));
        var link = new LinkLabel { Text = "github.com/phg1024/Cadabra", AutoSize = true };
        link.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo("https://github.com/phg1024/Cadabra") { UseShellExecute = true });
        c.Controls.Add(link);
        var log = new LinkLabel { Text = S.T("打开日志", "Open the log"), AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        log.LinkClicked += (_, _) => { if (File.Exists(Cadabra.Log.FilePath)) Process.Start(new ProcessStartInfo(Cadabra.Log.FilePath) { UseShellExecute = true }); };
        c.Controls.Add(log);
        c.Controls.Add(Note(S.T("日志里只有时间和状态，没有听写的文字。", "The log has times and states, never the dictated text.")));
        return c;
    }

    void Learned_Changed()
    {
        learnedList.BeginUpdate();
        learnedList.Items.Clear();
        foreach (var fix in app.Learned.Fixes.OrderByDescending(f => f.LastSeen))
        {
            var item = new ListViewItem(new[] { fix.Heard, fix.Meant, fix.Count.ToString() }) { Tag = fix.Id };
            if (!fix.Confirmed) item.ForeColor = SystemColors.GrayText;
            learnedList.Items.Add(item);
        }
        learnedList.EndUpdate();
    }

    /// <summary>Takes on the app's current state (called whenever it changes).</summary>
    public void UpdateFrom(AppController app)
    {
        if (IsDisposed) return;
        statusLabel.Text = app.StatusLine;
        var corrector = Corrector.Shared;
        downloadButton.Visible = Prefs.Correction && corrector.Status is Corrector.State.NeedsDownload or Corrector.State.Downloading or Corrector.State.Failed;
        downloadButton.Text = corrector.Status == Corrector.State.Downloading ? S.T("取消下载", "Cancel download") : S.T("下载模型", "Download the model");
        progress.Visible = corrector.Status == Corrector.State.Downloading;
        progress.Value = (int)Math.Clamp(corrector.DownloadProgress * 100, 0, 100);
        correctionStatus.Text = corrector.Status switch
        {
            Corrector.State.Off => S.T("纠错已关闭。", "Correction is off."),
            Corrector.State.NeedsDownload => S.T($"需要先下载模型（{Prefs.CorrectionModel.Bytes() / 1e9:0.#} GB）。", $"The model needs downloading first ({Prefs.CorrectionModel.Bytes() / 1e9:0.#} GB)."),
            Corrector.State.Downloading => S.T($"正在下载… {corrector.DownloadProgress:P0}", $"Downloading… {corrector.DownloadProgress:P0}"),
            Corrector.State.Loading => S.T("正在加载模型…", "Loading the model…"),
            Corrector.State.Ready => S.T("纠错已就绪。", "Correction is ready."),
            _ => corrector.Error ?? S.T("出错了", "Something went wrong"),
        };
    }
}

/// <summary>Recent dictations; fixing one here teaches Cadabra the fix at once.</summary>
internal sealed class HistoryForm : Form
{
    readonly AppController app;
    readonly ListView list = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false, MultiSelect = false };
    readonly TextBox editor = new() { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
    HistoryEntry? selected;

    public HistoryForm(AppController app)
    {
        this.app = app;
        Text = S.T("Cadabra 历史记录", "Cadabra History");
        using (var stream = typeof(HistoryForm).Assembly.GetManifestResourceStream("Cadabra.ico")!) Icon = new Icon(stream);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(720, 560);
        Font = new Font("Segoe UI", 9.5f);
        list.Columns.Add(S.T("时间", "Time"), 130);
        list.Columns.Add(S.T("文字", "Text"), 560);
        list.SelectedIndexChanged += (_, _) =>
        {
            selected = list.SelectedItems.Count > 0 ? (HistoryEntry)list.SelectedItems[0].Tag! : null;
            editor.Text = selected?.Text ?? "";
        };
        var save = new Button { Text = S.T("保存修改（并学习）", "Save the fix (and learn it)"), AutoSize = true };
        save.Click += (_, _) => { if (selected != null && editor.Text != selected.Text) app.Edit(selected, editor.Text); };
        var copy = new Button { Text = S.T("复制", "Copy"), AutoSize = true };
        copy.Click += (_, _) => { if (editor.Text.Length > 0) Clipboard.SetText(editor.Text); };
        var delete = new Button { Text = S.T("删除", "Delete"), AutoSize = true };
        delete.Click += (_, _) => { if (selected != null) app.History.Delete(selected.Id); };
        var clear = new Button { Text = S.T("全部清除", "Clear all"), AutoSize = true };
        clear.Click += (_, _) =>
        {
            if (MessageBox.Show(this, S.T("清除全部历史记录？", "Clear the whole history?"), "Cadabra", MessageBoxButtons.OKCancel) == DialogResult.OK) app.History.Clear();
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6) };
        buttons.Controls.AddRange(new Control[] { save, copy, delete, clear });
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        split.Panel1.Controls.Add(list);
        split.Panel2.Controls.Add(editor);
        Controls.Add(split);
        Controls.Add(buttons);
        Fill();
        app.History.Changed += OnChanged;
        FormClosed += (_, _) => app.History.Changed -= OnChanged;
    }

    void OnChanged() { if (IsHandleCreated) BeginInvoke(new Action(Fill)); }

    void Fill()
    {
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var entry in app.History.Entries)
            list.Items.Add(new ListViewItem(new[] { entry.Date.ToLocalTime().ToString("g"), entry.Text.Replace('\n', ' ') }) { Tag = entry });
        list.EndUpdate();
    }
}
