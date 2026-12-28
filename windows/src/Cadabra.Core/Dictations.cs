using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Cadabra;

/// <summary>
/// A dictation's life, from the recording to the text in the field, as the shared core decides it
/// (core/src/dictation.rs; the Mac version asks the same). Every recording gets an id at its start and every
/// later event about it carries that id, so a new recording can't change anything about an earlier one.
/// The app reads the field (LiveField.Read) and does what comes back (LiveField.Perform). The cases are in
/// Tests/dictation-scenarios.json.
/// </summary>
public sealed class Dictations : IDisposable
{
    public enum Focus { Same, Moved, Secure }

    /// <summary>The field as the core needs it. <paramref name="Before"/>: the text right before the caret (null: the app doesn't say).</summary>
    public readonly record struct Field(Focus Focus, string? Before = null, bool Selected = false)
    {
        public static readonly Field Moved = new(Focus.Moved);

        /// <summary>Why live typing stopped on this reading of the field, for the log.</summary>
        public string WhyLiveStops => Focus switch
        {
            Focus.Moved => "the focus moved",
            Focus.Secure => "a password field has the focus",
            _ => Before == null ? "the field doesn't say where its caret is" : "the field didn't show the typed words in time",
        };
    }

    public enum ActionKind
    {
        None,
        /// <summary>Backspace <see cref="Action.Backspaces"/> characters, then type <see cref="Action.Insert"/>.</summary>
        Edit,
        /// <summary>Leave the field alone this time (an edit may still be on its way).</summary>
        Wait,
        /// <summary>Show the words in the bar: live typing stopped for this dictation.</summary>
        Bar,
        /// <summary>Show the words in the bar for now: an earlier dictation isn't in the field yet; they go in once it is.</summary>
        Queued,
        /// <summary>Ask again after <see cref="Action.After"/> seconds.</summary>
        Retry,
        /// <summary>Leave the field alone and copy the text.</summary>
        Copy,
        /// <summary>Nothing of it is in the field: paste as usual.</summary>
        Paste,
    }

    /// <summary><paramref name="Last"/>: the dictation won't type again.</summary>
    public readonly record struct Action(ActionKind Kind, int Backspaces = 0, string Insert = "", bool Last = false, double After = 0)
    {
        public static readonly Action None = new(ActionKind.None);
    }

    IntPtr core = CoreLib.cadabra_dictations_new();

    public (ulong Id, bool Live) Start(bool liveWanted)
    {
        var answer = Send(new JsonObject { ["type"] = "start", ["liveWanted"] = liveWanted });
        if (answer?["type"]?.GetValue<string>() != "started") return (0, false);
        return (answer["id"]!.GetValue<ulong>(), answer["live"]!.GetValue<bool>());
    }

    public Action Preview(ulong id, string text, Field field) =>
        ToAction(Send(new JsonObject { ["type"] = "preview", ["id"] = id, ["text"] = text, ["field"] = Json(field) }));

    /// <summary>The recording ended; what of it is in the field now.</summary>
    public string Stop(ulong id) => Send(new JsonObject { ["type"] = "stop", ["id"] = id })?["typed"]?.GetValue<string>() ?? "";

    public Action Deliver(ulong id, string text, Field field) =>
        ToAction(Send(new JsonObject { ["type"] = "deliver", ["id"] = id, ["text"] = text, ["field"] = Json(field) }));

    public Action Cancel(ulong id, Field field) =>
        ToAction(Send(new JsonObject { ["type"] = "cancel", ["id"] = id, ["field"] = Json(field) }));

    /// <summary>For the shared scenarios: an event exactly as the file has it, the answer exactly as the core gives it.</summary>
    public JsonObject? Raw(JsonObject e, double now) =>
        CoreLib.Call(new JsonObject { ["event"] = e, ["now"] = now }, bytes => CoreLib.cadabra_dictations_handle(core, bytes));

    JsonObject? Send(JsonObject e) => Raw(e, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);

    public void Dispose()
    {
        if (core != IntPtr.Zero) CoreLib.cadabra_dictations_free(core);
        core = IntPtr.Zero;
        GC.SuppressFinalize(this);
    }

    ~Dictations() { if (core != IntPtr.Zero) CoreLib.cadabra_dictations_free(core); }

    static JsonObject Json(Field f) => new()
    {
        ["focus"] = f.Focus switch { Focus.Moved => "moved", Focus.Secure => "secure", _ => "same" },
        ["before"] = f.Before,
        ["selected"] = f.Selected,
    };

    /// <summary>Null when the app doesn't know the answer (a newer core).</summary>
    public static Action? Parse(JsonObject? a) => a?["type"]?.GetValue<string>() switch
    {
        "none" => Action.None,
        "edit" => new(ActionKind.Edit, a["backspaces"]!.GetValue<int>(), a["insert"]!.GetValue<string>(), a["last"]?.GetValue<bool>() ?? false),
        "wait" => new(ActionKind.Wait),
        "bar" => new(ActionKind.Bar),
        "queued" => new(ActionKind.Queued),
        "retry" => new(ActionKind.Retry, After: a["after"]!.GetValue<double>()),
        "copy" => new(ActionKind.Copy),
        "paste" => new(ActionKind.Paste),
        _ => null,
    };

    static Action ToAction(JsonObject? a) => Parse(a) ?? Action.None;
}
