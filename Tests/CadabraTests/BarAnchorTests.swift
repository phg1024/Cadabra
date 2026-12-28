import CoreGraphics
import Foundation
import Testing
@testable import Cadabra

@Suite struct BarAnchorTests {
    let composer = CGRect(x: 1138, y: 1620, width: 716, height: 21)

    @Test func theTextAtTheCaretWinsWhenItIsInTheField() {
        let char = CGRect(x: 1400, y: 1622, width: 9, height: 17)
        #expect(BarAnchor.pick(text: char, field: composer) == BarAnchor(rect: char, source: .text))
    }

    @Test func chromiumsEmptyBoundsFallBackToTheField() {
        // The Claude app's input box answers this for the character before the caret.
        let nothing = CGRect(x: 0, y: 1692, width: 0, height: 0)
        #expect(BarAnchor.pick(text: nothing, field: composer) == BarAnchor(rect: composer, source: .field))
    }

    @Test func textFarFromItsFieldIsNotBelieved() {
        let elsewhere = CGRect(x: 0, y: 1675, width: 0, height: 17)
        #expect(BarAnchor.pick(text: elsewhere, field: composer)?.source == .field)
    }

    @Test func textTallerThanALineIsNotTheCaret() {
        let paragraph = CGRect(x: 1138, y: 1500, width: 716, height: 140)
        let editor = CGRect(x: 1138, y: 1400, width: 716, height: 230)
        #expect(BarAnchor.pick(text: paragraph, field: editor) == BarAnchor(rect: editor, source: .field))
    }

    @Test func aWholePageIsNotAnInputBox() {
        // Focus on the conversation after a click there: the whole page, and no caret.
        let page = CGRect(x: 267, y: 45, width: 1394, height: 1563)
        #expect(BarAnchor.pick(text: nil, field: page) == nil)
        #expect(BarAnchor.pick(text: nil, field: nil) == nil)
    }

    @Test func textWithoutAFieldIsTaken() {
        let char = CGRect(x: 300, y: 400, width: 9, height: 17)
        #expect(BarAnchor.pick(text: char, field: nil) == BarAnchor(rect: char, source: .text))
    }

    @Test func theOnlyInputBoxInTheWindowIsTaken() {
        #expect(BarAnchor.onlyInput([composer]) == BarAnchor(rect: composer, source: .onlyInput))
        // A document-sized text area and a hidden (empty) one don't count as input boxes.
        let document = CGRect(x: 0, y: 0, width: 900, height: 1200)
        #expect(BarAnchor.onlyInput([document, .zero, composer]) == BarAnchor(rect: composer, source: .onlyInput))
    }

    @Test func withSeveralInputBoxesNoneIsGuessed() {
        let search = CGRect(x: 100, y: 60, width: 300, height: 24)
        #expect(BarAnchor.onlyInput([search, composer]) == nil)
        #expect(BarAnchor.onlyInput([]) == nil)
    }

    /// A clock that moves only when paused.
    final class Clock {
        var time = Date(timeIntervalSince1970: 0)
        func pause(_ seconds: TimeInterval) { time += seconds }
    }

    @Test func anAppThatAnswersIsNotWoken() {
        var woken = false
        #expect(BarAnchor.wake(within: 1.5, answers: { true }, wake: { woken = true }) == nil)
        #expect(!woken)
    }

    @Test func aSleepingAppIsWokenAndWaitedFor() {
        // The Codex app builds its accessibility tree a while after it's asked.
        let clock = Clock()
        var wokenAt: Date?
        let took = BarAnchor.wake(within: 1.5, answers: { wokenAt.map { clock.time.timeIntervalSince($0) >= 0.3 } ?? false },
                                  wake: { wokenAt = clock.time }, now: { clock.time }, pause: clock.pause)
        #expect(wokenAt != nil)
        #expect(took.map { $0 >= 0.3 && $0 < 0.36 } == true)   // found on the next look
    }

    @Test func anAppThatNeverWakesIsGivenUpOn() {
        let clock = Clock()
        var asked = 0
        let took = BarAnchor.wake(within: 1.5, answers: { asked += 1; return false }, wake: {},
                                  now: { clock.time }, pause: clock.pause)
        #expect(took == -1)
        #expect(clock.time.timeIntervalSince1970 >= 1.5 && clock.time.timeIntervalSince1970 < 1.6)
        #expect(asked > 20)
    }
}
