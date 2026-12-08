import CCadabraCore
import Foundation

/// What a recording is for: dictation, an instruction for rewriting the selection (the rewrite key),
/// or a request for the agent (the agent key).
enum DictationMode: String { case dictate, rewrite, agent }

/// The rules for the dictation keys: which press starts, finishes, latches or drops a recording. They live in
/// the shared core (core/src/keys.rs), which the Windows version calls too; this is the app's view of it.
/// It only decides; `AppModel` does what it says (opens the microphone, shows the bar). Time comes in from
/// outside, so the rules can be tested without a keyboard: the cases are in Tests/key-sequences.json.
///
///     idle ──down──▶ arming (the microphone opens) ──armed (0.12 s later)──▶ recording, held
///                      │ up before that: a tap ──────▶ recording, latched (not with push to talk)
///                      │ chord or esc ───────────────▶ idle (disarm: the microphone closes, nothing kept)
///     recording, held ──up──▶ stop (held long enough, or push to talk)
///                          ──▶ latched (a short press with Adaptive; always with Press to start / stop)
///     recording ──down again──▶ stop      ──chord within 0.5 s of the press──▶ dropped silently
///     recording ──micLive (the first sound from the microphone)──▶ live: music turned down, the bar shows
///     leaving recording, however it ends ──▶ music back up (`AppModel.send`)
final class KeyMachine {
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

    /// The same as the core's (keys.rs): the app schedules `.armed` this long after `.arm`.
    static let armDelay: TimeInterval = 0.12

    private let core = cadabra_keys_new()
    private(set) var phase = Phase.idle

    deinit { cadabra_keys_free(core) }

    var isRecording: Bool { if case .recording = phase { true } else { false } }
    var recording: Recording? { if case .recording(let r) = phase { r } else { nil } }

    func handle(_ event: Event, trigger: TriggerMode, at now: Date) -> Action {
        let request: [String: Any] = ["event": event.json, "trigger": trigger.rawValue, "now": now.timeIntervalSinceReferenceDate]
        guard let answer = Core.call(request, { cadabra_keys_handle(core, $0) }),
              let action = Action(json: answer["action"]), let phase = Phase(json: answer["phase"]) else { return .none }
        self.phase = phase
        return action
    }
}

// MARK: - JSON, as the core reads and writes it

private extension KeyMachine.Event {
    var json: [String: Any] {
        switch self {
        case .down(let mode): ["type": "down", "mode": mode.rawValue]
        case .up(let mode): ["type": "up", "mode": mode.rawValue]
        case .chord: ["type": "chord"]
        case .armed: ["type": "armed"]
        case .toggle: ["type": "toggle"]
        case .finish: ["type": "finish"]
        case .cancel(let silently): ["type": "cancel", "silently": silently]
        case .startFailed: ["type": "startFailed"]
        case .micLive: ["type": "micLive"]
        }
    }
}

private extension KeyMachine.Action {
    init?(json: Any?) {
        guard let json = json as? [String: Any], let type = json["type"] as? String else { return nil }
        let mode = (json["mode"] as? String).flatMap(DictationMode.init(rawValue:))
        switch type {
        case "none": self = .none
        case "arm": self = .arm
        case "disarm": self = .disarm
        case "start":
            guard let mode, let latched = json["latched"] as? Bool else { return nil }
            self = .start(mode, latched: latched)
        case "stop": self = .stop(missedRelease: json["missedRelease"] as? Bool ?? false)
        case "cancel": self = .cancel(silently: json["silently"] as? Bool ?? false)
        case "latch": self = .latch
        case "live": self = .live
        default: return nil
        }
    }
}

private extension KeyMachine.Phase {
    init?(json: Any?) {
        guard let json = json as? [String: Any], let type = json["type"] as? String else { return nil }
        let mode = (json["mode"] as? String).flatMap(DictationMode.init(rawValue:))
        let pressedAt = (json["pressedAt"] as? Double).map(Date.init(timeIntervalSinceReferenceDate:))
        switch type {
        case "idle": self = .idle
        case "arming":
            guard let mode, let pressedAt, let trigger = (json["trigger"] as? String).flatMap(TriggerMode.init(rawValue:)) else { return nil }
            self = .arming(mode, trigger, pressedAt: pressedAt)
        case "recording":
            guard let mode, let pressedAt, let latched = json["latched"] as? Bool, let held = json["held"] as? Bool else { return nil }
            self = .recording(KeyMachine.Recording(mode: mode, latched: latched, held: held, pressedAt: pressedAt,
                                                   live: json["live"] as? Bool ?? false))
        default: return nil
        }
    }
}
