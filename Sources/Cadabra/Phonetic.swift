import Foundation

/// Roughly how text sounds, to tell a mishearing (不许 → push, 派森 → Python) from a rewrite
/// (电脑 → 手机, engine → model). In the shared core (core/src/text.rs).
enum Phonetic {
    static func key(_ text: String) -> String {
        Core.text(["op": "phoneticKey", "text": text]) as? String ?? ""
    }

    static func similar(_ a: String, _ b: String) -> Bool {
        Core.text(["op": "soundsAlike", "a": a, "b": b]) as? Bool ?? false
    }

    /// Plain English words ("push", "evaluate"): a fix that rewrites one is too risky to apply blindly,
    /// since the same word is usually right.
    static func isEnglishWord(_ text: String) -> Bool {
        Core.text(["op": "isEnglishWord", "text": text]) as? Bool ?? false
    }
}
