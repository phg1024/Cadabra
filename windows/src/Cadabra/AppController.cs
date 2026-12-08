using System.Diagnostics;
using Mode = Cadabra.DictationMode;

namespace Cadabra.App;

/// <summary>
/// The one place that knows whether Cadabra is recording. The hotkey, the tray menu and the bar all go
/// through it, so they can never disagree about the state. Lives on the UI thread.
/// </summary>
internal sealed class AppController : IDisposable
{
    public enum ModelState { Loading, Ready, Failed }

    public Preferences Prefs { get; }
    public HistoryStore History { get; }
    public LearnedFixes Learned => LearnedFixes.Shared;
    public ModelState Model { get; private set; } = ModelState.Loading;
    public string? ModelError { get; private set; }
    public bool IsRecording => keys.IsRecording;
    /// <summary>Recording keeps going after the key is released; the next press ends it.</summary>
    public bool Latched => keys.IsRecording && keys.State.Latched;
    public int Pending { get; private set; }
    public bool HotkeyActive { get; private set; }
    /// <summary>What the recording is for: dictation, or an instruction for rewriting the selection (the rewrite key).</summary>
    public Mode Recording => keys.IsRecording ? keys.State.Mode : Mode.Dictate;
    public event Action? Changed;

    public static readonly TimeSpan MaxRecording = TimeSpan.FromSeconds(300);
    /// <summary>
    /// While recording, the words so far are recognized this often, from at most the last <see cref="PreviewWindow"/>:
    /// the bar shows only the end of them, and a long recording shouldn't cost more each time.
    /// </summary>
    static readonly TimeSpan PreviewEvery = TimeSpan.FromSeconds(0.8), PreviewWindow = TimeSpan.FromSeconds(15);
    /// <summary>Typed into the field, the words are kept up to date for this long; the rest comes at the end.</summary>
    static readonly TimeSpan FieldLimit = TimeSpan.FromSeconds(90);

    readonly AsrEngine engine = new();
    readonly AudioRecorder recorder = new();
    readonly HotkeyMonitor hotkeys;
    readonly Hud hud = new();
    readonly SynchronizationContext ui;
    readonly System.Windows.Forms.Timer armTimer = new();
    readonly System.Windows.Forms.Timer feedbackTimer = new() { Interval = 150 };
    readonly System.Windows.Forms.Timer previewTimer = new() { Interval = (int)PreviewEvery.TotalMilliseconds };
    bool previewBusy;
    /// <summary>Types the words so far into the field while recording (<see cref="LivePreview.Field"/>).</summary>
    readonly LiveTyper typer = new();
    /// <summary>This recording's words go into the field as they come.</summary>
    bool typingLive;
    /// <summary>While rewriting: the selection, read when the recording started.</summary>
    Task<string>? selection;
    DateTime recordingStart;
    /// <summary>Which press starts, finishes, latches or drops a recording (KeyMachine.cs).</summary>
    readonly KeyMachine keys = new();
    readonly List<CancellationTokenSource> jobs = [];

    public AppController(Preferences prefs, HistoryStore history)
    {
        Prefs = prefs;
        History = history;
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        hotkeys = new HotkeyMonitor(prefs.Hotkey, ui);
        armTimer.Interval = (int)KeyMachine.ArmDelay.TotalMilliseconds;
        armTimer.Tick += (_, _) => { armTimer.Stop(); Send(KeyMachine.EventKind.Armed); };
        previewTimer.Tick += (_, _) => Preview();
        feedbackTimer.Tick += (_, _) =>
        {
            feedbackTimer.Stop();
            if (!IsRecording) return;
            if (Prefs.Sounds) Sounds.Start();
            hud.ShowRecording();
        };
        recorder.OnLevel = level => ui.Post(_ =>
        {
            if (!IsRecording) return;
            hud.Level(level);
            if (DateTime.UtcNow - recordingStart > MaxRecording) Send(KeyMachine.EventKind.Finish);
        }, null);
    }

    public void Launch()
    {
        History.Persist = Prefs.SaveHistory;
        _ = LearnedFixes.Shared;   // loads (and cleans up) now rather than in the middle of the first dictation
        LoadModel();
        Corrector.Shared.Changed += () => ui.Post(_ => Changed?.Invoke(), null);
        ApplyCorrection();
        hotkeys.OnDown = () => HotkeyDown(Mode.Dictate);
        hotkeys.OnUp = () => HotkeyUp(Mode.Dictate);
        hotkeys.EditHotkey = Prefs.RewriteKey;
        hotkeys.OnEditDown = () => HotkeyDown(Mode.Rewrite);
        hotkeys.OnEditUp = () => HotkeyUp(Mode.Rewrite);
        hotkeys.OnChord = HotkeyChord;
        hotkeys.OnEscape = () => Cancel();
        HotkeyActive = hotkeys.Start();
        Changed?.Invoke();
    }

    public void Dispose()
    {
        EditWatcher.Shared.Finish();
        hotkeys.Dispose();
        Storage.Flush();
        Corrector.Shared.Dispose();
        engine.Dispose();
    }

    public void LoadModel()
    {
        Model = ModelState.Loading;
        Changed?.Invoke();
        var language = Prefs.Language;
        _ = Task.Run(async () =>
        {
            string? error = null;
            try { await engine.LoadAsync(AsrEngine.DefaultModelDirectory(), language); }
            catch (Exception e) { error = e.Message; Cadabra.Log.Write($"speech model failed to load: {e}"); }
            ui.Post(_ =>
            {
                Model = error == null ? ModelState.Ready : ModelState.Failed;
                ModelError = error;
                Cadabra.Log.Write(error == null ? "ready" : "speech model failed");
                Changed?.Invoke();
            }, null);
        });
    }

    public void ApplyCorrection() => Corrector.Shared.Configure(Prefs.Correction, Prefs.CorrectionModel);

    /// <summary>Settings changed: take on the new hotkey and the like, and save.</summary>
    public void PrefsChanged()
    {
        hotkeys.Hotkey = Prefs.Hotkey;
        hotkeys.EditHotkey = Prefs.RewriteKey;
        History.Persist = Prefs.SaveHistory;
        Prefs.Save();
        Changed?.Invoke();
    }

    /// <summary>The user fixed a dictation in History: counts as made twice.</summary>
    public void Edit(HistoryEntry entry, string text)
    {
        Learned.Learn(entry.Text, text, LearnedFixes.ConfirmAt);
        History.Update(entry.Id, text);
    }

    // MARK: Hotkey

    // (an Alt key was already made harmless by the keyboard hook)
    void HotkeyDown(Mode pressed) => Send(KeyMachine.Event.Down(pressed));
    void HotkeyUp(Mode pressed) => Send(KeyMachine.Event.Up(pressed));
    /// <summary>Alt+Tab, Ctrl+C...: the key may have been a modifier for something else, not a dictation.</summary>
    void HotkeyChord() => Send(KeyMachine.EventKind.Chord);

    /// <summary>Everything that starts, finishes or drops a recording goes through here: keys decides, this does it.</summary>
    KeyMachine.Action Send(KeyMachine.Event e)
    {
        var was = keys.State;
        var action = keys.Handle(e, Prefs.Trigger, DateTime.UtcNow);
        if (keys.State.Kind != KeyMachine.PhaseKind.Arming) armTimer.Stop();
        switch (action.Kind)
        {
            case KeyMachine.ActionKind.Arm:
                armTimer.Stop();
                armTimer.Start();
                break;
            case KeyMachine.ActionKind.Start:
                if (!Start(action.Mode)) keys.Handle(KeyMachine.EventKind.StartFailed, Prefs.Trigger, DateTime.UtcNow);
                break;
            case KeyMachine.ActionKind.Stop:
                if (action.MissedRelease) Cadabra.Log.Write("pressed again while held: the release was missed");
                Finish(was.Mode);
                break;
            case KeyMachine.ActionKind.Cancel:
                Abort(action.Silently);
                break;
            case KeyMachine.ActionKind.Latch:
                UpdateHint();
                Changed?.Invoke();
                break;
        }
        return action;
    }

    // MARK: Recording

    /// <summary>From the tray menu: start (ends with the next hotkey press) or finish.</summary>
    public void ToggleFromMenu() => Send(KeyMachine.EventKind.Toggle);

    /// <summary>Opens the microphone (keys is already recording); false if it couldn't.</summary>
    bool Start(Mode mode)
    {
        try
        {
            recorder.Start(Prefs.Microphone);
        }
        catch (Exception e)
        {
            if (Prefs.Sounds) Sounds.Error();
            hud.Flash(e.Message);
            return false;
        }
        EditWatcher.Shared.Finish();
        selection = mode == Mode.Rewrite ? TextInjector.Selection() : null;
        recordingStart = DateTime.UtcNow;
        // Into the field only when nothing earlier is still on its way there.
        typingLive = Prefs.LivePreview == LivePreview.Field && Prefs.AutoPaste && mode == Mode.Dictate && Pending == 0;
        if (typingLive) typer.Begin(TextInjector.Target.Current());
        hud.LiveText = "";
        if (Prefs.LivePreview != LivePreview.Off) previewTimer.Start();
        UpdateHint();
        Cadabra.Log.Write(mode == Mode.Rewrite ? "recording an instruction" : "recording");
        // Sound and bar wait a moment, so a quick Alt+Tab shows nothing at all.
        feedbackTimer.Start();
        Changed?.Invoke();
        return true;
    }

    void UpdateHint()
    {
        bool again = Latched || Prefs.Trigger == TriggerMode.Toggle;
        hud.Hint = Recording == Mode.Rewrite
            ? (again ? S.T("说要怎么改 · 再按一下结束", "Say how to change it · press again to finish") : S.T("说要怎么改 · 松开结束", "Say how to change it · release to finish"))
            : again ? S.T($"再按 {Prefs.Hotkey.Title()} 结束 · Esc 取消", $"Press {Prefs.Hotkey.Title()} again to finish · Esc cancels")
                    : S.T("松开结束 · Esc 取消", "Release to finish · Esc cancels");
    }

    /// <summary>keys has just stopped a recording of <paramref name="mode"/>: recognize it and deliver it.</summary>
    void Finish(Mode mode)
    {
        var target = TextInjector.Target.Current();
        var context = Prefs.UseContext && (Prefs.Hotwords || Prefs.Correction) ? Uia.Context() : null;
        // What live typing put in the field is this dictation, not the text around it: given as context, the
        // corrector would copy the draft's mishearings back.
        bool live = typingLive;
        if (live && typer.Typed.Length > 0) context = context?.Without(typer.Typed);
        var instructionFor = selection;
        var samples = FinishRecording();
        double duration = (double)samples.Length / AsrEngine.SampleRate;
        double rms = samples.Length == 0 ? 0 : Math.Sqrt(samples.Sum(v => (double)v * v) / samples.Length);
        Cadabra.Log.Write($"stopped: {duration:0.0} s");
        if (duration < 0.3 || rms < 0.001)
        {
            if (live) typer.Clear();
            if (Prefs.Sounds) Sounds.Error();
            hud.Flash(duration < 0.3 ? S.T("录音太短", "Too short") : S.T("没有听到声音", "Didn’t hear anything"));
            return;
        }
        if (Prefs.Sounds) Sounds.Stop();
        if (mode == Mode.Rewrite && instructionFor != null)
        {
            Rewrite(samples, instructionFor, target, context);
            return;
        }
        Pending++;
        hud.ShowTranscribing();
        Changed?.Invoke();
        var cancel = new CancellationTokenSource();
        jobs.Add(cancel);
        _ = Run(samples, target, context, cancel, live);
    }

    async Task Run(float[] samples, TextInjector.Target? target, FocusContext? context, CancellationTokenSource cancel, bool live)
    {
        bool delivered = false;
        try
        {
            var hotwords = Prefs.Hotwords ? Prefs.VocabularyTerms.Concat(Learned.Hotwords).Concat(context?.Words() ?? []).ToList() : [];
            var transcript = await engine.TranscribeAsync(samples, hotwords, cancel.Token);
            if (cancel.IsCancellationRequested) return;
            var recognized = Learned.Apply(RepeatedEnding.Fix(transcript.Text));
            string? corrected = null, translated = null;
            bool untranslated = false;
            if (Prefs.Correction && Prefs.TranslateToEnglish && recognized.Length > 0)
            {
                // Waits for the model even while it loads: the user asked for English.
                hud.ShowWorking(S.T($"正在翻译：{recognized}", $"Translating: {recognized}"));
                var vocabulary = string.Join(", ", new[] { Prefs.Vocabulary }.Concat(Learned.Terms.Take(30)).Where(s => s.Length > 0));
                var clock = Stopwatch.StartNew();
                try
                {
                    await Corrector.Shared.ReadyAsync(cancel.Token);
                    translated = await Corrector.Shared.TranslateAsync(recognized, vocabulary, Learned.HintsFor(recognized), context);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e)
                {
                    untranslated = true;
                    Cadabra.Log.Write($"translation left the text as said: {e.GetType().Name}");
                }
                Cadabra.Log.Write($"recognized in {transcript.Latency * 1000:0} ms, translated in {clock.ElapsedMilliseconds} ms");
            }
            else if (Prefs.Correction && recognized.Length > 0)
            {
                if (Corrector.Shared.IsReady)
                {
                    var vocabulary = string.Join(", ", new[] { Prefs.Vocabulary }.Concat(Learned.Terms.Take(30)).Where(s => s.Length > 0));
                    var clock = Stopwatch.StartNew();
                    try
                    {
                        corrected = await Corrector.Shared.CorrectAsync(recognized, vocabulary, Learned.HintsFor(recognized), Learned.Keep(Prefs.Vocabulary), context);
                    }
                    catch (Exception e) { Cadabra.Log.Write($"correction left the text as it was: {e.GetType().Name}"); }
                    Cadabra.Log.Write($"recognized in {transcript.Latency * 1000:0} ms, corrected in {clock.ElapsedMilliseconds} ms, changed: {corrected != null && corrected != recognized}");
                }
                else
                {
                    // Never wait for a model that is still loading (it can take many seconds).
                    Cadabra.Log.Write($"recognized in {transcript.Latency * 1000:0} ms, correction skipped: model not loaded");
                }
            }
            else
            {
                Cadabra.Log.Write($"recognized in {transcript.Latency * 1000:0} ms");
            }
            if (cancel.IsCancellationRequested) return;
            delivered = true;
            await DeliverAsync(transcript, translated ?? corrected ?? recognized, target, live: live, learn: translated == null);
            if (untranslated && !IsRecording) hud.Flash(S.T("没能翻译成英文，输入的是原话", "Couldn’t translate it; typed as said"));
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Cadabra.Log.Write($"dictation failed: {e}");
            if (!IsRecording) hud.Flash(e.Message);
        }
        finally
        {
            if (live && !delivered) typer.Clear();   // cancelled or failed: the draft comes out again
            jobs.Remove(cancel);
            Pending--;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Cancels the recording or, with esc after it, the dictations still being recognized. Returns whether
    /// anything was cancelled (esc then goes no further).
    /// </summary>
    public bool Cancel(bool silently = false)
    {
        selection = null;
        if (Send(silently ? KeyMachine.EventKind.CancelSilently : KeyMachine.EventKind.Cancel).Kind == KeyMachine.ActionKind.Cancel) return true;
        if (silently || jobs.Count == 0) return false;
        foreach (var job in jobs) job.Cancel();
        hud.Flash(S.T("已取消", "Cancelled"));
        return true;
    }

    /// <summary>keys has just dropped the recording.</summary>
    void Abort(bool silently)
    {
        selection = null;
        FinishRecording();
        if (typingLive) typer.Clear();
        if (silently) hud.HideBar(); else hud.Flash(S.T("已取消", "Cancelled"));
        Cadabra.Log.Write("cancelled");
    }

    /// <summary>
    /// Recognizes what has been said so far, for the field or the bar. Skipped while the last one is still
    /// running, so it never queues up in front of the final recognition.
    /// </summary>
    void Preview()
    {
        if (!IsRecording || previewBusy) return;
        // In the field the whole text is needed (it's edited in place); past FieldLimit it waits for the end.
        bool inField = typingLive && typer.IsTyping;
        if (inField && DateTime.UtcNow - recordingStart > FieldLimit) return;
        var audio = recorder.Recent((inField ? FieldLimit : PreviewWindow).TotalSeconds);
        if (audio.Length < AsrEngine.SampleRate / 2) return;
        var hotwords = Prefs.Hotwords ? Prefs.VocabularyTerms.Concat(Learned.Hotwords).ToList() : [];
        previewBusy = true;
        _ = PreviewAsync(audio, hotwords, recordingStart, inField);
    }

    async Task PreviewAsync(float[] audio, List<string> hotwords, DateTime session, bool inField)
    {
        try
        {
            var transcript = await engine.TranscribeAsync(audio, hotwords);
            if (!IsRecording || recordingStart != session) return;
            var text = Learned.Apply(RepeatedEnding.Fix(transcript.Text));   // as the final text gets
            // Typed into the field; where that stopped working, shown in the bar instead.
            if (inField && typer.Show(text)) hud.LiveText = "";
            else hud.LiveText = text;
        }
        catch (Exception e) { Cadabra.Log.Write($"preview failed: {e.GetType().Name}"); }
        finally { previewBusy = false; }
    }

    float[] FinishRecording()
    {
        feedbackTimer.Stop();
        previewTimer.Stop();
        hud.LiveText = "";
        var samples = recorder.Stop();
        Changed?.Invoke();
        return samples;
    }

    /// <summary>
    /// The rewrite key: the recording is an instruction for the selection (or, with none, for new text at the
    /// cursor), carried out by the correction model; the answer replaces the selection.
    /// </summary>
    void Rewrite(float[] samples, Task<string> selected, TextInjector.Target? target, FocusContext? context)
    {
        selection = null;
        if (!Prefs.Correction || !(Prefs.CorrectionModel.IsDownloaded() || Corrector.Shared.IsReady))
        {
            hud.Flash(S.T("改写要用本机大模型：先在 设置 › 纠错 里打开并下载", "Rewriting needs the local model: turn on correction in Settings › Correction and download it"), 3.5);
            return;
        }
        Pending++;
        hud.ShowTranscribing();
        Changed?.Invoke();
        var cancel = new CancellationTokenSource();
        jobs.Add(cancel);
        _ = RunRewrite(samples, selected, target, context, cancel);
    }

    async Task RunRewrite(float[] samples, Task<string> selected, TextInjector.Target? target, FocusContext? context, CancellationTokenSource cancel)
    {
        try
        {
            var hotwords = Prefs.Hotwords ? Prefs.VocabularyTerms.Concat(Learned.Hotwords).Concat(context?.Words() ?? []).ToList() : [];
            var instruction = await engine.TranscribeAsync(samples, hotwords, cancel.Token);
            var text = await selected;
            if (cancel.IsCancellationRequested) return;
            if (instruction.Text.Length == 0)
            {
                if (!IsRecording) hud.Flash(S.T("没有识别出文字", "No speech recognized"));
                return;
            }
            hud.ShowWorking(text.Length == 0 ? S.T($"正在写：{instruction.Text}", $"Writing: {instruction.Text}")
                                             : S.T($"正在改：{instruction.Text}", $"Rewriting: {instruction.Text}"));
            await Corrector.Shared.ReadyAsync(cancel.Token);
            var clock = Stopwatch.StartNew();
            var result = await Corrector.Shared.RewriteAsync(text.Length == 0 ? null : text, instruction.Text, text.Length == 0 ? context : null);
            Cadabra.Log.Write($"rewrote {text.Length} characters into {result.Length} in {clock.ElapsedMilliseconds} ms");
            if (cancel.IsCancellationRequested) return;
            await DeliverAsync(instruction, result, target, dictated: false);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Cadabra.Log.Write($"rewrite failed: {e}");
            if (!IsRecording) hud.Flash(e is TimeoutException ? S.T("改写超时了", "The rewrite took too long") : e.Message, 3);
        }
        finally
        {
            jobs.Remove(cancel);
            Pending--;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Types or copies the text. <paramref name="dictated"/>: the user's own words (learned from, the trailing
    /// period setting applied), not a rewrite. <paramref name="live"/>: the words may already be in the field
    /// (<see cref="LiveTyper"/>); they are turned into the final text there.
    /// </summary>
    /// <summary><paramref name="learn"/>: the user's fixes to it are mishearings to learn from (not for a translation).</summary>
    async Task DeliverAsync(Transcript transcript, string text, TextInjector.Target? target, bool dictated = true, bool live = false, bool learn = true)
    {
        if (dictated && Prefs.DropTrailingPeriod && text.Length > 0 && "。.".Contains(text[^1])) text = text[..^1];
        if (text.Length == 0)
        {
            if (live) typer.Clear();
            if (!IsRecording) hud.Flash(S.T("没有识别出文字", "No speech recognized"));
            return;
        }
        var id = History.Add(transcript, text);
        TextInjector.Refusal? refusal = null;
        bool pasted = false, leftBehind = false, overLive = false;
        if (live && typer.Typed.Length > 0)
        {
            if (await typer.FinishAsync(text)) pasted = overLive = true;
            else
            {
                // Part of it is already in a field that can't be reached now, or that no longer shows it before
                // the caret: typing all of it on top would write the start twice, and deleting blind could take
                // the user's own text, so it only goes on the clipboard.
                leftBehind = true;
                refusal = TextInjector.Refusal.FocusMoved;
            }
        }
        else if (Prefs.AutoPaste)
        {
            if (live) typer.End();
            refusal = TextInjector.Paste(text, Prefs.RestoreClipboard, target);
            pasted = refusal == null;
        }
        if (!pasted) TextInjector.Copy(text);
        Cadabra.Log.Write(pasted ? (overLive ? "pasted over the live text" : "pasted") : $"copied ({refusal?.ToString() ?? "auto-paste off"})");
        if (pasted)
        {
            // The user's clipboard goes back once the text shows up in the field; if the field can be read
            // and the text isn't there, the paste didn't take and the dictation stays on the clipboard.
            var check = new System.Windows.Forms.Timer { Interval = 400 };
            check.Tick += async (_, _) =>
            {
                check.Stop();
                check.Dispose();
                var landed = await Task.Run(() => TextInjector.Landed(text));
                ClipboardSwap.Settle(restore: landed != false);
                if (landed == false && !IsRecording) hud.Flash(S.T("没能粘贴：已复制，Ctrl+V 粘贴", "Couldn’t paste. Copied: press Ctrl+V"));
            };
            check.Start();
            if (dictated && learn && Prefs.LearnFromEdits)
            {
                EditWatcher.Shared.Begin(text, edited =>
                {
                    var fixes = Learned.Learn(text, edited);
                    if (fixes.Count > 0) History.Update(id, edited);
                });
            }
        }
        if (IsRecording) return;
        switch (refusal)
        {
            case TextInjector.Refusal.FocusMoved when leftBehind:
                hud.Flash(S.T("没有改动输入框：完整结果已复制，Ctrl+V 粘贴", "Left the field as it was: the whole text is copied, press Ctrl+V"));
                break;
            case TextInjector.Refusal.FocusMoved:
                hud.Flash(S.T("窗口换了，没有粘贴：已复制，Ctrl+V 粘贴", "Focus moved, so nothing was pasted. Copied: press Ctrl+V"));
                break;
            case TextInjector.Refusal.SecureField:
                hud.Flash(S.T("密码框里不粘贴：已复制", "Not pasted into a password field. Copied"));
                break;
            default:
                hud.Done(pasted);
                break;
        }
    }

    // MARK: Menu text

    public string StatusLine
    {
        get
        {
            if (IsRecording) return Latched ? S.T($"正在听… 再按 {Prefs.Hotkey.Title()} 结束", $"Listening… press {Prefs.Hotkey.Title()} again to finish") : S.T("正在听…", "Listening…");
            if (Pending > 0) return S.T("识别中…", "Transcribing…");
            return Model switch
            {
                ModelState.Loading => S.T("正在加载模型…", "Loading model…"),
                ModelState.Failed => ModelError ?? S.T("模型加载失败", "The model failed to load"),
                _ when !HotkeyActive => S.T("快捷键没有生效", "The shortcut isn’t working"),
                _ => Prefs.Trigger == TriggerMode.Toggle ? S.T($"按 {Prefs.Hotkey.Title()} 开始说话", $"Press {Prefs.Hotkey.Title()} to start talking")
                                                         : S.T($"按住 {Prefs.Hotkey.Title()} 说话", $"Hold {Prefs.Hotkey.Title()} and talk"),
            };
        }
    }
}
