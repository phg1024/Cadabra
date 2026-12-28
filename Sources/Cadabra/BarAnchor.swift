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
    static let tallestField: CGFloat = 240
    /// Text taller than this isn't a line at the caret.
    static let tallestLine: CGFloat = 80
    /// Text this far outside its field is somewhere else: Chromium apps answer (0, bottom of the screen) for some.
    static let nearField: CGFloat = 40

    /// The text at the caret when it's a line in (or by) the field, else the field when it's input-box sized.
    static func pick(text: CGRect?, field: CGRect?) -> BarAnchor? {
        let box = field.flatMap { isBox($0) ? $0 : nil }
        if let text, text.width >= 0, text.height > 0, text.height <= tallestLine,
           box.map({ $0.insetBy(dx: -nearField, dy: -nearField).contains(CGPoint(x: text.midX, y: text.midY)) }) ?? true {
            return BarAnchor(rect: text, source: .text)
        }
        return box.map { BarAnchor(rect: $0, source: .field) }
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
