import AppKit
import ApplicationServices
import Carbon
import os

private let log = Logger(subsystem: "com.peihongguo.Cadabra", category: "paste")

/// Puts text at the cursor of whatever app has focus: clipboard + a synthetic ⌘V,
/// then (optionally) puts the previous clipboard back.
enum TextInjector {
    /// Tags our synthetic key events so the hotkey monitor ignores them.
    static let eventMarker: Int64 = 0x4D_5769_7370   // "MWisp"

    /// Where the text should go: the app and field that had focus when the user finished speaking.
    struct Target {
        let pid: pid_t
        let element: AXUIElement?
        /// An app showing another computer's screen (see `remoteViewers`).
        var remote = false
        /// A terminal (iTerm2, Terminal, …): a screen a shell or tmux redraws, not a field (the core's `isTerminal`).
        var terminal = false

        /// Nil when our own app is in front (the menu's button), where there is nothing to compare.
        @MainActor static func current() -> Target? {
            guard let app = NSWorkspace.shared.frontmostApplication, app.processIdentifier != getpid() else { return nil }
            return Target(pid: app.processIdentifier, element: focusedElement(),
                          remote: isRemoteViewer(app.bundleIdentifier), terminal: isTerminal(app.bundleIdentifier))
        }

        /// Still in front, and (when the app tells) the same field.
        @MainActor var isStillFocused: Bool {
            guard NSWorkspace.shared.frontmostApplication?.processIdentifier == pid else { return false }
            guard let element, let now = focusedElement() else { return true }
            return CFEqual(element, now)
        }
    }

    /// Why a paste was not made; the text is on the clipboard instead.
    enum Refusal { case noAccess, focusMoved, secureField }

    /// Pastes unless focus moved away from `target` meanwhile or a password field has it; returns why not.
    /// The clipboard goes back to the user's after `settle(restore:)` or a few seconds.
    @MainActor
    static func paste(_ text: String, restoreClipboard: Bool, into target: Target?) async -> Refusal? {
        guard AXIsProcessTrusted() else { return .noAccess }
        if let target, !target.isStillFocused { return .focusMoved }
        if IsSecureEventInputEnabled() || focusedElement().map(isSecure) == true { return .secureField }
        if let target, target.remote {
            // The other computer pastes from its own clipboard, and nothing here can tell whether the text arrived,
            // so the text stays on ours (a second ⌘V still pastes it), as a plain copy the viewer may send over.
            ClipboardSwap.general.put(text, restoreAfter: nil, thisMacOnly: false)
            // Apple Remote Desktop and Screen Sharing send the clipboard when they become active, not when it
            // changes: step out to ourselves (no windows, only the menu bar changes) and back.
            guard let viewer = NSRunningApplication(processIdentifier: target.pid) else { return .focusMoved }
            let front = { NSWorkspace.shared.frontmostApplication?.processIdentifier }
            NSApp.activate(ignoringOtherApps: true)
            try? await Task.sleep(for: .seconds(0.15))
            var via = "Cadabra"
            if front() == target.pid {
                // macOS may not let an app the user didn't click come forward: step out through Finder instead.
                via = "Finder"
                NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.finder").first?.activate(options: [])
                try? await Task.sleep(for: .seconds(0.15))
            }
            let left = front() != target.pid
            viewer.activate(options: [])
            try? await Task.sleep(for: .seconds(remoteClipboardDelay))
            let back = front() == target.pid
            log.notice("remote paste into \(viewer.bundleIdentifier ?? "?", privacy: .public): stepped out via \(via, privacy: .public) \(left ? "ok" : "failed", privacy: .public), back \(back ? "ok" : "failed", privacy: .public)")
            guard back else { return .focusMoved }
            await postRemoteCommandV()
            return nil
        }
        ClipboardSwap.general.put(text, restoreAfter: restoreClipboard ? 3 : nil)
        postCommandV()
        return nil
    }

    /// Apps that show another computer's screen and pass the clipboard on: Screen Sharing, Apple Remote Desktop,
    /// Microsoft's Windows App (Remote Desktop), Screens, Jump Desktop, RealVNC, TeamViewer, AnyDesk, Parsec.
    static let remoteViewers: Set<String> = [
        "com.apple.ScreenSharing", "com.apple.RemoteDesktop",
        "com.microsoft.rdc.macos", "com.microsoft.rdc.mac",
        "com.edovia.screens5.mac", "com.edovia.screens4.mac", "com.edovia.screens.mac",
        "com.p5sys.jump.mac.viewer", "com.p5sys.jump.mac.viewer.web",
        "com.realvnc.vncviewer", "com.teamviewer.TeamViewer", "com.philandro.anydesk", "tv.parsec.www",
    ]
    static func isRemoteViewer(_ bundleIdentifier: String?) -> Bool {
        bundleIdentifier.map(remoteViewers.contains) ?? false
    }
    static func isTerminal(_ bundleIdentifier: String?) -> Bool {
        bundleIdentifier.map { Core.text(["op": "isTerminal", "app": $0]) as? Bool ?? false } ?? false
    }

    /// How long a remote viewer gets to send the clipboard over before ⌘V.
    static let remoteClipboardDelay = 0.35

    /// ⌘V the way a keyboard sends it: the left ⌘ goes down on its own, and the flags say which ⌘. A remote viewer
    /// forwards only that: it drops a V that merely carries the ⌘ flag, and sends a plain "v" without the left-⌘ bit.
    private static func postRemoteCommandV() async {
        let source = CGEventSource(stateID: .combinedSessionState)
        for (i, stroke) in remoteCommandV.enumerated() {
            if i > 0 { try? await Task.sleep(for: .milliseconds(30)) }
            guard let event = CGEvent(keyboardEventSource: source, virtualKey: stroke.key, keyDown: stroke.down) else { continue }
            if stroke.modifier { event.type = .flagsChanged }
            event.flags = stroke.flags
            event.setIntegerValueField(.eventSourceUserData, value: eventMarker)
            event.post(tap: .cghidEventTap)
        }
    }

    /// One key event: a key going down or up (`modifier`: a ⌘ or the like, sent as flagsChanged) with these flags.
    struct KeyStroke: Equatable {
        let key: CGKeyCode
        let down: Bool
        let flags: CGEventFlags
        var modifier = false
    }

    /// The events of `postRemoteCommandV`: left ⌘ down on its own, V down and up with the left-⌘ flags, ⌘ up.
    static let remoteCommandV: [KeyStroke] = {
        let leftCommand = CGEventFlags(rawValue: CGEventFlags.maskCommand.rawValue | 0x08 | 0x100)   // NX_DEVICELCMDKEYMASK, non-coalesced
        return [
            KeyStroke(key: 55, down: true, flags: leftCommand, modifier: true),
            KeyStroke(key: 9, down: true, flags: leftCommand),
            KeyStroke(key: 9, down: false, flags: leftCommand),
            KeyStroke(key: 55, down: false, flags: CGEventFlags(rawValue: 0x100), modifier: true),
        ]
    }()

    /// The selected text in the app in front: through Accessibility, or where the app doesn't say, by
    /// copying it (⌘C) and putting the clipboard back. Empty when nothing is selected.
    @MainActor
    static func selection() async -> String {
        if let element = focusedElement(), !isSecure(element) {
            var value: CFTypeRef?
            if AXUIElementCopyAttributeValue(element, kAXSelectedTextAttribute as CFString, &value) == .success,
               let text = value as? String {
                return text
            }
        }
        return await ClipboardSwap.general.copySelection() ?? ""
    }

    /// Where the recording bar goes (AppKit coordinates): an input box, or failing that the line with the caret
    /// (see BarAnchor.pick). Nil when the app doesn't say; `note` says what was found, for the log.
    @MainActor
    static func barAnchor() -> (rect: NSRect?, anchor: BarAnchor?, note: String) {
        guard NSWorkspace.shared.frontmostApplication?.processIdentifier != getpid() else { return (nil, nil, "Cadabra is in front") }
        guard let element = focusedElement() else { return (nil, nil, "no focused element") }
        let found = anchorParts(of: element)
        guard let anchor = BarAnchor.pick(text: found.text, field: found.field) else {
            return (nil, nil, "the focused \(role(of: element)) isn't an input box (\(found.field.map(describe) ?? "no frame"))")
        }
        guard let rect = appKitRect(anchor.rect) else { return (nil, nil, "\(anchor.source.rawValue) is off the screens") }
        return (rect, anchor, "above \(anchor.source.rawValue) at \(describe(anchor.rect))")
    }

    /// Where the bar should be now in `pid`, during a recording that put it next to `previous` (see BarAnchor.follow):
    /// what has focus, else, for an app that keeps no element focused, the window's only input box. Off the main thread.
    nonisolated static func followAnchor(pid: pid_t, previous: BarAnchor) -> BarAnchor? {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.3)
        if let element = focused(in: AXUIElementCreateSystemWide()) ?? focused(in: app) {
            let found = anchorParts(of: element)
            if let anchor = BarAnchor.follow(previous, text: found.text, field: found.field) { return anchor }
        }
        guard previous.source == .onlyInput, let rect = onlyInput(pid: pid) else { return nil }
        return BarAnchor(rect: rect, source: .onlyInput)
    }

    /// The bounds of the text at the caret (the character before it when nothing is selected) and the element's frame.
    nonisolated private static func anchorParts(of element: AXUIElement) -> (text: CGRect?, field: CGRect?) {
        var text: CGRect?
        var range: CFTypeRef?
        if AXUIElementCopyAttributeValue(element, kAXSelectedTextRangeAttribute as CFString, &range) == .success,
           let range, CFGetTypeID(range) == AXValueGetTypeID() {
            var r = CFRange()
            if AXValueGetValue(range as! AXValue, .cfRange, &r) {
                // An empty range often has no bounds: take the character before the caret.
                var probe = r.length > 0 ? r : CFRange(location: max(r.location - 1, 0), length: 1)
                if let value = AXValueCreate(.cfRange, &probe) {
                    var bounds: CFTypeRef?
                    if AXUIElementCopyParameterizedAttributeValue(element, kAXBoundsForRangeParameterizedAttribute as CFString, value, &bounds) == .success,
                       let bounds, CFGetTypeID(bounds) == AXValueGetTypeID() {
                        var b = CGRect.zero
                        if AXValueGetValue(bounds as! AXValue, .cgRect, &b) { text = b }
                    }
                }
            }
        }
        return (text, frame(of: element))
    }

    /// The only input box in the front window of `pid` (accessibility coordinates), when it has exactly one: for when the
    /// focused element isn't one. Searches the window (about 1,000 elements in the Claude app, 50 ms): off the main thread.
    nonisolated static func onlyInput(pid: pid_t) -> CGRect? {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.3)
        var window: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedWindowAttribute as CFString, &window) == .success,
              let window, CFGetTypeID(window) == AXUIElementGetTypeID() else { return nil }
        let inputRoles: Set<String> = [kAXTextAreaRole, kAXTextFieldRole, kAXComboBoxRole, "AXSearchField"]
        var inputs: [CGRect] = []
        var stack = [window as! AXUIElement]
        var looked = 0
        while let element = stack.popLast(), looked < FocusMemory<AXUIElement>.limit {
            looked += 1
            var values: CFArray?
            guard AXUIElementCopyMultipleAttributeValues(element, [kAXRoleAttribute, kAXChildrenAttribute] as CFArray, [], &values) == .success,
                  let list = values as? [Any], list.count == 2 else { continue }
            if let role = list[0] as? String, inputRoles.contains(role) {
                var settable = DarwinBoolean(false)
                if AXUIElementIsAttributeSettable(element, kAXValueAttribute as CFString, &settable) == .success, settable.boolValue,
                   let rect = frame(of: element) {
                    inputs.append(rect)
                    if inputs.count > 1 && inputs.filter(BarAnchor.isBox).count > 1 { return nil }
                }
            }
            stack.append(contentsOf: ((list[1] as? [AXUIElement]) ?? []).reversed())
        }
        return BarAnchor.onlyInput(inputs)?.rect
    }

    /// Some Chromium apps (the Codex app since its 12-23 update) build their accessibility tree only once a
    /// screen reader seems to be asking, and drop it again after a while of typing without one: until then they
    /// answer no focused element, and their window holds a few empty groups. Asking the innermost of those what it
    /// can tell (as VoiceOver does) makes them build it.
    nonisolated static func wakeAccessibility(pid: pid_t) {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.3)
        var names: CFArray?
        AXUIElementCopyAttributeNames(app, &names)
        var window: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedWindowAttribute as CFString, &window) == .success,
              let window, CFGetTypeID(window) == AXUIElementGetTypeID() else { return }
        var element = window as! AXUIElement
        for _ in 0..<32 {
            var children: CFTypeRef?
            guard AXUIElementCopyAttributeValue(element, kAXChildrenAttribute as CFString, &children) == .success,
                  let first = (children as? [AXUIElement])?.first else { break }
            element = first
        }
        AXUIElementCopyAttributeNames(element, &names)
        for attribute in [kAXRoleAttribute, kAXValueAttribute, kAXFocusedAttribute] {
            var value: CFTypeRef?
            AXUIElementCopyAttributeValue(element, attribute as CFString, &value)
        }
    }

    /// Whether the app answers which element has focus (any element).
    nonisolated static func answersFocus(pid: pid_t) -> Bool {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.3)
        var focused: CFTypeRef?
        return AXUIElementCopyAttributeValue(app, kAXFocusedUIElementAttribute as CFString, &focused) == .success
    }

    nonisolated static func frame(of element: AXUIElement) -> CGRect? {
        var position: CFTypeRef?, size: CFTypeRef?
        var p = CGPoint.zero, s = CGSize.zero
        guard AXUIElementCopyAttributeValue(element, kAXPositionAttribute as CFString, &position) == .success,
              AXUIElementCopyAttributeValue(element, kAXSizeAttribute as CFString, &size) == .success,
              let position, let size, CFGetTypeID(position) == AXValueGetTypeID(), CFGetTypeID(size) == AXValueGetTypeID(),
              AXValueGetValue(position as! AXValue, .cgPoint, &p), AXValueGetValue(size as! AXValue, .cgSize, &s) else { return nil }
        return CGRect(origin: p, size: s)
    }

    nonisolated private static func role(of element: AXUIElement) -> String {
        var role: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, kAXRoleAttribute as CFString, &role) == .success ? (role as? String ?? "element") : "element"
    }

    nonisolated static func describe(_ rect: CGRect) -> String {
        "\(Int(rect.minX)),\(Int(rect.minY)) \(Int(rect.width))x\(Int(rect.height))"
    }

    /// Accessibility counts from the top of the main screen; AppKit from the bottom. Nil when it's on no screen.
    @MainActor
    static func appKitRect(_ rect: CGRect) -> NSRect? {
        guard let main = NSScreen.screens.first else { return nil }
        let flipped = NSRect(x: rect.minX, y: main.frame.maxY - rect.maxY, width: rect.width, height: rect.height)
        return NSScreen.screens.contains { $0.frame.intersects(flipped) } ? flipped : nil
    }

    /// Whether `text` is now in the focused field: nil when the app doesn't expose its text.
    @MainActor
    static func landed(_ text: String) -> Bool? {
        guard let element = focusedElement(), let value = value(of: element) else { return nil }
        return withoutCellPadding(value).contains(text)
    }

    /// Without the NULs iTerm2 puts after each wide character ("我\0们\0" for 我们 on its screen).
    static func withoutCellPadding(_ text: String) -> String {
        text.replacingOccurrences(of: "\0", with: "")
    }

    static func value(of element: AXUIElement) -> String? {
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, kAXValueAttribute as CFString, &value) == .success else { return nil }
        return value as? String
    }

    static func focusedElement() -> AXUIElement? {
        focusedElement(systemWide: { focused(in: AXUIElementCreateSystemWide()) }, frontmost: frontmostPID) { pid in
            let app = AXUIElementCreateApplication(pid)
            AXUIElementSetMessagingTimeout(app, 0.3)
            return focused(in: app) ?? focusSearchLock.withLock { focusSearch.find(pid: pid, stillFocused: isFocused) { searchFocused(in: app) } }
        }
    }

    /// Some apps don't say which element has focus even when asked themselves, though the element says it is
    /// focused: the Codex app since its 12-17 update answers "no value" while its input box has the focus. Their
    /// front window is searched for it then (about 1,000 elements in Codex, 25-50 ms), and the element found is
    /// kept while it stays focused.
    nonisolated(unsafe) static var focusSearch = FocusMemory<AXUIElement>()
    private static let focusSearchLock = NSLock()

    static func isFocused(_ element: AXUIElement) -> Bool {
        var value: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, kAXFocusedAttribute as CFString, &value) == .success && (value as? Bool) == true
    }

    static func searchFocused(in app: AXUIElement) -> AXUIElement? {
        var window: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedWindowAttribute as CFString, &window) == .success,
              let window, CFGetTypeID(window) == AXUIElementGetTypeID() else { return nil }
        return FocusMemory.search(from: window as! AXUIElement, limit: FocusMemory<AXUIElement>.limit) { element in
            var values: CFArray?
            guard AXUIElementCopyMultipleAttributeValues(element, [kAXFocusedAttribute, kAXChildrenAttribute] as CFArray,
                                                         [], &values) == .success,
                  let list = values as? [Any], list.count == 2 else { return (false, []) }
            return ((list[0] as? Bool) == true, (list[1] as? [AXUIElement]) ?? [])
        }
    }

    /// The focused element as the system says, or else as the app in front says: some apps (the Codex app since
    /// its 12-12 update) answer only when asked themselves; through the system-wide element even the focused
    /// application comes back "cannot complete", at once.
    static func focusedElement(systemWide: () -> AXUIElement?, frontmost: () -> pid_t?,
                               app: (pid_t) -> AXUIElement?) -> AXUIElement? {
        systemWide() ?? frontmost().flatMap(app)
    }

    static func focused(in element: AXUIElement) -> AXUIElement? {
        var focused: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, kAXFocusedUIElementAttribute as CFString, &focused) == .success,
              let focused, CFGetTypeID(focused) == AXUIElementGetTypeID() else { return nil }
        return (focused as! AXUIElement)
    }

    /// The app in front, if it isn't Cadabra.
    static func frontmostPID() -> pid_t? {
        guard let pid = NSWorkspace.shared.frontmostApplication?.processIdentifier, pid != getpid() else { return nil }
        return pid
    }

    /// The text right before the caret in the focused field (at most `limit` UTF-16 units of it), and whether
    /// something is selected instead of a plain caret. Nil text when the app doesn't say where its caret is.
    @MainActor
    static func beforeCaret(limit: Int) -> (text: String?, selected: Bool) {
        guard let element = focusedElement(), let caret = selectedRange(of: element), caret.location >= 0 else { return (nil, false) }
        let start = max(0, caret.location - limit)
        if caret.location == start { return ("", caret.length > 0) }
        return (string(in: element, CFRange(location: start, length: caret.location - start)), caret.length > 0)
    }

    static func selectedRange(of element: AXUIElement) -> CFRange? {
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, kAXSelectedTextRangeAttribute as CFString, &value) == .success,
              let value, CFGetTypeID(value) == AXValueGetTypeID() else { return nil }
        var range = CFRange()
        return AXValueGetValue(value as! AXValue, .cfRange, &range) ? range : nil
    }

    /// The field's text in `range` (UTF-16): asked for just that part where the app can, else cut from the whole.
    static func string(in element: AXUIElement, _ range: CFRange) -> String? {
        var wanted = range
        var value: CFTypeRef?
        if let axRange = AXValueCreate(.cfRange, &wanted),
           AXUIElementCopyParameterizedAttributeValue(element, kAXStringForRangeParameterizedAttribute as CFString,
                                                      axRange, &value) == .success,
           let text = value as? String {
            return text
        }
        guard let whole = self.value(of: element) else { return nil }
        let utf16 = whole.utf16
        guard range.location >= 0, range.length >= 0, range.location + range.length <= utf16.count else { return nil }
        let start = utf16.index(utf16.startIndex, offsetBy: range.location)
        return String(utf16[start..<utf16.index(start, offsetBy: range.length)])
    }

    /// Electron apps (Slack, VS Code, Claude...) only build their accessibility tree when asked.
    static func exposeAccessibility(of pid: pid_t) {
        AXUIElementSetAttributeValue(AXUIElementCreateApplication(pid), "AXManualAccessibility" as CFString, kCFBooleanTrue)
    }

    static func isSecure(_ element: AXUIElement) -> Bool {
        var subrole: CFTypeRef?
        AXUIElementCopyAttributeValue(element, kAXSubroleAttribute as CFString, &subrole)
        return (subrole as? String) == (kAXSecureTextFieldSubrole as String)
    }

    @MainActor
    static func copy(_ text: String) {
        ClipboardSwap.general.put(text, restoreAfter: nil)
    }

    private static func postCommandV() { postCommand(9) }

    /// Backspace `count` times, with no modifier (⌥⌫ would take a whole word), marked as ours.
    static func postBackspaces(_ count: Int) {
        guard count > 0 else { return }
        let source = CGEventSource(stateID: .combinedSessionState)
        for _ in 0..<count {
            for down in [true, false] {
                guard let event = CGEvent(keyboardEventSource: source, virtualKey: 51, keyDown: down) else { continue }
                event.flags = CGEventFlags(rawValue: 0)
                event.setIntegerValueField(.eventSourceUserData, value: eventMarker)
                event.post(tap: .cghidEventTap)
            }
        }
    }

    /// ⌘ + a key, marked as ours. 9 is V, 8 is C.
    static func postCommand(_ key: CGKeyCode) {
        let source = CGEventSource(stateID: .combinedSessionState)
        for down in [true, false] {
            guard let event = CGEvent(keyboardEventSource: source, virtualKey: key, keyDown: down) else { continue }
            event.flags = .maskCommand   // explicit, so a still-held dictation key doesn't turn this into ⌥⌘V
            event.setIntegerValueField(.eventSourceUserData, value: eventMarker)
            event.post(tap: .cghidEventTap)
        }
    }
}

/// Puts dictated text on the clipboard for a paste and, if asked, the user's own clipboard back after it.
@MainActor
final class ClipboardSwap {
    static let general = ClipboardSwap(.general)

    private let pasteboard: NSPasteboard
    /// The user's clipboard while putting it back is pending. A second paste in that time keeps this
    /// one rather than saving the first dictation as the user's.
    private var saved: [NSPasteboardItem]?
    /// The clipboard's change count right after our last write.
    private var ours = 0
    private var generation = 0

    init(_ pasteboard: NSPasteboard) {
        self.pasteboard = pasteboard
    }

    /// Settles a pending restore early: `restore` puts the user's clipboard back now (the text arrived);
    /// otherwise the dictation stays on the clipboard for ⌘V (it didn't).
    func settle(restore: Bool) {
        guard let saved else { return }
        generation += 1
        self.saved = nil
        guard restore, pasteboard.changeCount == ours else { return }
        pasteboard.prepareForNewContents(with: .currentHostOnly)
        if !saved.isEmpty { pasteboard.writeObjects(saved) }
    }

    /// `thisMacOnly`: Universal Clipboard doesn't hand it to the user's iPhone or other Macs (it's ours, for a moment).
    func put(_ text: String, restoreAfter delay: TimeInterval?, thisMacOnly: Bool = true) {
        generation += 1
        if delay == nil {
            saved = nil
        } else if saved == nil || pasteboard.changeCount != ours {
            saved = snapshot()
        }
        // Like clearContents(), but (thisMacOnly) what comes next stays on this Mac: Universal Clipboard does not
        // hand it to the user's iPhone or other Macs.
        pasteboard.prepareForNewContents(with: thisMacOnly ? .currentHostOnly : [])
        pasteboard.setString(text, forType: .string)
        if delay != nil {
            // Clipboard managers skip transient items, so the dictated text doesn't pile up there.
            pasteboard.setData(Data(), forType: NSPasteboard.PasteboardType("org.nspasteboard.TransientType"))
        }
        ours = pasteboard.changeCount
        guard let delay else { return }
        let this = generation
        DispatchQueue.main.asyncAfter(deadline: .now() + delay) { [self] in
            guard this == generation, let saved else { return }   // a later paste puts it back
            self.saved = nil
            guard pasteboard.changeCount == ours else { return }   // the user copied something meanwhile
            pasteboard.prepareForNewContents(with: .currentHostOnly)
            if !saved.isEmpty { pasteboard.writeObjects(saved) }
        }
    }

    /// Copies the selection in the app in front with ⌘C and puts the clipboard back. Nil when nothing
    /// was copied (no selection, or an app that doesn't copy).
    func copySelection() async -> String? {
        let saved = snapshot(), before = pasteboard.changeCount
        generation += 1   // a pending restore would put back something older
        TextInjector.postCommand(8)
        for _ in 0..<15 where pasteboard.changeCount == before {
            try? await Task.sleep(for: .milliseconds(20))
        }
        guard pasteboard.changeCount != before else { return nil }
        let text = pasteboard.string(forType: .string)
        pasteboard.prepareForNewContents(with: .currentHostOnly)
        if !saved.isEmpty { pasteboard.writeObjects(saved) }
        return text
    }

    private func snapshot() -> [NSPasteboardItem] {
        (pasteboard.pasteboardItems ?? []).map { item in
            let copy = NSPasteboardItem()
            for type in item.types {
                if let data = item.data(forType: type) { copy.setData(data, forType: type) }
            }
            return copy
        }
    }
}
