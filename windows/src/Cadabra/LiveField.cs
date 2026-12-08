namespace Cadabra.App;

/// <summary>
/// The field a dictation types into while the user talks: what the shared core (<see cref="Dictations"/>) needs
/// to know about it, and the edits it asks for. The core never has anything deleted it can't see is its own:
/// the field must show exactly what was typed right before the caret.
/// </summary>
internal static class LiveField
{
    /// <summary>How much of the text before the caret to read: more than a dictation types (90 s of speech).</summary>
    const int ReadLimit = 4000;

    /// <summary>The field as it is now, for a dictation that started in <paramref name="target"/>.</summary>
    public static Dictations.Field Read(TextInjector.Target? target)
    {
        if (target == null || Native.GetForegroundWindow() != target.Window) return Dictations.Field.Moved;
        var field = Uia.Focused();
        if (field is { IsPassword: true }) return new(Dictations.Focus.Secure);
        if (field == null) return new(Dictations.Focus.Same);
        var (before, selected) = Uia.BeforeCaret(field, ReadLimit);
        return new(Dictations.Focus.Same, before, selected);
    }

    /// <summary>
    /// Backspaces over <paramref name="backspaces"/> characters, then types <paramref name="insert"/> as Unicode
    /// characters. Not pasted: a paste reads the clipboard whenever the app gets to it, and a late one put a
    /// draft's word back into the final text.
    /// </summary>
    public static void Perform(int backspaces, string insert)
    {
        if (Debug) Cadabra.Log.Write($"live: {backspaces} back, '{insert}'");
        TextInjector.SendBackspaces(backspaces);
        if (insert.Length > 0) TextInjector.TypeText(insert);
    }

    /// <summary>CADABRA_DEBUG_LIVE: each edit goes to the log (for tests only: it logs the text).</summary>
    static readonly bool Debug = Environment.GetEnvironmentVariable("CADABRA_DEBUG_LIVE") != null;
}
