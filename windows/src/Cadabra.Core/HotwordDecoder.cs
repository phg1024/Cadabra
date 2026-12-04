namespace Cadabra;

/// <summary>
/// Decodes SenseVoice's per-frame scores with a bias toward the user's own words: a CTC prefix beam
/// search in which a prefix that spells one of the hotwords gets a bonus per token, part of it while the
/// word is under way and all of it once the word is finished; a word that breaks off gives its part back.
/// A word the model barely heard can't win this way; one it was torn about (不许 or push?) can.
///
/// When the best answer spells no hotword at all, the plain greedy answer is used, so the beam search by
/// itself never changes anything. The same search as the Mac version's.
/// </summary>
public sealed class HotwordDecoder
{
    sealed class Node
    {
        public readonly Dictionary<int, Node> Next = [];
        public bool End;
        public int Depth;
        /// <summary>For a word that ends here: its bonus, and its bonus when it ran on from an English word.</summary>
        public float Reward;
        public float GluedReward;
    }

    public const float Bonus = 3.0f;
    public const float Partial = 0.6f;
    public const int BeamWidth = 16;
    /// <summary>Candidate tokens per frame besides the hotwords' next pieces.</summary>
    public const int Top = 6;
    /// <summary>Log-probability below which a token isn't considered at all.</summary>
    public const float Floor = -14;

    readonly Node root = new();
    public bool IsEmpty => root.Next.Count == 0;
    /// <summary>Pieces that end in a Latin letter or digit, and pieces that start a word (▁).</summary>
    readonly HashSet<int> latinEnd = [];
    readonly HashSet<int> wordStart = [];

    /// <summary>
    /// <paramref name="pieces"/>: the model's tokens. Each word goes in as every way of spelling it with the
    /// model's pieces (as it would be emitted inside a sentence, and lowercase too). The bonus is per piece,
    /// but a word run on from an English word before it earns no more than its fewest pieces with a space:
    /// otherwise giving up the space in between paid an extra piece ("muse home link" with HomeLink came out
    /// as "mususehomelink"). After Chinese, English comes without the space; there it keeps its whole bonus.
    /// </summary>
    public HotwordDecoder(IEnumerable<string> words, IReadOnlyList<string> pieces)
    {
        for (int i = 0; i < pieces.Count; i++)
        {
            var p = pieces[i];
            if (p.Length > 0 && p[^1] < 128 && char.IsAsciiLetterOrDigit(p[^1])) latinEnd.Add(i);
            if (p.StartsWith('▁')) wordStart.Add(i);
        }
        var index = new Dictionary<string, int>();
        for (int i = 0; i < pieces.Count; i++)
            if (!index.ContainsKey(pieces[i]) && !pieces[i].StartsWith('<')) index[pieces[i]] = i;
        int longest = pieces.Count == 0 ? 1 : pieces.Max(p => Text.Length(p));
        var all = new HashSet<string>();
        foreach (var w in words) { all.Add(w); all.Add(w.ToLowerInvariant()); }
        foreach (var word in all)
        {
            var spaced = Spellings(Text.Chars("▁" + word), index, longest);
            int cap = spaced.Count == 0 ? int.MaxValue : spaced.Min(s => s.Count);
            foreach (var spelling in spaced)
                Add(spelling, Bonus * spelling.Count, Bonus * spelling.Count);
            foreach (var spelling in Spellings(Text.Chars(word), index, longest))
                Add(spelling, Bonus * spelling.Count, Bonus * Math.Min(spelling.Count, cap));
        }
    }

    /// <summary>Hotwords worth a bonus: long enough not to match everywhere.</summary>
    public static bool Usable(string word) =>
        word.All(c => c < 128) ? Text.Length(word) >= 3 : Text.Length(word) >= 2;

    /// <summary>Ways to write <paramref name="chars"/> as a sequence of pieces, the fewest pieces first, at most a handful.</summary>
    public static List<List<int>> Spellings(List<string> chars, IReadOnlyDictionary<string, int> index, int longest, int limit = 12)
    {
        // fewest[i]: fewest pieces for chars[i...]; then walk the choices that stay within one of it.
        int n = chars.Count;
        var fewest = new int[n + 1];
        Array.Fill(fewest, int.MaxValue / 2);
        fewest[n] = 0;
        string Slice(int i, int j) => string.Concat(chars.GetRange(i, j - i));
        for (int i = n - 1; i >= 0; i--)
            for (int j = i + 1; j <= Math.Min(n, i + longest); j++)
                if (index.ContainsKey(Slice(i, j))) fewest[i] = Math.Min(fewest[i], 1 + fewest[j]);
        var output = new List<List<int>>();
        if (fewest[0] >= int.MaxValue / 2) return output;
        int budget = fewest[0] + 1;
        void Walk(int i, List<int> path)
        {
            if (output.Count >= limit) return;
            if (i == n) { output.Add(path); return; }
            for (int j = i + 1; j <= Math.Min(n, i + longest); j++)
            {
                if (!index.TryGetValue(Slice(i, j), out var id) || path.Count + 1 + fewest[j] > budget) continue;
                Walk(j, [.. path, id]);
            }
        }
        Walk(0, []);
        return output.OrderBy(s => s.Count).ToList();
    }

    void Add(List<int> ids, float reward, float glued)
    {
        var node = root;
        foreach (var id in ids)
        {
            if (!node.Next.TryGetValue(id, out var child))
            {
                child = new Node { Depth = node.Depth + 1 };
                node.Next[id] = child;
            }
            node = child;
        }
        node.End = true;
        node.Reward = Math.Max(node.Reward, reward);
        node.GluedReward = Math.Max(node.GluedReward, glued);
    }

    /// <summary>
    /// The context after <paramref name="token"/> (following <paramref name="previous"/>): where in a word it is,
    /// the bonus still pending, whether the word ran on from an English one, and the score change.
    /// </summary>
    (Node, float, bool, float) Step(Node node, float pending, bool glued, int token, int? previous)
    {
        float change = 0;
        if (!node.Next.ContainsKey(token))
        {
            change = -pending;   // the partial word broke off
            node = root;
            if (!root.Next.ContainsKey(token)) return (root, 0, false, change);
        }
        if (node == root) glued = previous is int p && latinEnd.Contains(p) && !wordStart.Contains(token);
        var child = node.Next[token];
        if (child.End)
        {
            float whole = glued ? child.GluedReward : child.Reward;
            return (child.Next.Count == 0 ? root : child, 0, false, change + whole - (node == root ? 0 : pending));
        }
        float part = Bonus * Partial;
        return (child, (node == root ? 0 : pending) + part, glued, change + part);
    }

    sealed class Beam
    {
        public float Blank;     // log P(prefix), ending in blank
        public float Token;     // log P(prefix), ending in its last token
        public required Node Node;
        public float Pending;
        public bool Glued;
        public float Context;
        public required int[] Tokens;
        public float Total => LogAdd(Blank, Token);
    }

    static string Key(int[] tokens) => string.Join(',', tokens);

    /// <summary>The tokens of the best answer, or null when it spells no hotword (use greedy decoding then).</summary>
    public List<int>? Decode(SenseVoiceNet.Scores scores)
    {
        if (IsEmpty || scores.Frames == 0) return null;
        const int blankId = SenseVoiceNet.Blank;
        var rootTokens = root.Next.Keys.ToList();
        var beams = new Dictionary<string, Beam>
        {
            [""] = new Beam { Blank = 0, Token = float.NegativeInfinity, Node = root, Tokens = [] },
        };
        for (int t = 0; t < scores.Frames; t++)
        {
            var row = scores.Row(t).ToArray();
            var candidates = new HashSet<int>(TopIndices(row, Top));
            candidates.UnionWith(rootTokens);
            foreach (var beam in beams.Values) candidates.UnionWith(beam.Node.Next.Keys);
            candidates.Remove(blankId);
            var next = new Dictionary<string, Beam>();
            void Extend(int[] prefix, Beam from, int token, float score)
            {
                var key = Key(prefix);
                if (next.TryGetValue(key, out var existing))
                {
                    existing.Token = LogAdd(existing.Token, score);
                }
                else
                {
                    int? previous = prefix.Length >= 2 ? prefix[^2] : null;
                    var (node, pending, glued, change) = Step(from.Node, from.Pending, from.Glued, token, previous);
                    next[key] = new Beam { Blank = float.NegativeInfinity, Token = score, Node = node, Pending = pending, Glued = glued, Context = from.Context + change, Tokens = prefix };
                }
            }
            foreach (var (key, beam) in beams)
            {
                float total = beam.Total;
                if (next.TryGetValue(key, out var same))
                {
                    same.Blank = LogAdd(same.Blank, total + row[blankId]);
                }
                else
                {
                    next[key] = new Beam { Blank = total + row[blankId], Token = float.NegativeInfinity, Node = beam.Node, Pending = beam.Pending, Glued = beam.Glued, Context = beam.Context, Tokens = beam.Tokens };
                }
                int? last = beam.Tokens.Length > 0 ? beam.Tokens[^1] : null;
                foreach (var c in candidates)
                {
                    float p = row[c];
                    // Too unlikely to be said here: even a whole word's bonus wouldn't carry it.
                    if (p < Floor) continue;
                    int[] longer = [.. beam.Tokens, c];
                    if (c == last)
                    {
                        // The same token going on, or (after a blank) the token again.
                        var current = next[key];
                        current.Token = LogAdd(current.Token, beam.Token + p);
                        Extend(longer, beam, c, beam.Blank + p);
                    }
                    else
                    {
                        Extend(longer, beam, c, total + p);
                    }
                }
            }
            beams = next.OrderByDescending(kv => kv.Value.Total + kv.Value.Context).Take(BeamWidth)
                .ToDictionary(kv => kv.Key, kv => kv.Value);
        }
        // An unfinished word gives its part back.
        var best = beams.Values.MaxBy(b => b.Total + b.Context - b.Pending);
        if (best == null || best.Context - best.Pending <= 0) return null;
        return [.. best.Tokens];
    }

    static List<int> TopIndices(float[] row, int k)
    {
        var best = new List<(int Index, float P)>();
        for (int i = 0; i < row.Length; i++)
        {
            float p = row[i];
            if (best.Count >= k && !(p > best[^1].P)) continue;
            int at = best.FindIndex(b => p > b.P);
            if (at < 0) at = best.Count;
            best.Insert(at, (i, p));
            if (best.Count > k) best.RemoveAt(best.Count - 1);
        }
        return best.Select(b => b.Index).ToList();
    }

    static float LogAdd(float a, float b)
    {
        if (float.IsNegativeInfinity(a)) return b;
        if (float.IsNegativeInfinity(b)) return a;
        float m = Math.Max(a, b);
        return m + MathF.Log(MathF.Exp(a - m) + MathF.Exp(b - m));
    }
}
