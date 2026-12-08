using System.Globalization;

namespace Cadabra;

/// <summary>
/// Text cut into characters as the macOS version cuts it (Swift's Characters, grapheme clusters). The character
/// tests themselves are in the shared core (core/src/text.rs).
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
}
