import ApplicationServices
import Testing
@testable import Cadabra

/// Finding the field the text goes to. The Codex app (since its 12-12 update) says nothing through the system-wide
/// element, but answers when asked itself: then the bar wasn't placed by the field, and nothing could read it.
struct FocusedElementTests {
    let field = AXUIElementCreateApplication(1)
    let other = AXUIElementCreateApplication(2)

    @Test func theSystemsAnswerFirst() {
        var asked = false
        let found = TextInjector.focusedElement(systemWide: { field }, frontmost: { 42 }) { _ in asked = true; return other }
        #expect(found.map { CFEqual($0, field) } == true)
        #expect(!asked)
    }

    @Test func elseTheAppInFrontIsAsked() {
        var askedPID: pid_t?
        let found = TextInjector.focusedElement(systemWide: { nil }, frontmost: { 42 }) { askedPID = $0; return field }
        #expect(found.map { CFEqual($0, field) } == true)
        #expect(askedPID == 42)
    }

    @Test func nothingWhenNeitherSays() {
        #expect(TextInjector.focusedElement(systemWide: { nil }, frontmost: { 42 }) { _ in nil } == nil)
        #expect(TextInjector.focusedElement(systemWide: { nil }, frontmost: { nil }) { _ in field } == nil)
    }
}
