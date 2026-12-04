using System.Text;
using System.Text.RegularExpressions;

namespace Cadabra;

/// <summary>Finds the word substitutions between what was typed and what the user turned it into.</summary>
public static class TextDiff
{
    public sealed class Hunk
    {
        public int Start;
        public List<string> Removed = [];
        public List<string> Added = [];
    }

    /// <summary>
    /// Substitutions only: added or deleted words are the user writing more, not fixing a mishearing.
    /// Nothing at all when the edit looks like a rewrite rather than a fix.
    /// </summary>
    public static List<(string Heard, string Meant)> Fixes(string typed, string edited)
    {
        var a = Tokens(typed);
        var b = Tokens(edited);
        var result = new List<(string, string)>();
        if (typed == edited || a.Count == 0 || (long)a.Count * b.Count > 400_000) return result;
        var raw = Diff(a, b);
        int changed = raw.Sum(h => Math.Max(h.Removed.Count, h.Added.Count));
        // Changes separated by just a space are one change ("The Luga Halla" → "beluga Halluga").
        var hunks = new List<Hunk>();
        foreach (var hunk in raw)
        {
            if (hunks.Count > 0)
            {
                var last = hunks[^1];
                int from = last.Start + last.Removed.Count;
                var gap = a.GetRange(from, hunk.Start - from);
                if (gap.All(Text.AllWhitespace))
                {
                    last.Removed.AddRange(gap); last.Removed.AddRange(hunk.Removed);
                    last.Added.AddRange(gap); last.Added.AddRange(hunk.Added);
                    continue;
                }
            }
            hunks.Add(new Hunk { Start = hunk.Start, Removed = [.. hunk.Removed], Added = [.. hunk.Added] });
        }
        // Short phrases get some slack: fixing two words of "The Luga Halla." is still a fix.
        if (!((changed * 2 <= a.Count || changed <= 4) && hunks.Count <= 6)) return result;

        foreach (var hunk in hunks)
        {
            if (hunk.Removed.Count == 0 || hunk.Added.Count == 0) continue;
            // Punctuation and spacing are style ("好吧。" → "好吧！"), not a mishearing.
            if (!Text.Any(string.Concat(hunk.Removed.Concat(hunk.Added)), Text.IsLetterOrNumber)) continue;
            var removed = new List<string>(hunk.Removed);
            var added = new List<string>(hunk.Added);
            int start = hunk.Start, end = hunk.Start + removed.Count;
            // A single Chinese character means little on its own (道 → 岛); keep a neighbour for context (大道 → 大岛).
            while (Text.Length(string.Concat(removed)) < 2 && !IsWord(string.Concat(removed)))
            {
                if (start > 0 && !IsSpace(a[start - 1]))
                {
                    start -= 1;
                    removed.Insert(0, a[start]);
                    added.Insert(0, a[start]);
                }
                else if (end < a.Count && !IsSpace(a[end]))
                {
                    removed.Add(a[end]);
                    added.Add(a[end]);
                    end += 1;
                }
                else break;
            }
            var heard = Text.TrimBlanks(string.Concat(removed));
            var meant = Text.TrimBlanks(string.Concat(added));
            if (heard == meant || Text.Length(heard) < 2 || Text.Length(heard) > 24 || Text.Length(meant) > 40) continue;
            if (!(Text.Any(heard, Text.IsLetter) || Text.Any(meant, Text.IsLetter))) continue;
            if (!(heard.ToLowerInvariant() != meant.ToLowerInvariant() || Text.Length(heard) > 3)) continue;
            result.Add((heard, meant));
        }
        return result;
    }

    /// <summary>
    /// <paramref name="edited"/> with its changes vetted: <paramref name="vet"/> gets each change as
    /// (original, edited) text and returns what to put there.
    /// </summary>
    public static string Merge(string original, string edited, Func<string, string, string> vet)
    {
        var a = Tokens(original);
        var b = Tokens(edited);
        if ((long)a.Count * b.Count > 400_000) return edited;
        var sb = new StringBuilder();
        int i = 0;
        foreach (var hunk in Diff(a, b))
        {
            for (int k = i; k < hunk.Start; k++) sb.Append(a[k]);
            sb.Append(vet(string.Concat(hunk.Removed), string.Concat(hunk.Added)));
            i = hunk.Start + hunk.Removed.Count;
        }
        for (int k = i; k < a.Count; k++) sb.Append(a[k]);
        return sb.ToString();
    }

    /// <summary>
    /// <paramref name="typed"/> with just the user's substitutions, where they made them: the training label
    /// for the audio. What they added was them writing more, and what they deleted they did say.
    /// </summary>
    public static string Substitutions(string typed, string edited) =>
        Merge(typed, edited, (removed, added) => removed.Length == 0 || added.Length == 0 ? removed : added);

    /// <summary>Whether <paramref name="text"/> has <paramref name="term"/> in it: as a whole word, in any case, when the term is English.</summary>
    public static bool Contains(string text, string term)
    {
        if (!term.All(c => c < 128)) return text.Contains(term, StringComparison.Ordinal);
        var pattern = "(?<![A-Za-z0-9])" + Regex.Escape(term) + "(?![A-Za-z0-9])";
        return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>English words and numbers as one token each; every other character on its own.</summary>
    public static List<string> Tokens(string text)
    {
        var tokens = new List<string>();
        var word = new StringBuilder();
        foreach (var ch in Text.Chars(text))
        {
            if (Text.IsAscii(ch) && (char.IsAsciiLetterOrDigit(ch[0]) || ch[0] == '\''))
            {
                word.Append(ch);
            }
            else
            {
                if (word.Length > 0) { tokens.Add(word.ToString()); word.Clear(); }
                tokens.Add(ch);
            }
        }
        if (word.Length > 0) tokens.Add(word.ToString());
        return tokens;
    }

    /// <summary>Longest-common-subsequence diff of two token lists.</summary>
    public static List<Hunk> Diff(List<string> a, List<string> b)
    {
        int n = a.Count, m = b.Count;
        var lcs = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        var hunks = new List<Hunk>();
        Hunk? current = null;
        int x = 0, y = 0;
        while (x < n || y < m)
        {
            if (x < n && y < m && a[x] == b[y])
            {
                if (current != null) { hunks.Add(current); current = null; }
                x++; y++;
            }
            else if (y < m && (x == n || lcs[x, y + 1] >= lcs[x + 1, y]))
            {
                current ??= new Hunk { Start = x };
                current.Added.Add(b[y]); y++;
            }
            else
            {
                current ??= new Hunk { Start = x };
                current.Removed.Add(a[x]); x++;
            }
        }
        if (current != null) hunks.Add(current);
        return hunks;
    }

    static bool IsWord(string s) => Text.Length(s) >= 2 && s.All(c => c < 128);

    static bool IsSpace(string s) => Text.All(s, ch => Text.IsWhitespace(ch) || Text.IsPunctuation(ch));
}
