import AppKit
import Carbon
import CCadabraCore
import Foundation

/// A dictation's life, from the recording to the text in the field, as the shared core decides it
/// (core/src/dictation.rs; the Windows version asks the same). Every recording gets an id at its start and
/// every later event about it carries that id, so a new recording can't change anything about an earlier one.
/// The app reads the field (`LiveField.read`) and does what comes back (`LiveField.perform`).
@MainActor
final class Dictations {
    struct Field {
        enum Focus: String { case same, moved, secure }
        var focus: Focus
        /// The text right before the caret; nil when the app doesn't say.
        var before: String?
        var selected: Bool

        /// Why live typing stopped on this reading of the field, for the log.
        var whyLiveStops: String {
            switch focus {
            case .moved: return "the focus moved"
            case .secure: return "a password field has the focus"
            case .same: return before == nil ? "the field doesn't say where its caret is"
                                             : "the field didn't show the typed words in time"
            }
        }

        var json: [String: Any] {
            ["focus": focus.rawValue, "before": before.map { $0 as Any } ?? NSNull(), "selected": selected]
        }
    }

    enum Action: Equatable {
        case started(id: UInt64, live: Bool)
        case stopped(typed: String)
        case none
        /// Backspace this many characters, then insert the text. `last`: the dictation won't type again.
        case edit(backspaces: Int, insert: String, last: Bool)
        case wait
        /// Show the words in the bar; live typing stopped for this dictation.
        case bar
        /// Show the words in the bar for now: an earlier dictation isn't in the field yet; they go in once it is.
        case queued
        case retry(after: TimeInterval)
        /// Leave the field alone and copy the text.
        case copy
        /// Nothing of it is in the field: paste as usual.
        case paste
    }

    private let core = cadabra_dictations_new()

    deinit { cadabra_dictations_free(core) }

    func start(liveWanted: Bool) -> (id: UInt64, live: Bool) {
        if case .started(let id, let live) = send(["type": "start", "liveWanted": liveWanted]) { return (id, live) }
        return (0, false)
    }

    func preview(_ id: UInt64, text: String, field: Field) -> Action {
        send(["type": "preview", "id": id, "text": text, "field": field.json])
    }

    /// The recording ended; what of it is in the field now.
    func stop(_ id: UInt64) -> String {
        if case .stopped(let typed) = send(["type": "stop", "id": id]) { return typed }
        return ""
    }

    func deliver(_ id: UInt64, text: String, field: Field) -> Action {
        send(["type": "deliver", "id": id, "text": text, "field": field.json])
    }

    func cancel(_ id: UInt64, field: Field) -> Action {
        send(["type": "cancel", "id": id, "field": field.json])
    }

    /// For the shared scenarios: an event exactly as the file has it, the answer exactly as the core gives it.
    func raw(_ event: [String: Any], now: TimeInterval) -> [String: Any]? {
        Core.call(["event": event, "now": now]) { cadabra_dictations_handle(core, $0) }
    }

    private func send(_ event: [String: Any]) -> Action {
        guard let answer = raw(event, now: ProcessInfo.processInfo.systemUptime) else { return .none }
        return Action(json: answer) ?? .none
    }
}

extension Dictations.Action {
    init?(json: [String: Any]) {
        switch json["type"] as? String {
        case "started":
            guard let id = (json["id"] as? NSNumber)?.uint64Value, let live = json["live"] as? Bool else { return nil }
            self = .started(id: id, live: live)
        case "stopped": self = .stopped(typed: json["typed"] as? String ?? "")
        case "none": self = .none
        case "edit":
            guard let backspaces = json["backspaces"] as? Int, let insert = json["insert"] as? String else { return nil }
            self = .edit(backspaces: backspaces, insert: insert, last: json["last"] as? Bool ?? false)
        case "wait": self = .wait
        case "bar": self = .bar
        case "queued": self = .queued
        case "retry": self = .retry(after: json["after"] as? Double ?? 0.1)
        case "copy": self = .copy
        case "paste": self = .paste
        default: return nil
        }
    }
}

/// The field a dictation types into: what the core needs to know about it, and the edits it asks for.
@MainActor
enum LiveField {
    /// How much of the text before the caret to read: more than a dictation types (90 s of speech).
    static let readLimit = 4000

    /// The field as it is now, for a dictation that started in `target`.
    static func read(_ target: TextInjector.Target?) -> Dictations.Field {
        guard let target, NSWorkspace.shared.frontmostApplication?.processIdentifier == target.pid else {
            return Dictations.Field(focus: .moved, before: nil, selected: false)
        }
        if IsSecureEventInputEnabled() || TextInjector.focusedElement().map(TextInjector.isSecure) == true {
            return Dictations.Field(focus: .secure, before: nil, selected: false)
        }
        let (before, selected) = TextInjector.beforeCaret(limit: readLimit)
        return Dictations.Field(focus: .same, before: before, selected: selected)
    }

    /// Backspaces over `backspaces` characters, then pastes `insert` (pasting, unlike typing, gets past an
    /// input method). The clipboard goes back after `restoreAfter`, as after any paste.
    static func perform(backspaces: Int, insert: String, restoreAfter: TimeInterval?) {
        TextInjector.postBackspaces(backspaces)
        guard !insert.isEmpty else { return }
        ClipboardSwap.general.put(insert, restoreAfter: restoreAfter)
        TextInjector.postCommand(9)
    }
}
