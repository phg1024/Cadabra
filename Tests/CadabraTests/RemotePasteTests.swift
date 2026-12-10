import AppKit
import Testing
@testable import Cadabra

/// Dictating into another computer's screen (Screen Sharing, Apple Remote Desktop and the like).
@MainActor
struct RemotePasteTests {
    @Test func knowsTheRemoteViewers() {
        #expect(TextInjector.isRemoteViewer("com.apple.ScreenSharing"))
        #expect(TextInjector.isRemoteViewer("com.apple.RemoteDesktop"))
        #expect(TextInjector.isRemoteViewer("com.microsoft.rdc.macos"))
        #expect(!TextInjector.isRemoteViewer("com.apple.TextEdit"))
        #expect(!TextInjector.isRemoteViewer(nil))
    }

    /// The viewers forward only a ⌘V that looks like a keyboard's: the left ⌘ down on its own (flagsChanged), the
    /// V carrying the ⌘ flag and the left-⌘ device bit, then ⌘ up with no ⌘ flag left.
    @Test func commandVLooksLikeAKeyboards() {
        let strokes = TextInjector.remoteCommandV
        #expect(strokes.map(\.key) == [55, 9, 9, 55])
        #expect(strokes.map(\.down) == [true, true, false, false])
        #expect(strokes.map(\.modifier) == [true, false, false, true])
        let leftCommandBit: UInt64 = 0x08
        for stroke in strokes.prefix(3) {
            #expect(stroke.flags.contains(.maskCommand))
            #expect(stroke.flags.rawValue & leftCommandBit != 0)
        }
        #expect(!strokes[3].flags.contains(.maskCommand))
    }

    @Test func noLiveTypingIntoAnotherComputersScreen() {
        let local = TextInjector.Target(pid: 1, element: nil)
        let remote = TextInjector.Target(pid: 1, element: nil, remote: true)
        func wants(_ target: TextInjector.Target?, mode: DictationMode = .dictate, livePreview: LivePreview = .field,
                   autoPaste: Bool = true, trusted: Bool = true) -> Bool {
            AppModel.wantsLiveTyping(livePreview: livePreview, autoPaste: autoPaste, mode: mode, target: target, trusted: trusted)
        }
        #expect(wants(local))
        #expect(!wants(remote))
        #expect(!wants(nil))
        #expect(!wants(local, mode: .rewrite))
        #expect(!wants(local, livePreview: .bar))
        #expect(!wants(local, autoPaste: false))
        #expect(!wants(local, trusted: false))
    }

    /// A terminal is a screen the shell or tmux redraws (iTerm2 even pads each wide character with a NUL), so the
    /// draft can't be found before the caret again: the words show in the bar and go in once, at the end.
    @Test func noLiveTypingIntoATerminal() {
        #expect(TextInjector.isTerminal("com.googlecode.iterm2"))
        #expect(TextInjector.isTerminal("com.apple.Terminal"))
        #expect(!TextInjector.isTerminal("com.apple.TextEdit"))
        #expect(!TextInjector.isTerminal(nil))
        let terminal = TextInjector.Target(pid: 1, element: nil, terminal: true)
        #expect(!AppModel.wantsLiveTyping(livePreview: .field, autoPaste: true, mode: .dictate, target: terminal, trusted: true))
    }

    @Test func aTerminalsCellPaddingIsNotText() {
        #expect(TextInjector.withoutCellPadding("$ 我\0们\0 ok") == "$ 我们 ok")
    }

    /// For a remote viewer the text stays on the clipboard (the other computer pastes from its own, and nothing here
    /// can tell whether it arrived), and it may leave this Mac.
    @Test func theTextStaysOnTheClipboard() async {
        let pasteboard = NSPasteboard(name: NSPasteboard.Name("CadabraTests-\(UUID().uuidString)"))
        pasteboard.clearContents()
        pasteboard.setString("the user's own", forType: .string)
        let swap = ClipboardSwap(pasteboard)
        swap.put("dictated", restoreAfter: nil, thisMacOnly: false)
        try? await Task.sleep(for: .seconds(0.2))
        swap.settle(restore: true)
        #expect(pasteboard.string(forType: .string) == "dictated")
    }
}
