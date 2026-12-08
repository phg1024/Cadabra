using System.Text.Json.Nodes;

namespace Cadabra;

/// <summary>What a recording is for: dictation, or an instruction for rewriting the selection (the rewrite key).</summary>
public enum DictationMode { Dictate, Rewrite }

/// <summary>
/// The rules for the dictation keys: which press starts, finishes, latches or drops a recording. They live in the
/// shared core (core/src/keys.rs), which the Mac version calls too; this is the app's view of it. It only decides;
/// AppController does what it says (opens the microphone, shows the bar). Time comes in from outside, so the rules
/// can be tested without a keyboard: the cases are in Tests/key-sequences.json.
/// <code>
/// idle ──down──▶ arming ──armed (0.12 s later)──▶ recording, held
///                  │ up before that: a tap ──────▶ recording, latched (not with push to talk)
///                  │ chord or esc ───────────────▶ idle
/// recording, held ──up──▶ stop (held long enough, or push to talk)
///                      ──▶ latched (a short press with Adaptive; always with Press to start / stop)
/// recording ──down again──▶ stop      ──chord within 0.5 s of the press──▶ dropped silently
/// recording ──MicLive (the first sound from the microphone)──▶ live (the Mac turns music down)
/// </code>
/// </summary>
public sealed class KeyMachine : IDisposable
{
    public enum PhaseKind { Idle, Arming, Recording }

    /// <summary>
    /// Arming: the key is down and the microphone opens shortly, unless the key turns out to be a modifier.
    /// Recording: <paramref name="Latched"/> keeps going after the release (the next press ends it);
    /// <paramref name="Held"/> means the key that started it is still down; <paramref name="Live"/> that the
    /// microphone has sent sound.
    /// </summary>
    public readonly record struct Phase(PhaseKind Kind, DictationMode Mode = DictationMode.Dictate, TriggerMode Trigger = TriggerMode.Auto,
                                        bool Latched = false, bool Held = false, DateTime PressedAt = default, bool Live = false)
    {
        public static readonly Phase Idle = new(PhaseKind.Idle);
    }

    public enum EventKind
    {
        Down, Up,
        /// <summary>Another key, modifier or click while a dictation key is down.</summary>
        Chord,
        /// <summary>ArmDelay after the press (scheduled on Arm).</summary>
        Armed,
        /// <summary>The tray or bar: start a latched dictation, or finish.</summary>
        Toggle,
        /// <summary>Finish the recording, if there is one (the time limit).</summary>
        Finish,
        Cancel, CancelSilently,
        /// <summary>The microphone didn't open.</summary>
        StartFailed,
        /// <summary>The first sound from the microphone.</summary>
        MicLive,
    }

    public readonly record struct Event(EventKind Kind, DictationMode Mode = DictationMode.Dictate)
    {
        public static Event Down(DictationMode mode) => new(EventKind.Down, mode);
        public static Event Up(DictationMode mode) => new(EventKind.Up, mode);
        public static implicit operator Event(EventKind kind) => new(kind);
    }

    public enum ActionKind
    {
        None,
        /// <summary>Open the microphone now (the Mac does), and send Armed after ArmDelay.</summary>
        Arm,
        /// <summary>The press wasn't for dictation (a shortcut, esc): close the microphone, drop what it heard.</summary>
        Disarm,
        Start,
        Stop,
        Cancel,
        /// <summary>Now latched: the hint changes to "press again to finish".</summary>
        Latch,
        /// <summary>The microphone is live.</summary>
        Live,
    }

    /// <summary>
    /// Start: <see cref="Mode"/> and <see cref="Latched"/>. Stop: <see cref="MissedRelease"/> when it was pressed
    /// again while it still looked held, so its release never came. Cancel: <see cref="Silently"/>.
    /// </summary>
    public readonly record struct Action(ActionKind Kind, DictationMode Mode = DictationMode.Dictate, bool Latched = false,
                                         bool MissedRelease = false, bool Silently = false)
    {
        public static readonly Action None = new(ActionKind.None);
    }

    /// <summary>The same as the core's (keys.rs): the app sends Armed this long after Arm.</summary>
    public static readonly TimeSpan ArmDelay = TimeSpan.FromSeconds(0.12);

    IntPtr core = CoreLib.cadabra_keys_new();

    public Phase State { get; private set; } = Phase.Idle;
    public bool IsRecording => State.Kind == PhaseKind.Recording;

    public Action Handle(Event e, TriggerMode trigger, DateTime now)
    {
        var request = new JsonObject { ["event"] = Json(e), ["trigger"] = Name(trigger), ["now"] = Seconds(now) };
        var answer = CoreLib.Call(request, bytes => CoreLib.cadabra_keys_handle(core, bytes));
        if (answer?["action"] is not JsonObject action || answer["phase"] is not JsonObject phase) return Action.None;
        State = ToPhase(phase, now.Kind);
        return ToAction(action);
    }

    public void Dispose()
    {
        if (core != IntPtr.Zero) CoreLib.cadabra_keys_free(core);
        core = IntPtr.Zero;
        GC.SuppressFinalize(this);
    }

    ~KeyMachine() { if (core != IntPtr.Zero) CoreLib.cadabra_keys_free(core); }

    // JSON, as the core reads and writes it.

    static double Seconds(DateTime t) => t.Ticks / (double)TimeSpan.TicksPerSecond;
    static DateTime Time(double seconds, DateTimeKind kind) => new((long)Math.Round(seconds * TimeSpan.TicksPerSecond), kind);

    static string Name(DictationMode mode) => mode == DictationMode.Rewrite ? "rewrite" : "dictate";
    static DictationMode Mode(JsonNode? node) => node?.GetValue<string>() == "rewrite" ? DictationMode.Rewrite : DictationMode.Dictate;
    static string Name(TriggerMode trigger) => trigger switch { TriggerMode.PushToTalk => "pushToTalk", TriggerMode.Toggle => "toggle", _ => "auto" };
    static TriggerMode Trigger(JsonNode? node) => node?.GetValue<string>() switch { "pushToTalk" => TriggerMode.PushToTalk, "toggle" => TriggerMode.Toggle, _ => TriggerMode.Auto };
    static bool Flag(JsonNode? node) => node?.GetValue<bool>() ?? false;

    static JsonObject Json(Event e) => e.Kind switch
    {
        EventKind.Down => new() { ["type"] = "down", ["mode"] = Name(e.Mode) },
        EventKind.Up => new() { ["type"] = "up", ["mode"] = Name(e.Mode) },
        EventKind.Cancel => new() { ["type"] = "cancel", ["silently"] = false },
        EventKind.CancelSilently => new() { ["type"] = "cancel", ["silently"] = true },
        EventKind.StartFailed => new() { ["type"] = "startFailed" },
        EventKind.MicLive => new() { ["type"] = "micLive" },
        var kind => new() { ["type"] = kind.ToString().ToLowerInvariant() },   // chord, armed, toggle, finish
    };

    static Action ToAction(JsonObject a) => a["type"]?.GetValue<string>() switch
    {
        "arm" => new(ActionKind.Arm),
        "disarm" => new(ActionKind.Disarm),
        "start" => new(ActionKind.Start, Mode(a["mode"]), Latched: Flag(a["latched"])),
        "stop" => new(ActionKind.Stop, MissedRelease: Flag(a["missedRelease"])),
        "cancel" => new(ActionKind.Cancel, Silently: Flag(a["silently"])),
        "latch" => new(ActionKind.Latch),
        "live" => new(ActionKind.Live),
        _ => Action.None,
    };

    static Phase ToPhase(JsonObject p, DateTimeKind kind) => p["type"]?.GetValue<string>() switch
    {
        "arming" => new(PhaseKind.Arming, Mode(p["mode"]), Trigger(p["trigger"]), PressedAt: Time(p["pressedAt"]!.GetValue<double>(), kind)),
        "recording" => new(PhaseKind.Recording, Mode(p["mode"]), Latched: Flag(p["latched"]), Held: Flag(p["held"]),
                           PressedAt: Time(p["pressedAt"]!.GetValue<double>(), kind), Live: Flag(p["live"])),
        _ => Phase.Idle,
    };
}
