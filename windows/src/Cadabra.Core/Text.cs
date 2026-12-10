using System.Globalization;
using System.Text.Json.Nodes;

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

    /// <summary>
    /// A terminal (Windows Terminal, the console, PuTTY, …) by its program name: a screen the shell or tmux redraws,
    /// not a field, so live typing stays out of it. The list is the shared core's.
    /// </summary>
    public static bool IsTerminal(string program) =>
        CoreLib.Text(new JsonObject { ["op"] = "isTerminal", ["app"] = program })?.GetValue<bool>() ?? false;
}
