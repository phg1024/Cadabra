import CoreGraphics
import Foundation

/// What the recording bar is put next to (in accessibility coordinates, from the top of the main screen), and
/// where that came from, for the log. Found by `TextInjector.barAnchor()` when a recording starts.
struct BarAnchor: Equatable {
    enum Source: String {
        case text = "the text at the caret"
        case field = "the focused field"
        case onlyInput = "the window's only input box"
    }

    var rect: CGRect
    var source: Source

    /// A field taller than this is a document or a whole page, not an input box: the bar doesn't go above all of it.
    static let tallestField: CGFloat = 400
    /// An input box the bar is already above stays its anchor while it grows up to this: chat boxes grow with
    /// what's typed (upwards, from the bottom of the window), and the bar keeps moving up with their top.
    static let tallestGrownField: CGFloat = 900
    /// Text taller than this isn't a line at the caret.
    static let tallestLine: CGFloat = 80
    /// Text this far outside its field is somewhere else: Chromium apps answer (0, bottom of the screen) for some.
    static let nearField: CGFloat = 40

    /// The field when it's input-box sized: the bar goes above all of it, so it doesn't cover lines already typed
    /// in it. Else the line at the caret, in a field too big to be an input box (a document) or with no frame.
    static func pick(text: CGRect?, field: CGRect?) -> BarAnchor? {
        if let field, isBox(field) { return BarAnchor(rect: field, source: .field) }
        if let text, text.width >= 0, text.height > 0, text.height <= tallestLine,
           field.map({ $0.insetBy(dx: -nearField, dy: -nearField).contains(CGPoint(x: text.midX, y: text.midY)) }) ?? true {
            return BarAnchor(rect: text, source: .text)
        }
        return nil
    }

    /// Where the bar goes now, during a recording that put it next to `previous`: an input box it was above stays
    /// its anchor while it grows (up to `tallestGrownField`), so the bar doesn't drop onto the caret line in it.
    static func follow(_ previous: BarAnchor, text: CGRect?, field: CGRect?) -> BarAnchor? {
        if previous.source != .text, let field, field.width > 0, field.height > 0, field.height <= tallestGrownField {
            return BarAnchor(rect: field, source: previous.source)
        }
        return pick(text: text, field: field)
    }

    /// Whether the bar, at `current`, should go to `wanted` (panel origins): any move up or down (the box grew, or
    /// the caret went to another line), but along the line only a big one, so it doesn't slide along with each word.
    static func shouldMove(from current: CGPoint, to wanted: CGPoint) -> Bool {
        abs(wanted.y - current.y) >= 1 || abs(wanted.x - current.x) > 80
    }

    /// The input box, when a window has just one: where an app that keeps no element focused while you read
    /// (the Claude app, after a click in the conversation) still puts what's typed. With several, none is guessed.
    static func onlyInput(_ inputs: [CGRect]) -> BarAnchor? {
        let boxes = inputs.filter(isBox)
        return boxes.count == 1 ? BarAnchor(rect: boxes[0], source: .onlyInput) : nil
    }

    static func isBox(_ rect: CGRect) -> Bool {
        rect.width > 0 && rect.height > 0 && rect.height <= tallestField
    }

    /// For an app that answers no focused element: wakes it, then asks every `every` seconds until it answers or
    /// `within` seconds have gone. Nil when it answered from the start, the time it took, or -1 when it didn't.
    static func wake(within: TimeInterval, every: TimeInterval = 0.05, answers: () -> Bool, wake: () -> Void,
                     now: () -> Date = Date.init, pause: (TimeInterval) -> Void = { Thread.sleep(forTimeInterval: $0) }) -> TimeInterval? {
        if answers() { return nil }
        let began = now()
        wake()
        while now().timeIntervalSince(began) < within {
            if answers() { return now().timeIntervalSince(began) }
            pause(every)
        }
        return -1
    }
}
