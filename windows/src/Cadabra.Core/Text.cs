using System.Globalization;
using System.Text;

namespace Cadabra;

/// <summary>
/// Character tests as the macOS version makes them on Swift's Characters (grapheme clusters), so the two
/// versions cut and compare text the same way.
/// </summary>
public static class Text
{
    /// <summary>The user-perceived characters of <paramref name="s"/> (Swift's Characters).</summary>
    public static List<string> Chars(string s)
    {
        var list = new List<string>(s.Length);
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext()) list.Add((string)e.Current);
        return list;
    }

    public static int Length(string s) => new StringInfo(s).LengthInTextElements;

    /// <summary>
    /// Whether the field's text before the caret ends in <paramref name="typed"/>, as a field shows it: web
    /// fields turn spaces at the ends into no-break spaces, and lines may end in \r\n or \r.
    /// </summary>
    public static bool EndsWithTyped(string beforeCaret, string typed)
    {
        static string Plain(string s) => s.Replace('\u00A0', ' ').Replace("\r\n", "\n").Replace('\r', '\n');
        return Plain(beforeCaret).EndsWith(Plain(typed), StringComparison.Ordinal);
    }

    static Rune First(string ch) => Rune.GetRuneAt(ch, 0);

    public static bool IsAscii(string ch) => ch.Length == 1 && ch[0] < 128;

    public static bool IsAsciiLetter(string ch) => IsAscii(ch) && char.IsAsciiLetter(ch[0]);

    public static bool IsAsciiLetterOrDigit(string ch) => IsAscii(ch) && char.IsAsciiLetterOrDigit(ch[0]);

    public static bool IsLetter(string ch) => ch.Length > 0 && Rune.IsLetter(First(ch));

    /// <summary>Swift's isNumber: digits, and characters with a numeric value such as 四 and 万.</summary>
    public static bool IsNumber(string ch)
    {
        if (ch.Length == 0) return false;
        var r = First(ch);
        return Rune.IsNumber(r) || (r.IsBmp && HanNumerals.Contains((char)r.Value));
    }

    const string HanNumerals = "〇零一二三四五六七八九十百千万萬亿億兆两兩壹贰貳叁參肆伍陆陸柒捌玖拾佰仟廿卅卌";

    public static bool IsWhitespace(string ch) => ch.Length > 0 && Rune.IsWhiteSpace(First(ch));

    public static bool IsPunctuation(string ch) => ch.Length > 0 && Rune.IsPunctuation(First(ch));

    public static bool IsUpper(string ch) => ch.Length > 0 && Rune.IsUpper(First(ch));

    public static bool IsLetterOrNumber(string ch) => IsLetter(ch) || IsNumber(ch);

    /// <summary>A CJK ideograph (Unicode's Ideographic property).</summary>
    public static bool IsIdeographic(Rune r)
    {
        int v = r.Value;
        return v is >= 0x4E00 and <= 0x9FFF or >= 0x3400 and <= 0x4DBF or >= 0xF900 and <= 0xFAFF
            or >= 0x20000 and <= 0x323AF or 0x3006 or 0x3007 or >= 0x3021 and <= 0x3029 or >= 0x3038 and <= 0x303A
            or >= 0x17000 and <= 0x18CFF or >= 0x1B170 and <= 0x1B2FF;
    }

    public static bool HasHan(string s)
    {
        foreach (var r in s.EnumerateRunes()) if (IsIdeographic(r)) return true;
        return false;
    }

    public static bool IsHanChar(string ch) => ch.Length > 0 && IsIdeographic(First(ch));

    public static bool AllWhitespace(string s)
    {
        foreach (var r in s.EnumerateRunes()) if (!Rune.IsWhiteSpace(r)) return false;
        return true;
    }

    public static bool Any(string s, Func<string, bool> test)
    {
        foreach (var ch in Chars(s)) if (test(ch)) return true;
        return false;
    }

    public static bool All(string s, Func<string, bool> test)
    {
        foreach (var ch in Chars(s)) if (!test(ch)) return false;
        return true;
    }

    /// <summary>Trims whitespace and newlines.</summary>
    public static string TrimSpace(string s) => s.Trim();

    /// <summary>Trims whitespace, newlines and punctuation.</summary>
    public static string TrimSpaceAndPunctuation(string s)
    {
        var chars = Chars(s);
        int a = 0, b = chars.Count;
        while (a < b && (IsWhitespace(chars[a]) || IsPunctuation(chars[a]))) a++;
        while (b > a && (IsWhitespace(chars[b - 1]) || IsPunctuation(chars[b - 1]))) b--;
        return string.Concat(chars.Skip(a).Take(b - a));
    }

    /// <summary>Trims spaces and tabs only (Swift's .whitespaces).</summary>
    public static string TrimBlanks(string s)
    {
        var chars = Chars(s);
        int a = 0, b = chars.Count;
        while (a < b && IsBlank(chars[a])) a++;
        while (b > a && IsBlank(chars[b - 1])) b--;
        return string.Concat(chars.Skip(a).Take(b - a));
    }

    static bool IsBlank(string ch) => IsWhitespace(ch) && ch != "\n" && ch != "\r" && ch != "\r\n" && ch != "\u2028" && ch != "\u2029"
        && ch != "\u000B" && ch != "\u000C" && ch != "\u0085";

    public static bool ContainsIgnoreCase(string text, string part) =>
        text.Contains(part, StringComparison.CurrentCultureIgnoreCase);
}
