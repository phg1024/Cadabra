namespace Cadabra;

/// <summary>What a recording is for: dictation, or an instruction for rewriting the selection (the rewrite key).</summary>
public enum DictationMode { Dictate, Rewrite }

/// <summary>
/// The rules for the dictation keys, in one place: which press starts, finishes, latches or drops a recording.
/// It only decides; AppController does what it says (opens the microphone, shows the bar). Time comes in from
/// outside, so the rules can be tested without a keyboard: the cases are in Tests/key-sequences.json, shared
/// with the Mac version (KeyMachine.swift), and the two must agree.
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
public sealed class KeyMachine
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

    public static readonly TimeSpan ArmDelay = TimeSpan.FromSeconds(0.12);
    /// <summary>A press shorter than this (with Adaptive) is a tap: recording keeps going after the release.</summary>
    public static readonly TimeSpan HoldThreshold = TimeSpan.FromSeconds(0.35);
    /// <summary>
    /// Another key this soon after the dictation key means it was a modifier (Alt+Tab) and the recording is
    /// dropped. Later ones are the user doing something else while talking.
    /// </summary>
    public static readonly TimeSpan ChordWindow = TimeSpan.FromSeconds(0.5);

    public Phase State { get; private set; } = Phase.Idle;
    public bool IsRecording => State.Kind == PhaseKind.Recording;

    public Action Handle(Event e, TriggerMode trigger, DateTime now)
    {
        var s = State;
        switch (s.Kind, e.Kind)
        {
            case (PhaseKind.Idle, EventKind.Down):
                State = new(PhaseKind.Arming, e.Mode, trigger, PressedAt: now);
                return new(ActionKind.Arm);
            case (PhaseKind.Arming, EventKind.Armed):
            {
                bool latched = s.Trigger == TriggerMode.Toggle;
                State = new(PhaseKind.Recording, s.Mode, Latched: latched, Held: true, PressedAt: s.PressedAt);
                return new(ActionKind.Start, s.Mode, latched);
            }
            case (PhaseKind.Arming, EventKind.Up) when e.Mode == s.Mode:
                // Released before the microphone opened: a quick tap, which starts a hands-free recording.
                if (s.Trigger == TriggerMode.PushToTalk) { State = Phase.Idle; return new(ActionKind.Disarm); }
                State = new(PhaseKind.Recording, s.Mode, Latched: true, PressedAt: now);
                return new(ActionKind.Start, s.Mode, Latched: true);
            case (PhaseKind.Arming, EventKind.Chord or EventKind.Cancel or EventKind.CancelSilently or EventKind.StartFailed):
                State = Phase.Idle;
                return new(ActionKind.Disarm);
            case (PhaseKind.Idle or PhaseKind.Arming, EventKind.Toggle):
                State = new(PhaseKind.Recording, DictationMode.Dictate, Latched: true, PressedAt: now);
                return new(ActionKind.Start, DictationMode.Dictate, Latched: true);

            case (PhaseKind.Recording, EventKind.Down) when e.Mode == s.Mode:
                // Held-to-talk never sees a second press, unless the release went missing: stop then too.
                State = Phase.Idle;
                return new(ActionKind.Stop, MissedRelease: s.Held);
            case (PhaseKind.Recording, EventKind.Up) when e.Mode == s.Mode && s.Held:
                switch (trigger)
                {
                    case TriggerMode.PushToTalk:
                        State = Phase.Idle;
                        return new(ActionKind.Stop);
                    case TriggerMode.Toggle:
                        State = s with { Held = false };
                        return Action.None;
                    default:
                        if (now - s.PressedAt >= HoldThreshold) { State = Phase.Idle; return new(ActionKind.Stop); }
                        State = s with { Held = false, Latched = true };   // a tap: keep listening until the next press
                        return new(ActionKind.Latch);
                }
            case (PhaseKind.Recording, EventKind.Chord) when s.Held && now - s.PressedAt < ChordWindow:
                State = Phase.Idle;
                return new(ActionKind.Cancel, Silently: true);
            case (PhaseKind.Recording, EventKind.Toggle or EventKind.Finish):
                State = Phase.Idle;
                return new(ActionKind.Stop);
            case (PhaseKind.Recording, EventKind.Cancel or EventKind.CancelSilently):
                State = Phase.Idle;
                return new(ActionKind.Cancel, Silently: e.Kind == EventKind.CancelSilently);
            case (PhaseKind.Recording, EventKind.StartFailed):
                State = Phase.Idle;
                return Action.None;
            case (PhaseKind.Recording, EventKind.MicLive) when !s.Live:
                State = s with { Live = true };
                return new(ActionKind.Live);
            default:
                return Action.None;
        }
    }
}
