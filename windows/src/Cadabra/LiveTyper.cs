namespace Cadabra.App;

/// <summary>
/// Types the words recognized so far into the field while the user talks, and turns them into the final
/// text at the end. Only what changed is retyped: backspaces over the part that differs, then the rest,
/// typed as Unicode characters. Not pasted: a paste reads the clipboard whenever the app gets to it, and a
/// late one put a draft's word back into the final text.
///
/// It never deletes what it can't see is its own: before any backspace, the field must show exactly what was
/// typed right before the caret, with nothing selected. Fields that don't say where their caret is (remote
/// desktops, terminals) get nothing typed live: the bar shows the words and the result is pasted at the end.
/// Stops for good (the bar shows the words instead) once focus leaves the field, or the field hasn't shown
/// the typed words for <see cref="GiveUpAfter"/>; then nothing more is deleted.
/// </summary>
internal sealed class LiveTyper
{
    /// <summary>What is in the field now, as far as Cadabra put it there.</summary>
    public string Typed { get; private set; } = "";
    TextInjector.Target? target;
    bool stopped = true;
    /// <summary>Counts recordings, so a finish that waited doesn't act on a newer one.</summary>
    int session;
    /// <summary>Since when the field hasn't shown the typed words before the caret (typing on its way, or something changed).</summary>
    DateTime? unconfirmedSince;

    /// <summary>How long the field may go without showing the typed words before live typing stops.</summary>
    static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(2);
    /// <summary>At the end, how long to wait for the last typing to show up before leaving the field alone.</summary>
    static readonly TimeSpan FinishWait = TimeSpan.FromMilliseconds(600);

    /// <summary>A recording started in <paramref name="target"/> (null: Cadabra's own window is in front, so nothing is typed).</summary>
    public void Begin(TextInjector.Target? target)
    {
        session++;
        Typed = "";
        unconfirmedSince = null;
        this.target = target;
        stopped = target == null;
    }

    public bool IsTyping => !stopped;

    /// <summary>Shows <paramref name="text"/> in the field; false when it can't (any more).</summary>
    public bool Show(string text)
    {
        if (stopped) return false;
        if (!StillInField())
        {
            Stop("focus moved");
            return false;
        }
        var field = Uia.Focused();
        if (field is { IsPassword: true })
        {
            Stop("a password field has focus");
            return false;
        }
        switch (field == null ? Uia.CaretCheck.Unreadable : Uia.CheckCaret(field, Typed))
        {
            case Uia.CaretCheck.Matches:
                unconfirmedSince = null;
                Replace(text);
                return true;
            case Uia.CaretCheck.Unreadable when Typed.Length == 0:
                Stop("the field doesn't say where its caret is");
                return false;
            default:
                // Most often the last typing hasn't landed yet: leave the field alone this time.
                unconfirmedSince ??= DateTime.UtcNow;
                if (DateTime.UtcNow - unconfirmedSince > GiveUpAfter)
                {
                    Stop("the field no longer shows the typed words before the caret");
                    return false;
                }
                return true;
        }
    }

    /// <summary>The typed words sit right before the caret of the focused field.</summary>
    bool Confirmed() => Uia.Focused() is { IsPassword: false } field && Uia.CheckCaret(field, Typed) == Uia.CaretCheck.Matches;

    void Stop(string why)
    {
        Cadabra.Log.Write($"live typing stopped: {why} ({Cadabra.Text.Length(Typed)} characters typed)");
        stopped = true;
    }

    /// <summary>
    /// The same window in front and, as far as can be told, the same field. Some apps (Electron, browsers)
    /// hand out a new element for the focused field now and then, so there the field counts as the same
    /// while it still holds what was typed.
    /// </summary>
    bool StillInField()
    {
        if (target == null || Native.GetForegroundWindow() != target.Window) return false;
        if (target.Field == null || Uia.Focused() is not { } now) return true;
        if (Uia.Same(target.Field, now)) return true;
        if (Uia.Read(now) is not { } read) return true;
        return Typed.Length == 0 || read.Text.Contains(Typed, StringComparison.Ordinal);
    }

    /// <summary>
    /// Turns what was typed into <paramref name="text"/>, once the field shows what was typed (the last typing
    /// may still be on its way). False, with the field left as it is, when it doesn't in time or focus moved.
    /// </summary>
    public async Task<bool> FinishAsync(string text)
    {
        int session = this.session;
        try
        {
            if (stopped) return false;
            var deadline = DateTime.UtcNow + FinishWait;
            while (true)
            {
                if (session != this.session || !StillInField()) return false;
                if (Confirmed())
                {
                    Replace(text);
                    return true;
                }
                if (DateTime.UtcNow > deadline)
                {
                    Cadabra.Log.Write("finish: the field doesn't show the typed words before the caret; left it alone");
                    return false;
                }
                await Task.Delay(60);
            }
        }
        finally { if (session == this.session) End(); }
    }

    /// <summary>Takes out what was typed (a cancelled or empty dictation), if the field still shows it before the caret.</summary>
    public void Clear()
    {
        if (stopped || Typed.Length == 0 || !StillInField())
        {
            End();
            return;
        }
        if (Confirmed())
        {
            Replace("");
            End();
            return;
        }
        // The last typing may still be on its way: look once more, unless something else started meanwhile.
        var (typed, target, session) = (Typed, this.target, this.session);
        End();
        _ = Task.Delay(400).ContinueWith(_ =>
        {
            if (session != this.session || !stopped || target == null || Native.GetForegroundWindow() != target.Window) return;
            if (Uia.Focused() is { IsPassword: false } field && Uia.CheckCaret(field, typed) == Uia.CaretCheck.Matches)
                TextInjector.SendBackspaces(Cadabra.Text.Length(typed));
            else
                Cadabra.Log.Write("clear: the field doesn't show the typed words before the caret; left them");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public void End()
    {
        target = null;
        Typed = "";
        stopped = true;
        unconfirmedSince = null;
    }

    /// <summary>Only after <see cref="Uia.CheckCaret"/> found the typed words right before the caret.</summary>
    void Replace(string text)
    {
        var before = Cadabra.Text.Chars(Typed);
        var after = Cadabra.Text.Chars(text);
        int common = Shared(before, after);
        if (Debug) Cadabra.Log.Write($"live: field '{FieldText()}' typed '{Typed}' -> '{text}': {before.Count - common} back, '{string.Concat(after.Skip(common))}'");
        TextInjector.SendBackspaces(before.Count - common);
        TextInjector.TypeText(string.Concat(after.Skip(common)));
        Typed = text;
    }

    /// <summary>CADABRA_DEBUG_LIVE: each step goes to the log with what the field held before it (for tests only: it logs the text).</summary>
    static readonly bool Debug = Environment.GetEnvironmentVariable("CADABRA_DEBUG_LIVE") != null;

    static string FieldText()
    {
        if (Uia.Focused() is not { } f) return $"? (no focused element; window {Native.GetForegroundWindow()})";
        return Uia.Read(f) is { } r ? r.Text : $"? (focused: {f.Element.Current.ControlType.ProgrammaticName} '{f.Element.Current.Name}', window {Native.GetForegroundWindow()})";
    }

    /// <summary>How many characters two texts share at the start: what needn't be retyped.</summary>
    public static int Shared(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        int n = 0;
        while (n < a.Count && n < b.Count && a[n] == b[n]) n++;
        return n;
    }
}
