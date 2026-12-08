import CoreGraphics
import Foundation
import Testing
@testable import Cadabra

struct RepeatedEndingTests {
    @Test func dropsARepeatedEnding() {
        #expect(RepeatedEnding.fix("this is pendingending") == "this is pending")
        #expect(RepeatedEnding.fix("an objectject here") == "an object here")
        #expect(RepeatedEnding.fix("visualualization") == "visualization")
        #expect(RepeatedEnding.fix("mususe home link里面") == "muse home link里面")   // the model hears "mus" + "use"
    }

    @Test func leavesRealWordsAndNamesAlone() {
        #expect(RepeatedEnding.fix("singing and dancing") == "singing and dancing")
        #expect(RepeatedEnding.fix("Mississippi") == "Mississippi")
        #expect(RepeatedEnding.fix("用ender打印") == "用ender打印")
    }
}

struct HotkeyTests {
    let rightOption = CGEventFlags(rawValue: CGEventFlags.maskAlternate.rawValue | 0x40)
    let leftOption = CGEventFlags(rawValue: CGEventFlags.maskAlternate.rawValue | 0x20)

    @Test func tellsTheSidesApart() {
        #expect(Hotkey.rightOption.isHeld(in: rightOption))
        #expect(!Hotkey.rightOption.isHeld(in: leftOption))
        #expect(Hotkey.leftOption.isHeld(in: leftOption))
        #expect(!Hotkey.rightCommand.isHeld(in: rightOption))
    }

    @Test func keyboardsWithoutSidesCountEitherKey() {
        #expect(Hotkey.rightOption.isHeld(in: .maskAlternate))
        #expect(Hotkey.leftOption.isHeld(in: .maskAlternate))
        #expect(!Hotkey.rightOption.isHeld(in: []))
    }

    @Test func fn() {
        #expect(Hotkey.fn.isHeld(in: .maskSecondaryFn))
        #expect(!Hotkey.fn.isHeld(in: rightOption))
    }

    @Test func keyCodesRoundTrip() {
        for key in Hotkey.allCases { #expect(Hotkey(keyCode: key.keyCode) == key) }
        #expect(Hotkey(keyCode: 0) == nil)
    }
}

struct AudioFileTests {
    @Test func wavHeader() {
        let data = AudioFile.wav([0, 0.5, -0.5, 2])
        #expect(data.count == 44 + 4 * 2)
        #expect(String(decoding: data[0..<4], as: UTF8.self) == "RIFF")
        #expect(String(decoding: data[8..<16], as: UTF8.self) == "WAVEfmt ")
        func u32(_ at: Int) -> UInt32 { data[at..<at + 4].enumerated().reduce(0) { $0 | UInt32($1.element) << (8 * $1.offset) } }
        func i16(_ at: Int) -> Int16 { Int16(bitPattern: UInt16(data[at]) | UInt16(data[at + 1]) << 8) }
        #expect(u32(4) == 36 + 8)
        #expect(u32(24) == 16000)
        #expect(u32(40) == 8)
        #expect([i16(44), i16(46), i16(48), i16(50)] == [0, 16383, -16383, Int16.max])   // 2 is clipped
    }

    @Test func wavReadsBack() throws {
        let samples = (0..<16000).map { Float(sin(Double($0) * 2 * .pi * 440 / 16000)) * 0.5 }
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("\(UUID().uuidString).wav")
        defer { try? FileManager.default.removeItem(at: url) }
        try AudioFile.wav(samples).write(to: url)
        let back = try AudioFile.load16kMono(url)
        #expect(back.count == samples.count)
        #expect(zip(samples, back).allSatisfy { abs($0 - $1) < 1e-3 })
    }
}

struct HotkeyMonitorTests {
    func key(_ code: CGKeyCode, flags: CGEventFlags = []) -> CGEvent {
        let event = CGEvent(keyboardEventSource: nil, virtualKey: code, keyDown: true)!
        event.flags = flags
        return event
    }

    @Test func escThatCancelsGoesNoFurther() {
        let monitor = HotkeyMonitor(hotkey: .rightOption)
        monitor.onEscape = { true }
        #expect(monitor.handle(.keyDown, key(53)))
        monitor.onEscape = { false }   // nothing to cancel: the app in front gets it
        #expect(!monitor.handle(.keyDown, key(53)))
        #expect(!monitor.handle(.keyDown, key(0)))
    }

    @Test func holdingAndReleasingTheHotkey() {
        let monitor = HotkeyMonitor(hotkey: .rightOption)
        var calls: [String] = []
        monitor.onDown = { calls.append("down") }
        monitor.onUp = { calls.append("up") }
        monitor.onChord = { calls.append("chord") }
        let held = CGEventFlags(rawValue: CGEventFlags.maskAlternate.rawValue | 0x40)
        #expect(!monitor.handle(.flagsChanged, key(61, flags: held)))
        #expect(!monitor.handle(.keyDown, key(0, flags: held)))   // ⌥A: a shortcut, not dictation
        #expect(!monitor.handle(.flagsChanged, key(61)))
        #expect(calls == ["down", "chord", "up"])
    }

    @Test func theRewriteKeyIsASecondHotkey() {
        let monitor = HotkeyMonitor(hotkey: .rightOption)
        monitor.editHotkey = .rightCommand
        var calls: [String] = []
        monitor.onDown = { calls.append("down") }
        monitor.onEditDown = { calls.append("edit down") }
        monitor.onEditUp = { calls.append("edit up") }
        monitor.onChord = { calls.append("chord") }
        let held = CGEventFlags(rawValue: CGEventFlags.maskCommand.rawValue | 0x10)   // right ⌘
        _ = monitor.handle(.flagsChanged, key(54, flags: held))
        _ = monitor.handle(.keyDown, key(8, flags: held))   // ⌘C: a shortcut
        _ = monitor.handle(.flagsChanged, key(54))
        #expect(calls == ["edit down", "chord", "edit up"])
        monitor.editHotkey = nil
        _ = monitor.handle(.flagsChanged, key(54, flags: held))
        #expect(calls.count == 3)
    }

    @Test func theAgentKeyIsAThirdHotkey() {
        let monitor = HotkeyMonitor(hotkey: .rightOption)
        monitor.editHotkey = .rightCommand
        monitor.agentHotkey = .rightControl
        var calls: [String] = []
        monitor.onAgentDown = { calls.append("agent down") }
        monitor.onAgentUp = { calls.append("agent up") }
        monitor.onEditDown = { calls.append("edit down") }
        let held = CGEventFlags(rawValue: CGEventFlags.maskControl.rawValue | 0x2000)   // right ⌃
        _ = monitor.handle(.flagsChanged, key(62, flags: held))
        _ = monitor.handle(.flagsChanged, key(62))
        #expect(calls == ["agent down", "agent up"])
    }

    @Test func afterTheTapWasSwitchedOffTheNextPressGetsThrough() {
        let monitor = HotkeyMonitor(hotkey: .rightOption)
        var calls: [String] = []
        monitor.onDown = { calls.append("down") }
        monitor.onUp = { calls.append("up") }
        let held = CGEventFlags(rawValue: CGEventFlags.maskAlternate.rawValue | 0x40)
        _ = monitor.handle(.flagsChanged, key(61, flags: held))
        _ = monitor.handle(.tapDisabledByTimeout, key(0))   // the release is lost while it's off
        _ = monitor.handle(.flagsChanged, key(61, flags: held))   // pressed again
        #expect(calls == ["down", "down"])
    }

    @Test func ourOwnPasteIsIgnored() {
        let monitor = HotkeyMonitor(hotkey: .rightOption)
        var chords = 0
        monitor.onChord = { chords += 1 }
        let held = CGEventFlags(rawValue: CGEventFlags.maskAlternate.rawValue | 0x40)
        _ = monitor.handle(.flagsChanged, key(61, flags: held))
        let paste = key(9, flags: .maskCommand)
        paste.setIntegerValueField(.eventSourceUserData, value: TextInjector.eventMarker)
        _ = monitor.handle(.keyDown, paste)
        #expect(chords == 0)
    }
}

@MainActor
struct HUDPlacementTests {
    let screen = NSRect(x: 0, y: 0, width: 1512, height: 944)

    @Test func justAboveTheText() {
        let caret = NSRect(x: 700, y: 400, width: 2, height: 18)
        let origin = HUDController.origin(near: caret, in: screen)
        #expect(origin.y + 14 == caret.maxY + 8)   // the bar's bottom edge, 8 pt above the line
        #expect(abs(origin.x + HUDController.size.width / 2 - caret.midX) < 1)
    }

    @Test func belowWhenTheScreenEndsFirst() {
        let caret = NSRect(x: 700, y: 920, width: 2, height: 18)
        let origin = HUDController.origin(near: caret, in: screen)
        #expect(origin.y + 14 + 46 == caret.minY - 8)   // the bar's top edge, 8 pt below
    }

    @Test func keptOnTheScreen() {
        let caret = NSRect(x: 5, y: 400, width: 2, height: 18)
        #expect(HUDController.origin(near: caret, in: screen).x == 0)
        let right = NSRect(x: 1500, y: 400, width: 2, height: 18)
        #expect(HUDController.origin(near: right, in: screen).x == screen.maxX - HUDController.size.width)
    }
}

struct LiveTypingTests {
    @Test func fieldTextCountsAsTheSameDespiteSpacesAndLineEnds() {
        #expect(TextInjector.sameText("hello\u{00A0}", "hello "))
        #expect(TextInjector.sameText("a\r\nb", "a\nb"))
        #expect(TextInjector.sameText("a\rb", "a\nb"))
        #expect(!TextInjector.sameText("今天天气", "今天天气很好"))
        #expect(!TextInjector.sameText("abc", "abd"))
    }

    @Test func onlyTheChangedEndIsRetyped() {
        #expect(LiveTyper.shared("今天天气不错", "今天天气很好") == 4)
        #expect(LiveTyper.shared("", "abc") == 0)
        #expect(LiveTyper.shared("abc", "abc") == 3)
    }
}
