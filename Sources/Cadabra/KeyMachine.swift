import Foundation

/// What a recording is for: dictation, an instruction for rewriting the selection (the rewrite key),
/// or a request for the agent (the agent key).
enum DictationMode: String { case dictate, rewrite, agent }

/// The rules for the dictation keys, in one place: which press starts, finishes, latches or drops a
/// recording. It only decides; `AppModel` does what it says (opens the microphone, shows the bar).
/// Time comes in from outside, so the rules can be tested without a keyboard: the cases are in
/// Tests/key-sequences.json, shared with the Windows version.
///
///     idle ──down──▶ arming (the microphone opens) ──armed (0.12 s later)──▶ recording, held
///                      │ up before that: a tap ──────▶ recording, latched (not with push to talk)
///                      │ chord or esc ───────────────▶ idle (disarm: the microphone closes, nothing kept)
///     recording, held ──up──▶ stop (held long enough, or push to talk)
///                          ──▶ latched (a short press with Adaptive; always with Press to start / stop)
///     recording ──down again──▶ stop      ──chord within 0.5 s of the press──▶ dropped silently
///     recording ──micLive (the first sound from the microphone)──▶ live: music turned down, the bar shows
///     leaving recording, however it ends ──▶ music back up (`AppModel.send`)
struct KeyMachine: Equatable {
    struct Recording: Equatable {
        var mode: DictationMode
        /// Keeps going after the key is released; the next press ends it.
        var latched: Bool
        /// The key that started it is still down.
        var held: Bool
        var pressedAt: Date
        /// The microphone has sent sound. AirPods take up to seconds to switch to call mode first.
        var live = false
    }

    enum Phase: Equatable {
        case idle
        /// The key is down and the microphone opens shortly, unless the key turns out to be a modifier.
        case arming(DictationMode, TriggerMode, pressedAt: Date)
        case recording(Recording)
    }

    enum Event: Equatable {
        case down(DictationMode), up(DictationMode)
        /// Another key, modifier or click while a dictation key is down.
        case chord
        /// `armDelay` after the press (scheduled on `.arm`).
        case armed
        /// The menu, tray or bar: start a latched dictation, or finish.
        case toggle
        /// Finish the recording, if there is one (the bar, the time limit).
        case finish
        case cancel(silently: Bool)
        /// The microphone didn't open.
        case startFailed
        /// The first sound from the microphone.
        case micLive
    }

    enum Action: Equatable {
        case none
        /// Open the microphone now, so the first word is kept, and send `.armed` after `armDelay`.
        case arm
        /// The press wasn't for dictation (a shortcut, esc): close the microphone, drop what it heard.
        case disarm
        case start(DictationMode, latched: Bool)
        /// `missedRelease`: pressed again while it still looked held, so its release never came.
        case stop(missedRelease: Bool)
        case cancel(silently: Bool)
        /// Now latched: the hint changes to "press again to finish".
        case latch
        /// The microphone is live: turn music down, and the start sound and the bar can come.
        case live
    }

    static let armDelay: TimeInterval = 0.12
    /// A press shorter than this (with Adaptive) is a tap: recording keeps going after the release.
    static let holdThreshold: TimeInterval = 0.35
    /// Another key or a click this soon after the dictation key means it was a modifier (⌥E, ⌥-click)
    /// and the recording is dropped. Later ones are the user doing something else while talking.
    static let chordWindow: TimeInterval = 0.5

    private(set) var phase = Phase.idle

    var isRecording: Bool { if case .recording = phase { true } else { false } }
    var recording: Recording? { if case .recording(let r) = phase { r } else { nil } }

    mutating func handle(_ event: Event, trigger: TriggerMode, at now: Date) -> Action {
        switch (phase, event) {
        case (.idle, .down(let mode)):
            phase = .arming(mode, trigger, pressedAt: now)
            return .arm
        case (.arming(let mode, let armedTrigger, let pressedAt), .armed):
            phase = .recording(Recording(mode: mode, latched: armedTrigger == .toggle, held: true, pressedAt: pressedAt))
            return .start(mode, latched: armedTrigger == .toggle)
        case (.arming(let mode, let armedTrigger, _), .up(let released)) where released == mode:
            // Released before the microphone opened: a quick tap, which starts a hands-free recording.
            guard armedTrigger != .pushToTalk else { phase = .idle; return .disarm }
            phase = .recording(Recording(mode: mode, latched: true, held: false, pressedAt: now))
            return .start(mode, latched: true)
        case (.arming, .chord), (.arming, .cancel), (.arming, .startFailed):
            phase = .idle
            return .disarm
        case (.idle, .toggle), (.arming, .toggle):
            phase = .recording(Recording(mode: .dictate, latched: true, held: false, pressedAt: now))
            return .start(.dictate, latched: true)

        case (.recording(let r), .down(let pressed)) where pressed == r.mode:
            // Held-to-talk never sees a second press, unless the release went missing: stop then too,
            // rather than leaving only esc.
            phase = .idle
            return .stop(missedRelease: r.held)
        case (.recording(var r), .up(let released)) where released == r.mode && r.held:
            r.held = false
            switch trigger {
            case .pushToTalk:
                phase = .idle
                return .stop(missedRelease: false)
            case .toggle:
                phase = .recording(r)
                return .none
            case .auto:
                if now.timeIntervalSince(r.pressedAt) >= Self.holdThreshold {
                    phase = .idle
                    return .stop(missedRelease: false)
                }
                r.latched = true   // a tap: keep listening until the next press
                phase = .recording(r)
                return .latch
            }
        case (.recording(let r), .chord) where r.held && now.timeIntervalSince(r.pressedAt) < Self.chordWindow:
            phase = .idle
            return .cancel(silently: true)
        case (.recording, .toggle), (.recording, .finish):
            phase = .idle
            return .stop(missedRelease: false)
        case (.recording, .cancel(let silently)):
            phase = .idle
            return .cancel(silently: silently)
        case (.recording, .startFailed):
            phase = .idle
            return .none
        case (.recording(var r), .micLive) where !r.live:
            r.live = true
            phase = .recording(r)
            return .live

        default:
            return .none
        }
    }
}
