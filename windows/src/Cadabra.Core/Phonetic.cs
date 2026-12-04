using System.IO.Compression;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Cadabra;

/// <summary>
/// Roughly how text sounds, to tell a mishearing (不许 → push, 派森 → Python) from a rewrite
/// (电脑 → 手机, engine → model). Chinese goes through pinyin; then letters that are easily heard as
/// one another fall together, and a run of vowels counts as one.
///
/// The pinyin comes from a table made with macOS's own Han-Latin transform (one reading per character,
/// as macOS gives them), so both versions get the same keys.
/// </summary>
public static class Phonetic
{
    static readonly Regex ErEnd = new(@"er\b", RegexOptions.CultureInvariant);

    public static string Key(string text)
    {
        var pinyin = Pinyin.Value;
        var sb = new StringBuilder(text.Length * 3);
        foreach (var ch in text)
        {
            if (pinyin.TryGetValue(ch, out var p)) sb.Append(' ').Append(p).Append(' ');
            else sb.Append(ch);
        }
        var s = StripDiacritics(sb.ToString()).ToLowerInvariant();
        // English -er sounds like a plain vowel to most ears here (ender ~ 恩的).
        s = ErEnd.Replace(s, "a");
        var letters = new StringBuilder(s.Length);
        foreach (var c in s) if (c < 128 && char.IsAsciiLetter(c)) letters.Append(c);
        s = letters.ToString();
        foreach (var (from, to) in Digraphs) s = s.Replace(from, to, StringComparison.Ordinal);
        var outp = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            var mapped = Classes.TryGetValue(c, out var m) ? m : 'a';   // vowels and y
            if (outp.Length == 0 || outp[^1] != mapped) outp.Append(mapped);
        }
        return outp.ToString();
    }

    static readonly (string, string)[] Digraphs =
        [("sh", "s"), ("ch", "s"), ("zh", "s"), ("ph", "f"), ("th", "t"), ("ck", "k"), ("ng", "n")];

    static readonly Dictionary<char, char> Classes = new()
    {
        ['b'] = 'p', ['p'] = 'p', ['d'] = 't', ['t'] = 't', ['g'] = 'k', ['k'] = 'k', ['c'] = 'k', ['q'] = 's',
        ['s'] = 's', ['z'] = 's', ['x'] = 's', ['j'] = 's', ['l'] = 'n', ['n'] = 'n', ['r'] = 'n', ['m'] = 'n',
        ['f'] = 'f', ['h'] = 'f', ['w'] = 'f', ['v'] = 'f',
    };

    static string StripDiacritics(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// Sound alike: the keys differ in about a third of their length at most (one letter always passes),
    /// half when English was heard as Chinese or the other way round (肯贝 → commit), since pinyin can
    /// only get so close.
    /// </summary>
    public static bool Similar(string a, string b)
    {
        string x = Key(a), y = Key(b);
        if (x.Length == 0 || y.Length == 0) return false;
        // Part of a word heard, the whole meant (dation → dictation).
        var (shortKey, longKey) = x.Length <= y.Length ? (x, y) : (y, x);
        if (shortKey.Length >= 3 && longKey.Contains(shortKey, StringComparison.Ordinal)) return true;
        bool crossScript = Text.HasHan(a) != Text.HasHan(b);
        return Distance(x, y) <= Math.Max(1, (int)(Math.Max(x.Length, y.Length) * (crossScript ? 0.5 : 0.35)));
    }

    public static int Distance(string a, string b)
    {
        var row = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) row[j] = j;
        for (int i = 0; i < a.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i + 1;
            for (int j = 0; j < b.Length; j++)
            {
                int above = row[j + 1];
                row[j + 1] = Math.Min(Math.Min(above + 1, row[j] + 1), diagonal + (a[i] == b[j] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[b.Length];
    }

    /// <summary>
    /// Plain English words ("push", "evaluate"): a fix that rewrites one is too risky to apply blindly,
    /// since the same word is usually right. From the word list (Webster's Second, as on macOS).
    /// </summary>
    public static bool IsEnglishWord(string text)
    {
        var words = text.ToLowerInvariant().SplitWhere(c => !char.IsLetter(c));
        if (words.Length == 0) return false;
        foreach (var w in words)
            if (!w.All(c => c < 128) || !Dictionary.Value.Contains(w)) return false;
        return true;
    }

    /// <summary>A word as a spell checker would take it: in the list, or a plain inflection of one in it.</summary>
    public static bool IsSpelledRight(string word)
    {
        var w = word.ToLowerInvariant();
        var dict = Dictionary.Value;
        if (dict.Contains(w)) return true;
        foreach (var (suffix, minStem) in Inflections)
        {
            if (!w.EndsWith(suffix, StringComparison.Ordinal) || w.Length - suffix.Length < minStem) continue;
            var stem = w[..^suffix.Length];
            if (dict.Contains(stem) || dict.Contains(stem + "e")) return true;
            if (stem.Length >= 2 && stem[^1] == stem[^2] && dict.Contains(stem[..^1])) return true;   // stopped
            if (stem.EndsWith('i') && dict.Contains(stem[..^1] + "y")) return true;               // tried
        }
        return false;
    }

    static readonly (string, int)[] Inflections = [("s", 3), ("es", 3), ("ed", 3), ("ing", 3), ("ly", 3), ("er", 3), ("est", 3)];

    static string[] SplitWhere(this string s, Func<char, bool> separator)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            if (separator(c)) { if (sb.Length > 0) { parts.Add(sb.ToString()); sb.Clear(); } }
            else sb.Append(c);
        }
        if (sb.Length > 0) parts.Add(sb.ToString());
        return [.. parts];
    }

    static readonly Lazy<Dictionary<char, string>> Pinyin = new(() =>
    {
        var map = new Dictionary<char, string>(30000);
        using var stream = Resource("pinyin.txt");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
            if (line.Length > 1) map[line[0]] = line[1..];
        return map;
    });

    static readonly Lazy<HashSet<string>> Dictionary = new(() =>
    {
        var set = new HashSet<string>(240000, StringComparer.Ordinal);
        using var stream = new GZipStream(Resource("words.txt.gz"), CompressionMode.Decompress);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
            if (line.Length > 0) set.Add(line.ToLowerInvariant());
        return set;
    });

    static Stream Resource(string name) =>
        typeof(Phonetic).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"missing resource {name}");
}
