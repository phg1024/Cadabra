using System.Text.Json.Nodes;

namespace Cadabra;

/// <summary>
/// Roughly how text sounds, to tell a mishearing (不许 → push, 派森 → Python) from a rewrite
/// (电脑 → 手机, engine → model). In the shared core (core/src/text.rs).
/// </summary>
public static class Phonetic
{
    public static string Key(string text) =>
        CoreLib.Text(new JsonObject { ["op"] = "phoneticKey", ["text"] = text })?.GetValue<string>() ?? "";

    public static bool Similar(string a, string b) =>
        CoreLib.Text(new JsonObject { ["op"] = "soundsAlike", ["a"] = a, ["b"] = b })?.GetValue<bool>() ?? false;

    /// <summary>
    /// Plain English words ("push", "evaluate"): a fix that rewrites one is too risky to apply blindly,
    /// since the same word is usually right.
    /// </summary>
    public static bool IsEnglishWord(string text) =>
        CoreLib.Text(new JsonObject { ["op"] = "isEnglishWord", ["text"] = text })?.GetValue<bool>() ?? false;
}
