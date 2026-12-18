import Foundation
import Testing
@testable import Cadabra

/// The Codex app (since its 12-17 update) answers "no value" when asked for its focused element, even while its
/// input box has the focus; the bar then sat at its default place. Its window is searched for the element instead.
struct FocusMemoryTests {
    /// A tree: each node's children, and which node is focused.
    struct Tree {
        var children: [Int: [Int]]
        var focused: Int?
        func look(_ node: Int) -> (focused: Bool, children: [Int]) { (node == focused, children[node] ?? []) }
    }
    // 0 ─ 1 ─ 3
    //   │   └ 4
    //   └ 2 ─ 5
    static let tree = Tree(children: [0: [1, 2], 1: [3, 4], 2: [5]], focused: 5)

    @Test func theSearchFindsTheFocusedNode() {
        var order: [Int] = []
        let found = FocusMemory<Int>.search(from: 0, limit: 100) { order.append($0); return Self.tree.look($0) }
        #expect(found == 5)
        #expect(order == [0, 1, 3, 4, 2, 5])   // depth first, in order
    }

    @Test func theSearchStopsAtItsLimit() {
        #expect(FocusMemory<Int>.search(from: 0, limit: 5) { Self.tree.look($0) } == nil)
        #expect(FocusMemory<Int>.search(from: 0, limit: 6) { Self.tree.look($0) } == 5)
        var none = Self.tree; none.focused = nil
        #expect(FocusMemory<Int>.search(from: 0, limit: 100) { none.look($0) } == nil)
    }

    @Test func aFoundElementIsKeptWhileItStaysFocused() {
        var memory = FocusMemory<Int>()
        var searches = 0
        var focused = 5
        let search = { () -> Int? in searches += 1; return focused }
        #expect(memory.find(pid: 7, stillFocused: { $0 == focused }, search: search) == 5)
        #expect(memory.find(pid: 7, stillFocused: { $0 == focused }, search: search) == 5)
        #expect(searches == 1)
        focused = 4   // the user clicked elsewhere in the app
        #expect(memory.find(pid: 7, stillFocused: { $0 == focused }, search: search) == 4)
        #expect(searches == 2)
        // another app is searched on its own
        #expect(memory.find(pid: 8, stillFocused: { $0 == focused }, search: search) == 4)
        #expect(searches == 3)
    }

    @Test func afterAMissTheNextSearchWaits() {
        var memory = FocusMemory<Int>()
        var searches = 0
        var answer: Int? = nil
        let start = Date()
        let search = { () -> Int? in searches += 1; return answer }
        #expect(memory.find(pid: 7, now: start, stillFocused: { _ in true }, search: search) == nil)
        #expect(memory.find(pid: 7, now: start.addingTimeInterval(0.5), stillFocused: { _ in true }, search: search) == nil)
        #expect(searches == 1)
        answer = 3
        #expect(memory.find(pid: 7, now: start.addingTimeInterval(1.1), stillFocused: { _ in true }, search: search) == 3)
        #expect(searches == 2)
        // a miss in one app doesn't hold back another
        answer = nil
        #expect(memory.find(pid: 9, now: start.addingTimeInterval(1.2), stillFocused: { _ in false }, search: search) == nil)
        answer = 2
        #expect(memory.find(pid: 7, now: start.addingTimeInterval(1.3), stillFocused: { _ in false }, search: search) == 2)
    }
}

/// When live typing stops, the log says why (it stopped on 51 of 57 dictations in the Codex app once, and on the
/// first dictation of a Windows test run, with nothing in the log to tell the causes apart).
struct LiveStopReasonTests {
    @Test func eachReadingOfTheFieldSaysWhy() {
        #expect(Dictations.Field(focus: .moved, before: nil, selected: false).whyLiveStops == "the focus moved")
        #expect(Dictations.Field(focus: .secure, before: nil, selected: false).whyLiveStops == "a password field has the focus")
        #expect(Dictations.Field(focus: .same, before: nil, selected: false).whyLiveStops == "the field doesn't say where its caret is")
        #expect(Dictations.Field(focus: .same, before: "abc", selected: false).whyLiveStops == "the field didn't show the typed words in time")
    }
}
