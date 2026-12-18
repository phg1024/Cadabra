import Foundation

/// The focused element of an app that won't say which it is, found by searching its window (`TextInjector`),
/// and kept: while it says it is still focused it is the answer, without another search. Where a search finds
/// nothing, the next one waits `retryAfter`, so the recording bar's frequent looks don't each pay for one.
struct FocusMemory<Node> {
    /// At most this many elements are looked at in one search (Codex's window has about 1,000).
    static var limit: Int { 3000 }
    static var retryAfter: TimeInterval { 1 }

    private var found: (pid: pid_t, node: Node)?
    private var missed: (pid: pid_t, at: Date)?

    mutating func find(pid: pid_t, now: Date = Date(), stillFocused: (Node) -> Bool, search: () -> Node?) -> Node? {
        if let found, found.pid == pid, stillFocused(found.node) { return found.node }
        found = nil
        if let missed, missed.pid == pid, now.timeIntervalSince(missed.at) < Self.retryAfter { return nil }
        guard let node = search() else {
            missed = (pid, now)
            return nil
        }
        missed = nil
        found = (pid, node)
        return node
    }

    /// The first node, depth first, that says it is focused; `look` gives whether a node is and its children.
    static func search(from root: Node, limit: Int, look: (Node) -> (focused: Bool, children: [Node])) -> Node? {
        var stack = [root]
        var looked = 0
        while let node = stack.popLast(), looked < limit {
            looked += 1
            let (focused, children) = look(node)
            if focused { return node }
            stack.append(contentsOf: children.reversed())
        }
        return nil
    }
}
