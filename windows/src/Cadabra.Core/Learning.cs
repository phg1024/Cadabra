using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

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
    [JsonIgnore] public bool Applies => Describe([this]).FirstOrDefault()?["applies"]?.GetValue<bool>() ?? false;

    /// <summary>A mishearing rather than the user rewriting what they said: the two sides sound alike.</summary>
    [JsonIgnore] public bool SoundsAlike => Describe([this]).FirstOrDefault()?["soundsAlike"]?.GetValue<bool>() ?? false;

    /// <summary>The two sides without the neighbours kept for context: 有铺 → 有push is 铺 → push.</summary>
    [JsonIgnore] public (string Heard, string Meant) Core => CoreOf(Heard, Meant);

    public static (string Heard, string Meant) CoreOf(string heard, string meant) =>
        CoreLib.Text(new JsonObject { ["op"] = "fixCore", ["heard"] = heard, ["meant"] = meant }) is JsonArray { Count: 2 } pair
            ? (pair[0]!.GetValue<string>(), pair[1]!.GetValue<string>()) : (heard, meant);

    /// <summary>As the core takes it.</summary>
    internal JsonObject ToJson() => new()
    {
        ["id"] = Id.ToString("D").ToUpperInvariant(), ["heard"] = Heard, ["meant"] = Meant, ["count"] = Count,
        ["lastSeen"] = (LastSeen.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds,
    };

    internal static JsonArray ToJson(IEnumerable<LearnedFix> fixes) => [.. fixes.Select(f => (JsonNode)f.ToJson())];

    /// <summary>The core's view of each fix: core, confirmed, applies, soundsAlike.</summary>
    internal static List<JsonNode?> Describe(IEnumerable<LearnedFix> fixes) =>
        CoreLib.Text(new JsonObject { ["op"] = "describeFixes", ["fixes"] = ToJson(fixes) }) is JsonArray list ? [.. list] : [];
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

    static LearnedFixes? shared;
    public static LearnedFixes Shared => shared ??= new LearnedFixes(DefaultPath());

    readonly object gate = new();
    List<LearnedFix> fixes = [];
    readonly string? path;

    public event Action? Changed;

    public IReadOnlyList<LearnedFix> Fixes { get { lock (gate) return [.. fixes]; } }

    JsonArray Json() => LearnedFix.ToJson(Fixes);

    public LearnedFixes(string? path)
    {
        this.path = path;
        if (path == null) return;
        fixes = Storage.Load<List<LearnedFix>>(path) ?? [];
        // Learned before the sound-alike check: rewrites taken for mishearings. The file as it was is kept.
        var kept = FromCore(CoreLib.Text(new JsonObject { ["op"] = "soundingAlike", ["fixes"] = Json() }), fixes) ?? fixes;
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

    /// <summary>A list back from the core, each fix with its id and date as they were (new ones get new ids).</summary>
    static List<LearnedFix>? FromCore(JsonNode? result, IEnumerable<LearnedFix> old)
    {
        if (result is not JsonArray list) return null;
        var byId = new Dictionary<string, LearnedFix>();
        foreach (var f in old) byId.TryAdd(f.Id.ToString("D").ToUpperInvariant(), f);
        var fixes = new List<LearnedFix>();
        foreach (var item in list)
        {
            if (item is not JsonObject o) continue;
            var seen = o["lastSeen"]!.GetValue<double>();
            var fix = o["id"] is JsonValue id && byId.TryGetValue(id.GetValue<string>(), out var known)
                ? known : new LearnedFix { Heard = o["heard"]!.GetValue<string>(), Meant = o["meant"]!.GetValue<string>(), LastSeen = DateTime.UnixEpoch.AddSeconds(seen) };
            fix.Count = o["count"]!.GetValue<int>();
            if ((fix.LastSeen.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds != seen) fix.LastSeen = DateTime.UnixEpoch.AddSeconds(seen);
            fixes.Add(fix);
        }
        return fixes;
    }

    /// <summary>Learns from the user turning <paramref name="typed"/> into <paramref name="edited"/>. Returns the fixes it recorded.</summary>
    public List<(string Heard, string Meant)> Learn(string typed, string edited, int weight = 1)
    {
        var pairs = new List<(string, string)>();
        lock (gate)
        {
            // Copies: the core's answer sets counts on the fixes it hands back.
            var copies = fixes.Select(f => new LearnedFix { Id = f.Id, Heard = f.Heard, Meant = f.Meant, Count = f.Count, LastSeen = f.LastSeen }).ToList();
            if (CoreLib.Text(new JsonObject
                {
                    ["op"] = "learn", ["fixes"] = LearnedFix.ToJson(copies), ["typed"] = typed, ["edited"] = edited,
                    ["weight"] = weight, ["now"] = (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds,
                }) is not JsonObject result || FromCore(result["fixes"], copies) is not { } list) return pairs;
            foreach (var pair in result["pairs"] as JsonArray ?? [])
                if (pair is JsonArray { Count: 2 } p) pairs.Add((p[0]!.GetValue<string>(), p[1]!.GetValue<string>()));
            if (pairs.Count > 0) fixes = list;
        }
        if (pairs.Count > 0) Save();
        return pairs;
    }

    /// <summary>Applies the fixes that apply by themselves, longest first.</summary>
    public string Apply(string text) =>
        CoreLib.Text(new JsonObject { ["op"] = "applyFixes", ["fixes"] = Json(), ["text"] = text })?.GetValue<string>() ?? text;

    /// <summary>
    /// For the corrector's prompt: fixes that may matter for this text, most relevant first, the
    /// confirmed ones apart from those made once.
    /// </summary>
    public Hints HintsFor(string text, int limit = 20)
    {
        var result = CoreLib.Text(new JsonObject { ["op"] = "hints", ["fixes"] = Json(), ["text"] = text, ["limit"] = limit });
        return new Hints(result?["sure"]?.GetValue<string>() ?? "", result?["once"]?.GetValue<string>() ?? "");
    }

    static List<string> Strings(JsonNode? node) => node is JsonArray list ? [.. list.Select(n => n!.GetValue<string>())] : [];

    /// <summary>English words the user corrected to (push, commit), for the speech decoder to favour.</summary>
    public List<string> Hotwords => Strings(CoreLib.Text(new JsonObject { ["op"] = "learnedHotwords", ["fixes"] = Json() }));

    /// <summary>Words the user has corrected to, for the corrector's vocabulary.</summary>
    public List<string> Terms => Strings(CoreLib.Text(new JsonObject { ["op"] = "learnedTerms", ["fixes"] = Json() }));

    /// <summary>
    /// The vocabulary the correction model is given for <paramref name="text"/>: the user's own, then the words they
    /// corrected to, as many as fit (most corrected first), and any further one whose misheard form is in the text.
    /// </summary>
    public string Vocabulary(string user, string text) =>
        CoreLib.Text(new JsonObject { ["op"] = "correctionVocabulary", ["vocabulary"] = user, ["fixes"] = Json(), ["text"] = text })?.GetValue<string>() ?? user;

    /// <summary>
    /// Words the corrector must leave where they are: the user's vocabulary and what they corrected to,
    /// except what a fix of theirs says to change.
    /// </summary>
    public List<string> Keep(string vocabulary) =>
        Strings(CoreLib.Text(new JsonObject { ["op"] = "keep", ["fixes"] = Json(), ["vocabulary"] = vocabulary }));

    /// <summary>The user's vocabulary setting as a list: commas, 、, semicolons or new lines between the terms.</summary>
    public static List<string> VocabularyTerms(string vocabulary) =>
        Strings(CoreLib.Text(new JsonObject { ["op"] = "vocabularyTerms", ["vocabulary"] = vocabulary }));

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
