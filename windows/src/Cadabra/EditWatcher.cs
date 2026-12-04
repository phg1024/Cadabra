namespace Cadabra.App;

/// <summary>
/// After a paste, watches the text field it went into for a little while. If the user fixes words in what
/// was just typed, reports the typed and fixed text. Reads only the focused field, through UI Automation;
/// apps that don't expose their text are simply skipped.
/// </summary>
internal sealed class EditWatcher
{
    public static readonly EditWatcher Shared = new();
    static readonly TimeSpan WatchFor = TimeSpan.FromSeconds(120);

    sealed class Watch
    {
        public required Uia.Field Field;
        public required string Typed, Before, After;
        public required DateTime Started;
        public required Action<string> OnEdit;
        /// <summary>The user's version, once it has stayed the same for two polls; half-typed words never get here.</summary>
        public required string Latest, Candidate;
    }

    Watch? watch;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    System.Windows.Forms.Timer? pending;
    bool polling;

    EditWatcher() => timer.Tick += async (_, _) => await Poll();

    /// <summary>Call right after pasting <paramref name="typed"/>. <paramref name="onEdit"/> gets the user's version of it, once they are done.</summary>
    public void Begin(string typed, Action<string> onEdit)
    {
        Finish();
        // Let the target app handle Ctrl+V first.
        pending = new System.Windows.Forms.Timer { Interval = 500 };
        var mine = pending;
        mine.Tick += async (_, _) =>
        {
            mine.Stop();
            if (pending != mine) return;
            pending = null;
            await Attach(typed, onEdit);
        };
        mine.Start();
    }

    /// <summary>Ends the current watch and reports an edit, if there was one.</summary>
    public void Finish()
    {
        pending?.Stop();
        pending = null;
        timer.Stop();
        if (watch is not { } w) return;
        watch = null;
        Cadabra.Log.Write($"watch ended, edited: {w.Latest != w.Typed}");
        if (w.Latest != w.Typed) w.OnEdit(w.Latest);
    }

    async Task Attach(string typed, Action<string> onEdit)
    {
        var (field, read) = await Task.Run(() =>
        {
            var f = Uia.Focused();
            return (f, f == null || f.IsPassword ? null : Uia.Read(f));
        });
        if (field == null || read is not { } value || value.Text.Length > 100_000)
        {
            Cadabra.Log.Write("no readable text field has focus");
            return;
        }
        var text = value.Text;
        // The caret sits right after what was pasted; fall back to the last place the text appears.
        int start = -1;
        if (value.Caret is int caret && caret >= typed.Length && caret <= text.Length
            && string.CompareOrdinal(text, caret - typed.Length, typed, 0, typed.Length) == 0)
            start = caret - typed.Length;
        if (start < 0) start = text.LastIndexOf(typed, StringComparison.Ordinal);
        if (start < 0)
        {
            Cadabra.Log.Write("pasted text not found in the focused field");
            return;
        }
        Cadabra.Log.Write("watching the focused field");
        watch = new Watch
        {
            Field = field, Typed = typed, Before = text[..start], After = text[(start + typed.Length)..], Started = DateTime.UtcNow,
            OnEdit = onEdit, Latest = typed, Candidate = typed,
        };
        timer.Start();
    }

    async Task Poll()
    {
        if (polling || watch is not { } w) return;
        polling = true;
        try
        {
            var (focused, read) = await Task.Run(() =>
            {
                var f = Uia.Focused();
                return (f, f == null ? null : Uia.Read(w.Field));
            });
            if (watch != w) return;
            if (DateTime.UtcNow - w.Started > WatchFor || focused == null || !Uia.Same(focused, w.Field) || read is not { } value)
            {
                Finish();
                return;
            }
            var text = value.Text;
            // The text around ours is unchanged, so what's between is the user's version of ours.
            if (text.Length < w.Before.Length + w.After.Length || !text.StartsWith(w.Before, StringComparison.Ordinal)
                || !text.EndsWith(w.After, StringComparison.Ordinal))
            {
                Finish();
                return;
            }
            var middle = text[w.Before.Length..(text.Length - w.After.Length)];
            // Gone altogether: sent (chat boxes empty themselves) or deleted. Keep the last version seen.
            if (middle.Trim().Length == 0) { Finish(); return; }
            if (middle == w.Candidate) w.Latest = middle; else w.Candidate = middle;
        }
        finally { polling = false; }
    }
}
