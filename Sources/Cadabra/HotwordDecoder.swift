import Foundation
import CCadabraCore

/// Decodes SenseVoice's per-frame scores with a bias toward the user's own words (core/src/hotwords.rs): a CTC
/// prefix beam search in which a prefix that spells one of the hotwords gets a bonus. A word the model barely
/// heard can't win this way; one it was torn about (不许 or push?) can. When the best answer spells no hotword
/// at all, `decode` answers nil and the plain greedy answer is used, so the search by itself never changes
/// anything. Built once per word list; decoding doesn't change it.
final class HotwordDecoder {
    private let core: OpaquePointer?

    /// `pieces`: the model's tokens.
    init(words: [String], pieces: [String]) {
        let data = (try? JSONSerialization.data(withJSONObject: ["words": words, "pieces": pieces])) ?? Data()
        core = String(decoding: data, as: UTF8.self).withCString { cadabra_hotwords_new($0) }
    }

    deinit { cadabra_hotwords_free(core) }

    var isEmpty: Bool { cadabra_hotwords_is_empty(core) }

    /// Hotwords worth a bonus: long enough not to match everywhere.
    static func usable(_ word: String) -> Bool {
        Core.text(["op": "hotwordUsable", "word": word]) as? Bool ?? false
    }

    /// The tokens of the best answer, or nil when it spells no hotword (use greedy decoding then).
    func decode(_ scores: SenseVoiceNet.Scores) -> [Int]? {
        guard scores.logp.count >= scores.frames * scores.vocabulary,
              let answer = scores.logp.withUnsafeBufferPointer({
                  cadabra_hotwords_decode(core, $0.baseAddress, scores.frames, scores.vocabulary, SenseVoiceNet.blank)
              }) else { return nil }
        defer { cadabra_free_string(answer) }
        return try? JSONSerialization.jsonObject(with: Data(String(cString: answer).utf8), options: .fragmentsAllowed) as? [Int]
    }
}
