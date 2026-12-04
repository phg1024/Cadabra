using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Cadabra;

/// <summary>One correction the user made: what was typed, and what they changed it to.</summary>
public sealed class LearnedFix
{
    [JsonConverter(typeof(UpperGuidConverter))]
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Heard { get; set; } = "";
    public string Meant { get; set; } = "";
    /// <summary>Times the user made this fix. A fix made in History counts as two.</summary>
    public int Count { get; set; }
    [JsonConverter(typeof(IsoDateConverter))]
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;

    /// <summary>Made often enough to trust.</summary>
    [JsonIgnore] public bool Confirmed => Count >= LearnedFixes.ConfirmAt;

    /// <summary>
    /// Applied to new dictations without asking the language model: confirmed, and not a plain English
    /// word on the heard side ("evaluate" → "evaluator" would rewrite every "evaluate").
    /// </summary>
    [JsonIgnore] public bool Applies => Confirmed && !Phonetic.IsEnglishWord(Core.Heard);

    /// <summary>A mishearing rather than the user rewriting what they said: the two sides sound alike.</summary>
    [JsonIgnore] public bool SoundsAlike => Phonetic.Similar(Core.Heard, Core.Meant);

    /// <summary>The two sides without the neighbours kept for context: 有铺 → 有push is 铺 → push.</summary>
    [JsonIgnore] public (string Heard, string Meant) Core => CoreOf(Heard, Meant);

    public static (string Heard, string Meant) CoreOf(string heard, string meant)
    {
        var h = TextDiff.Tokens(heard);
        var m = TextDiff.Tokens(meant);
        int hs = 0, he = h.Count, ms = 0, me = m.Count;
        while (he - hs > 1 && me - ms > 1 && h[hs] == m[ms]) { hs++; ms++; }
        while (he - hs > 1 && me - ms > 1 && h[he - 1] == m[me - 1]) { he--; me--; }
        return (Text.TrimBlanks(string.Concat(h.Skip(hs).Take(he - hs))), Text.TrimBlanks(string.Concat(m.Skip(ms).Take(me - ms))));
    }
}

/// <summary>
/// Learned fixes for the corrector's prompt, "heard → meant；...". Sure: made at least twice, to follow.
/// Once: made once, often right only for that sentence, so only a lead.
/// </summary>
public readonly record struct Hints(string Sure = "", string Once = "");

/// <summary>
/// Fixes learned from the user's own corrections, in %APPDATA%\Cadabra\learned.json (the same format as the
/// Mac's, so the file can be copied across). Only the changed words are kept, never the text around them.
/// </summary>
public sealed class LearnedFixes
{
    public const int ConfirmAt = 2;
    public const int Limit = 1000;

    static LearnedFixes? shared;
    public static LearnedFixes Shared => shared ??= new LearnedFixes(DefaultPath());

    readonly object gate = new();
    List<LearnedFix> fixes = [];
    readonly string? path;

    public event Action? Changed;

    public IReadOnlyList<LearnedFix> Fixes { get { lock (gate) return [.. fixes]; } }

    public LearnedFixes(string? path)
    {
        this.path = path;
        if (path == null) return;
        fixes = Storage.Load<List<LearnedFix>>(path) ?? [];
        // Learned before the sound-alike check: rewrites taken for mishearings. The file as it was is kept.
        var kept = fixes.Where(f => f.SoundsAlike).ToList();
        if (kept.Count < fixes.Count)
        {
            var aside = Path.ChangeExtension(path, "before-cleanup.json");
            if (!File.Exists(aside)) try { File.Copy(path, aside); } catch (IOException) { }
            fixes = kept;
            Save();
        }
    }

    /// <summary>CADABRA_LEARNED: another file, for trying things out from the command line.</summary>
    public static string? DefaultPath() =>
        Environment.GetEnvironmentVariable("CADABRA_LEARNED") ?? Path.Combine(Paths.Data, "learned.json");

    /// <summary>Learns from the user turning <paramref name="typed"/> into <paramref name="edited"/>. Returns the fixes it recorded.</summary>
    public List<(string Heard, string Meant)> Learn(string typed, string edited, int weight = 1)
    {
        // Only what sounds like what was typed: changing the wording is not a mishearing to learn.
        var pairs = TextDiff.Fixes(typed, edited).Where(pair =>
        {
            var core = LearnedFix.CoreOf(pair.Heard, pair.Meant);
            return Phonetic.Similar(core.Heard, core.Meant);
        }).ToList();
        lock (gate)
        {
            foreach (var (heard, meant) in pairs)
            {
                var existing = fixes.FirstOrDefault(f => f.Heard == heard && f.Meant == meant);
                if (existing != null)
                {
                    existing.Count += weight;
                    existing.LastSeen = DateTime.UtcNow;
                }
                else
                {
                    fixes.Add(new LearnedFix { Heard = heard, Meant = meant, Count = weight, LastSeen = DateTime.UtcNow });
                }
                // The user changed their mind: an older fix of the same words the other way round goes.
                fixes.RemoveAll(f => f.Heard == meant && f.Meant == heard);
            }
            if (fixes.Count > Limit)
            {
                fixes = [.. fixes.OrderByDescending(f => f.LastSeen).Take(Limit)];
            }
        }
        if (pairs.Count > 0) Save();
        return pairs;
    }

    /// <summary>Applies the confirmed fixes, longest first.</summary>
    public string Apply(string text) => Apply(Fixes.Where(f => f.Applies), text);

    public static string Apply(IEnumerable<LearnedFix> fixes, string text)
    {
        foreach (var fix in fixes.OrderByDescending(f => Text.Length(f.Heard)))
        {
            if (fix.Heard.All(c => c < 128))
            {
                // English: whole words only, any case ("Deline" as well as "deline").
                var pattern = "(?<![A-Za-z0-9])" + Regex.Escape(fix.Heard) + "(?![A-Za-z0-9])";
                text = Regex.Replace(text, pattern, _ => fix.Meant, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            else
            {
                text = text.Replace(fix.Heard, fix.Meant, StringComparison.Ordinal);
            }
        }
        return text;
    }

    /// <summary>
    /// For the corrector's prompt: fixes that may matter for this text, most relevant first, the
    /// confirmed ones apart from those made once.
    /// </summary>
    public Hints HintsFor(string text, int limit = 20)
    {
        var relevant = Fixes
            .OrderByDescending(f => Text.ContainsIgnoreCase(text, f.Heard))
            .ThenByDescending(f => f.Count)
            .ThenByDescending(f => f.LastSeen)
            .Take(limit).ToList();
        static string List(IEnumerable<LearnedFix> fixes) => string.Join("；", fixes.Select(f => $"{f.Heard} → {f.Meant}"));
        return new Hints(List(relevant.Where(f => f.Confirmed)), List(relevant.Where(f => !f.Confirmed)));
    }

    static readonly Regex EnglishWord = new("[A-Za-z][A-Za-z0-9-]+", RegexOptions.CultureInvariant);

    /// <summary>
    /// English words the user corrected to (push, commit), for the speech decoder to favour. Learned
    /// Chinese words stay out: they are mostly everyday ones (这边), and favouring them changes others.
    /// </summary>
    public List<string> Hotwords
    {
        get
        {
            var seen = new HashSet<string>();
            var result = new List<string>();
            foreach (var fix in Fixes)
                foreach (Match m in EnglishWord.Matches(fix.Core.Meant))
                    if (seen.Add(m.Value.ToLowerInvariant())) result.Add(m.Value);
            return result;
        }
    }

    /// <summary>Words the user has corrected to, for the corrector's vocabulary.</summary>
    public List<string> Terms
    {
        get
        {
            var seen = new HashSet<string>();
            return Fixes.OrderByDescending(f => f.Count).Select(f => f.Core.Meant).Where(seen.Add).ToList();
        }
    }

    /// <summary>
    /// Words the corrector must leave where they are: the user's vocabulary and what they corrected to,
    /// except what a fix of theirs says to change.
    /// </summary>
    public List<string> Keep(string vocabulary)
    {
        var words = Preferences.TermsIn(vocabulary);
        var changed = new HashSet<string>(Fixes.Select(f => f.Core.Heard.ToLowerInvariant()));
        var seen = new HashSet<string>();
        return words.Concat(Terms).Where(w => !changed.Contains(w.ToLowerInvariant()) && seen.Add(w.ToLowerInvariant())).ToList();
    }

    public void Delete(Guid id)
    {
        lock (gate) fixes.RemoveAll(f => f.Id == id);
        Save();
    }

    public void Clear()
    {
        lock (gate) fixes.Clear();
        Save();
    }

    void Save()
    {
        Changed?.Invoke();
        if (path == null) return;
        Storage.Save(Fixes, path);
    }
}
