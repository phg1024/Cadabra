import AppKit
import ApplicationServices

/// The text around the cursor in the field being dictated into, read through Accessibility when the user
/// stops talking. Names and terms in it help twice: the speech decoder favours its uncommon words (a
/// colleague's name in the chat, a variable in the editor) and the correction model sees how they are
/// written. Used for this one dictation and dropped; never stored or logged. Password fields are skipped,
/// and apps that don't expose their text simply give none.
struct FocusContext: Equatable {
    var before: String
    var after: String

    var isEmpty: Bool { before.isEmpty && after.isEmpty }

    /// Without `typed` (the dictation's own live draft) where it sits, just before the cursor; nil when
    /// nothing else is left.
    func without(_ typed: String) -> FocusContext? {
        (Core.text(["op": "without", "before": before, "after": after, "typed": typed]) as? [String: String]).map(Self.init)
    }


    @MainActor
    static func read() -> FocusContext? {
        guard NSWorkspace.shared.frontmostApplication?.processIdentifier != getpid(),
              let element = TextInjector.focusedElement(), !TextInjector.isSecure(element) else { return nil }
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, kAXValueAttribute as CFString, &value) == .success,
              let text = value as? String, !text.isEmpty else { return nil }
        var caret = text.utf16.count
        var range: CFTypeRef?
        if AXUIElementCopyAttributeValue(element, kAXSelectedTextRangeAttribute as CFString, &range) == .success,
           let range, CFGetTypeID(range) == AXValueGetTypeID() {
            var r = CFRange()
            if AXValueGetValue(range as! AXValue, .cfRange, &r) { caret = r.location }
        }
        let context = around(text, caret: caret)
        return context.isEmpty ? nil : context
    }

    /// The text up to 400 characters before the caret (a UTF-16 offset) and 150 after it.
    static func around(_ text: String, caret: Int) -> FocusContext {
        FocusContext(Core.text(["op": "around", "text": text, "caret": caret]) as? [String: String] ?? [:])
    }

    /// Words worth favouring while recognizing: names and identifiers rather than everyday English
    /// (Jonathan, useState, kubectl, P2S), nearest the cursor first, at most `limit`.
    func words(limit: Int = 20) -> [String] {
        Core.text(["op": "contextWords", "before": before, "after": after, "limit": limit]) as? [String] ?? []
    }

    /// For the correction model: the text with the cursor marked.
    var prompt: String { "\(before)⟨光标⟩\(after)" }
}

private extension FocusContext {
    init(_ parts: [String: String]) {
        self.init(before: parts["before"] ?? "", after: parts["after"] ?? "")
    }
}
