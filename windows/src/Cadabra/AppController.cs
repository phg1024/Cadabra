using System.Diagnostics;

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
    public bool IsRecording { get; private set; }
    public bool Latched { get; private set; }
    public int Pending { get; private set; }
    public bool HotkeyActive { get; private set; }
    public event Action? Changed;

    public static readonly TimeSpan MaxRecording = TimeSpan.FromSeconds(300);
    static readonly TimeSpan HoldThreshold = TimeSpan.FromSeconds(0.35);
    /// <summary>The microphone opens this long after the key goes down, so Alt+Tab never touches it.</summary>
    static readonly TimeSpan ArmDelay = TimeSpan.FromSeconds(0.12);
    /// <summary>Another key this soon after the dictation key means it was a modifier (Alt+Tab) and the recording is dropped.</summary>
    static readonly TimeSpan ChordWindow = TimeSpan.FromSeconds(0.5);

    readonly AsrEngine engine = new();
    readonly AudioRecorder recorder = new();
    readonly HotkeyMonitor hotkeys;
    readonly Hud hud = new();
    readonly SynchronizationContext ui;
    readonly System.Windows.Forms.Timer armTimer = new();
    readonly System.Windows.Forms.Timer feedbackTimer = new() { Interval = 150 };
    DateTime pressTime;
    DateTime recordingStart;
    bool pressStartedRecording;
    bool armed;
    TriggerMode armedTrigger;
    readonly List<CancellationTokenSource> jobs = [];

    public AppController(Preferences prefs, HistoryStore history)
    {
        Prefs = prefs;
        History = history;
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        hotkeys = new HotkeyMonitor(prefs.Hotkey, ui);
        armTimer.Tick += (_, _) => { armTimer.Stop(); if (!armed) return; armed = false; pressStartedRecording = Start(armedTrigger == TriggerMode.Toggle); };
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
            if (DateTime.UtcNow - recordingStart > MaxRecording) Stop();
        }, null);
    }

    public void Launch()
    {
        History.Persist = Prefs.SaveHistory;
        _ = LearnedFixes.Shared;   // loads (and cleans up) now rather than in the middle of the first dictation
        LoadModel();
        Corrector.Shared.Changed += () => ui.Post(_ => Changed?.Invoke(), null);
        ApplyCorrection();
        hotkeys.OnDown = HotkeyDown;
        hotkeys.OnUp = HotkeyUp;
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

    void HotkeyDown()
    {
        pressTime = DateTime.UtcNow;
        if (Prefs.Hotkey is Hotkey.RightAlt or Hotkey.LeftAlt) TextInjector.DefuseAlt();
        if (IsRecording)
        {
            // Held-to-talk never sees a second press, unless the release went missing: stop then too.
            if (Prefs.Trigger == TriggerMode.Auto && !Latched) Cadabra.Log.Write("pressed again while held: the release was missed");
            Stop();
            return;
        }
        armed = true;
        armedTrigger = Prefs.Trigger;
        armTimer.Interval = (int)ArmDelay.TotalMilliseconds;
        armTimer.Start();
    }

    void HotkeyUp()
    {
        if (armed)
        {
            // Released before the microphone opened: a quick tap, which starts a hands-free recording.
            armed = false;
            armTimer.Stop();
            if (Prefs.Trigger != TriggerMode.PushToTalk) Start(latched: true);
            return;
        }
        bool fromPress = pressStartedRecording;
        pressStartedRecording = false;
        if (!IsRecording || !fromPress) return;
        switch (Prefs.Trigger)
        {
            case TriggerMode.PushToTalk:
                Stop();
                break;
            case TriggerMode.Auto:
                if (DateTime.UtcNow - pressTime >= HoldThreshold) Stop();
                else { Latched = true; UpdateHint(); Changed?.Invoke(); }   // a tap: keep listening until the next press
                break;
        }
    }

    /// <summary>Alt+Tab, Ctrl+C...: the key was a modifier for something else, not a dictation.</summary>
    void HotkeyChord()
    {
        armed = false;
        armTimer.Stop();
        if (DateTime.UtcNow - pressTime >= ChordWindow) return;
        if (IsRecording && pressStartedRecording) Cancel(silently: true);
        pressStartedRecording = false;
    }

    // MARK: Recording

    /// <summary>From the tray menu: start (ends with the next hotkey press) or finish.</summary>
    public void ToggleFromMenu()
    {
        if (IsRecording) Stop(); else Start(latched: true);
    }

    bool Start(bool latched)
    {
        if (IsRecording) return false;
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
        Latched = latched;
        IsRecording = true;
        recordingStart = DateTime.UtcNow;
        UpdateHint();
        Cadabra.Log.Write("recording");
        // Sound and bar wait a moment, so a quick Alt+Tab shows nothing at all.
        feedbackTimer.Start();
        Changed?.Invoke();
        return true;
    }

    void UpdateHint() => hud.Hint = Latched || Prefs.Trigger == TriggerMode.Toggle
        ? S.T($"再按 {Prefs.Hotkey.Title()} 结束 · Esc 取消", $"Press {Prefs.Hotkey.Title()} again to finish · Esc cancels")
        : S.T("松开结束 · Esc 取消", "Release to finish · Esc cancels");

    public void Stop()
    {
        if (!IsRecording) return;
        var target = TextInjector.Target.Current();
        var context = Prefs.UseContext && (Prefs.Hotwords || Prefs.Correction) ? Uia.Context() : null;
        var samples = FinishRecording();
        double duration = (double)samples.Length / AsrEngine.SampleRate;
        double rms = samples.Length == 0 ? 0 : Math.Sqrt(samples.Sum(v => (double)v * v) / samples.Length);
        Cadabra.Log.Write($"stopped: {duration:0.0} s");
        if (duration < 0.3 || rms < 0.001)
        {
            if (Prefs.Sounds) Sounds.Error();
            hud.Flash(duration < 0.3 ? S.T("录音太短", "Too short") : S.T("没有听到声音", "Didn’t hear anything"));
            return;
        }
        if (Prefs.Sounds) Sounds.Stop();
        Pending++;
        hud.ShowTranscribing();
        Changed?.Invoke();
        var cancel = new CancellationTokenSource();
        jobs.Add(cancel);
        _ = Run(samples, target, context, cancel);
    }

    async Task Run(float[] samples, TextInjector.Target? target, FocusContext? context, CancellationTokenSource cancel)
    {
        try
        {
            var hotwords = Prefs.Hotwords ? Prefs.VocabularyTerms.Concat(Learned.Hotwords).Concat(context?.Words() ?? []).ToList() : [];
            var transcript = await engine.TranscribeAsync(samples, hotwords, cancel.Token);
            if (cancel.IsCancellationRequested) return;
            var recognized = Learned.Apply(RepeatedEnding.Fix(transcript.Text));
            string? corrected = null;
            if (Prefs.Correction && recognized.Length > 0)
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
            Deliver(transcript, corrected ?? recognized, target);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Cadabra.Log.Write($"dictation failed: {e}");
            if (!IsRecording) hud.Flash(e.Message);
        }
        finally
        {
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
        armed = false;
        armTimer.Stop();
        if (IsRecording)
        {
            FinishRecording();
            if (silently) hud.HideBar(); else hud.Flash(S.T("已取消", "Cancelled"));
            Cadabra.Log.Write("cancelled");
            return true;
        }
        if (silently || jobs.Count == 0) return false;
        foreach (var job in jobs) job.Cancel();
        hud.Flash(S.T("已取消", "Cancelled"));
        return true;
    }

    float[] FinishRecording()
    {
        feedbackTimer.Stop();
        var samples = recorder.Stop();
        IsRecording = false;
        Latched = false;
        pressStartedRecording = false;
        Changed?.Invoke();
        return samples;
    }

    /// <summary>Types or copies the text.</summary>
    void Deliver(Transcript transcript, string text, TextInjector.Target? target)
    {
        if (Prefs.DropTrailingPeriod && text.Length > 0 && "。.".Contains(text[^1])) text = text[..^1];
        if (text.Length == 0)
        {
            if (!IsRecording) hud.Flash(S.T("没有识别出文字", "No speech recognized"));
            return;
        }
        var id = History.Add(transcript, text);
        TextInjector.Refusal? refusal = null;
        bool pasted = false;
        if (Prefs.AutoPaste)
        {
            refusal = TextInjector.Paste(text, Prefs.RestoreClipboard, target);
            pasted = refusal == null;
        }
        if (!pasted) TextInjector.Copy(text);
        Cadabra.Log.Write(pasted ? "pasted" : $"copied ({refusal?.ToString() ?? "auto-paste off"})");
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
            if (Prefs.LearnFromEdits)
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
            case TextInjector.Refusal.FocusMoved:
                hud.Flash(S.T("窗口换了，没有粘贴：已复制，Ctrl+V 粘贴", "Focus moved, so nothing was pasted. Copied: press Ctrl+V"));
                break;
            case TextInjector.Refusal.SecureField:
                hud.Flash(S.T("密码框里不粘贴：已复制", "Not pasted into a password field. Copied"));
                break;
            default:
                hud.Flash(pasted ? text : S.T($"已复制：{text}", $"Copied: {text}"), 1.4);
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
