using System.Text.Json.Nodes;

namespace Cadabra;

/// <summary>
/// The text around the cursor in the field being dictated into, read through UI Automation when the user
/// stops talking. Names and terms in it help twice: the speech decoder favours its uncommon words and the
/// correction model sees how they are written. Used for this one dictation and dropped; never stored or
/// logged. Password fields are skipped, and apps that don't expose their text simply give none. The cutting
/// and choosing is in the shared core (core/src/text.rs).
/// </summary>
public sealed record FocusContext(string Before, string After)
{
    public bool IsEmpty => Before.Length == 0 && After.Length == 0;

    /// <summary>
    /// Without <paramref name="typed"/> (text this dictation already put in the field) where it sits, just
    /// before the cursor; null when nothing else is left.
    /// </summary>
    public FocusContext? Without(string typed) =>
        Of(CoreLib.Text(new JsonObject { ["op"] = "without", ["before"] = Before, ["after"] = After, ["typed"] = typed }));

    /// <summary>The text up to 400 characters before the caret (a UTF-16 offset) and 150 after it.</summary>
    public static FocusContext Around(string text, int caret) =>
        Of(CoreLib.Text(new JsonObject { ["op"] = "around", ["text"] = text, ["caret"] = caret })) ?? new FocusContext("", "");

    /// <summary>
    /// Words worth favouring while recognizing: names and identifiers rather than everyday English
    /// (Jonathan, useState, kubectl, P2S), nearest the cursor first, at most <paramref name="limit"/>.
    /// </summary>
    public List<string> Words(int limit = 20) =>
        (CoreLib.Text(new JsonObject { ["op"] = "contextWords", ["before"] = Before, ["after"] = After, ["limit"] = limit }) as JsonArray ?? [])
            .Select(w => w!.GetValue<string>()).ToList();

    /// <summary>For the correction model: the text with the cursor marked.</summary>
    public string Prompt => $"{Before}⟨光标⟩{After}";

    static FocusContext? Of(JsonNode? parts) =>
        parts is JsonObject o ? new FocusContext(o["before"]?.GetValue<string>() ?? "", o["after"]?.GetValue<string>() ?? "") : null;
}
