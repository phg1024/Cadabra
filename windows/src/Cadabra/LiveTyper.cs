namespace Cadabra.App;

/// <summary>
/// Types the words recognized so far into the field while the user talks, and turns them into the final
/// text at the end. Only what changed is retyped: backspaces over the part that differs, then the rest,
/// typed as Unicode characters. Not pasted: a paste reads the clipboard whenever the app gets to it, and a
/// late one put a draft's word back into the final text. Stops for good (the bar shows the words instead)
/// once focus leaves the field.
/// </summary>
internal sealed class LiveTyper
{
    /// <summary>What is in the field now, as far as Cadabra put it there.</summary>
    public string Typed { get; private set; } = "";
    TextInjector.Target? target;
    bool stopped = true;

    /// <summary>A recording started in <paramref name="target"/> (null: Cadabra's own window is in front, so nothing is typed).</summary>
    public void Begin(TextInjector.Target? target)
    {
        Typed = "";
        this.target = target;
        stopped = target == null;
    }

    public bool IsTyping => !stopped;

    /// <summary>Shows <paramref name="text"/> in the field; false when it can't (any more).</summary>
    public bool Show(string text)
    {
        if (stopped) return false;
        if (!StillInField() || Uia.Focused() is { IsPassword: true })
        {
            stopped = true;
            return false;
        }
        Replace(text);
        return true;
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

    /// <summary>Turns what was typed into <paramref name="text"/>, if the field still has focus.</summary>
    public bool Finish(string text)
    {
        try
        {
            if (stopped || !StillInField()) return false;
            Replace(text);
            return true;
        }
        finally { End(); }
    }

    /// <summary>Takes out what was typed (a cancelled or empty dictation), if the field still has focus.</summary>
    public void Clear()
    {
        if (!stopped && Typed.Length > 0 && StillInField()) Replace("");
        End();
    }

    public void End()
    {
        target = null;
        Typed = "";
        stopped = true;
    }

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
