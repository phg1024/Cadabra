using System.Globalization;
using System.Text.RegularExpressions;

namespace Cadabra;

/// <summary>
/// The text around the cursor in the field being dictated into, read through UI Automation when the user
/// stops talking. Names and terms in it help twice: the speech decoder favours its uncommon words and the
/// correction model sees how they are written. Used for this one dictation and dropped; never stored or
/// logged. Password fields are skipped, and apps that don't expose their text simply give none.
/// </summary>
public sealed record FocusContext(string Before, string After)
{
    public const int BeforeLimit = 400, AfterLimit = 150;

    public bool IsEmpty => Before.Length == 0 && After.Length == 0;

    /// <summary>
    /// Without <paramref name="typed"/> (text this dictation already put in the field) where it sits, just
    /// before the cursor; null when nothing else is left.
    /// </summary>
    public FocusContext? Without(string typed)
    {
        var context = this;
        int at = Before.LastIndexOf(typed, StringComparison.Ordinal);
        if (typed.Length > 0 && at >= 0) context = context with { Before = Before.Remove(at, typed.Length) };
        else if (typed.EndsWith(Before, StringComparison.Ordinal)) context = context with { Before = "" };
        return context.IsEmpty ? null : context;
    }

    /// <summary>The text up to BeforeLimit characters before the caret (a UTF-16 offset) and AfterLimit after it.</summary>
    public static FocusContext Around(string text, int caret)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        // A caret inside a character (between the halves of an emoji) counts as the end, as on the Mac.
        var boundaries = StringInfo.ParseCombiningCharacters(text);
        if (caret < text.Length && Array.BinarySearch(boundaries, caret) < 0) caret = text.Length;
        var before = Text.Chars(text[..caret]);
        var after = Text.Chars(text[caret..]);
        return new FocusContext(
            string.Concat(before.Skip(Math.Max(0, before.Count - BeforeLimit))).Trim(),
            string.Concat(after.Take(AfterLimit)).Trim());
    }

    static readonly Regex Candidate = new("[A-Za-z][A-Za-z0-9_]{2,}", RegexOptions.CultureInvariant);

    /// <summary>
    /// Words worth favouring while recognizing: names and identifiers rather than everyday English
    /// (Jonathan, useState, kubectl, P2S), nearest the cursor first, at most <paramref name="limit"/>.
    /// </summary>
    public List<string> Words(int limit = 20)
    {
        static IEnumerable<string> Candidates(string s) => Candidate.Matches(s).Select(m => m.Value);
        var seen = new HashSet<string>();
        var near = Candidates(Before).Reverse().Concat(Candidates(After));
        return near.Where(word =>
        {
            var inner = word[1..];
            bool unusual = inner.Any(char.IsUpper) || word.Any(c => char.IsDigit(c) || c == '_') || !Phonetic.IsEnglishWord(word);
            return unusual && HotwordDecoder.Usable(word) && seen.Add(word.ToLowerInvariant());
        }).Take(limit).ToList();
    }

    /// <summary>For the correction model: the text with the cursor marked.</summary>
    public string Prompt => $"{Before}⟨光标⟩{After}";
}
