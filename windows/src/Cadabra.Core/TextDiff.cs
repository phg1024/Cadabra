using System.Text;
using System.Text.Json.Nodes;

namespace Cadabra;

/// <summary>The changes between what was typed and what the user turned it into. In the shared core (core/src/text.rs).</summary>
public static class TextDiff
{
    /// <summary>The word substitutions (heard, meant): nothing when the edit looks like a rewrite rather than a fix.</summary>
    public static List<(string Heard, string Meant)> Fixes(string typed, string edited) =>
        (CoreLib.Text(new JsonObject { ["op"] = "fixes", ["typed"] = typed, ["edited"] = edited }) as JsonArray ?? [])
            .Select(pair => pair as JsonArray)
            .Where(pair => pair is { Count: 2 })
            .Select(pair => (pair![0]!.GetValue<string>(), pair[1]!.GetValue<string>()))
            .ToList();

    /// <summary>
    /// <paramref name="edited"/> with its changes vetted: <paramref name="vet"/> gets each change as
    /// (original, edited) text and returns what to put there.
    /// </summary>
    public static string Merge(string original, string edited, Func<string, string, string> vet)
    {
        if (CoreLib.Text(new JsonObject { ["op"] = "pieces", ["original"] = original, ["edited"] = edited }) is not JsonArray pieces) return edited;
        var sb = new StringBuilder();
        foreach (var piece in pieces)
        {
            if (piece?["same"] is JsonNode same) sb.Append(same.GetValue<string>());
            else sb.Append(vet(piece?["removed"]?.GetValue<string>() ?? "", piece?["added"]?.GetValue<string>() ?? ""));
        }
        return sb.ToString();
    }

    /// <summary><paramref name="typed"/> with just the user's substitutions, where they made them: the training label for the audio.</summary>
    public static string Substitutions(string typed, string edited) =>
        CoreLib.Text(new JsonObject { ["op"] = "substitutions", ["typed"] = typed, ["edited"] = edited })?.GetValue<string>() ?? typed;

    /// <summary>Whether <paramref name="text"/> has <paramref name="term"/> in it: as a whole word, in any case, when the term is English.</summary>
    public static bool Contains(string text, string term) =>
        CoreLib.Text(new JsonObject { ["op"] = "containsTerm", ["text"] = text, ["term"] = term })?.GetValue<bool>() ?? false;

    /// <summary>English words and numbers as one token each; every other character on its own.</summary>
    public static List<string> Tokens(string text) =>
        (CoreLib.Text(new JsonObject { ["op"] = "tokens", ["text"] = text }) as JsonArray ?? []).Select(t => t!.GetValue<string>()).ToList();
}
