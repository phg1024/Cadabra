import Foundation
import Combine

/// One correction the user made: what was typed, and what they changed it to. Which fixes apply by themselves,
/// and what is learned from an edit, is decided in the shared core (core/src/learned.rs); the list and its file
/// stay here.
struct LearnedFix: Codable, Identifiable, Hashable {
    var id = UUID()
    var heard: String
    var meant: String
    /// Times the user made this fix. A fix made in History counts as two.
    var count: Int
    var lastSeen: Date

    /// Applied to new dictations without asking the language model.
    var confirmed: Bool { count >= LearnedFixes.confirmAt }

    /// Applied to new dictations without asking the language model: confirmed, and not a plain English
    /// word on the heard side ("evaluate" → "evaluator" would rewrite every "evaluate").
    var applies: Bool { Self.describe([self]).first?["applies"] as? Bool ?? false }

    /// A mishearing rather than the user rewriting what they said: the two sides sound alike.
    var soundsAlike: Bool { Self.describe([self]).first?["soundsAlike"] as? Bool ?? false }

    /// The two sides without the neighbours kept for context: 有铺 → 有push is 铺 → push.
    var core: (heard: String, meant: String) { Self.core(heard: heard, meant: meant) }

    static func core(heard: String, meant: String) -> (heard: String, meant: String) {
        let pair = Core.text(["op": "fixCore", "heard": heard, "meant": meant]) as? [String] ?? []
        return pair.count == 2 ? (pair[0], pair[1]) : (heard, meant)
    }

    /// As the core takes it.
    var json: [String: Any] {
        ["id": id.uuidString, "heard": heard, "meant": meant, "count": count, "lastSeen": lastSeen.timeIntervalSince1970]
    }

    /// The core's view of each fix: core, confirmed, applies, soundsAlike.
    static func describe(_ fixes: [LearnedFix]) -> [[String: Any]] {
        Core.text(["op": "describeFixes", "fixes": fixes.map(\.json)]) as? [[String: Any]] ?? []
    }
}

/// Learned fixes for the corrector's prompt, "heard → meant；...". `sure`: made at least twice, to
/// follow. `once`: made once, often right only for that sentence (模型 → 波形 once, when the
/// user was talking about a waveform), so only a lead: given as rules, the model applied them
/// to every 模型 it saw.
struct Hints: Equatable {
    var sure = ""
    var once = ""
}

/// Fixes learned from the user's own corrections, in ~/Library/Application Support/Cadabra/learned.json
/// (owner-only). Only the changed words are kept, never the text around them.
final class LearnedFixes: ObservableObject {
    static let shared = LearnedFixes()
    static let confirmAt = 2

    @Published private(set) var fixes: [LearnedFix] = [] {
        didSet { applying = Self.applying(fixes) }
    }
    /// The fixes that apply by themselves.
    private(set) var applying = Set<UUID>()
    private let url: URL?

    private static func applying(_ fixes: [LearnedFix]) -> Set<UUID> {
        Set(zip(fixes, LearnedFix.describe(fixes)).filter { $0.1["applies"] as? Bool == true }.map(\.0.id))
    }

    init(url: URL? = LearnedFixes.defaultURL()) {
        self.url = url
        guard let url else { return }
        fixes = Storage.load([LearnedFix].self, from: url) ?? []
        defer { applying = Self.applying(fixes) }   // observers don't run in init
        // Learned before the sound-alike check: rewrites taken for mishearings. The file as it was is kept.
        let kept = Self.fromCore(Core.text(["op": "soundingAlike", "fixes": fixes.map(\.json)]), keeping: fixes) ?? fixes
        if kept.count < fixes.count {
            let aside = url.deletingPathExtension().appendingPathExtension("before-cleanup.json")
            if !FileManager.default.fileExists(atPath: aside.path) { try? FileManager.default.copyItem(at: url, to: aside) }
            fixes = kept
            save()
        }
    }

    /// CADABRA_LEARNED: another file, for trying things out from the command line.
    static func defaultURL() -> URL? {
        if let path = ProcessInfo.processInfo.environment["CADABRA_LEARNED"] { return URL(fileURLWithPath: path) }
        return FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?
            .appendingPathComponent("Cadabra/learned.json")
    }

    /// A list back from the core, with each fix's id and date as they were (new ones get new ids).
    private static func fromCore(_ result: Any?, keeping old: [LearnedFix]) -> [LearnedFix]? {
        guard let list = result as? [[String: Any]] else { return nil }
        let byId = Dictionary(old.map { ($0.id.uuidString, $0) }, uniquingKeysWith: { a, _ in a })
        return list.compactMap { item in
            guard let heard = item["heard"] as? String, let meant = item["meant"] as? String,
                  let count = item["count"] as? Int, let seen = item["lastSeen"] as? Double else { return nil }
            var fix = (item["id"] as? String).flatMap { byId[$0] }
                ?? LearnedFix(heard: heard, meant: meant, count: count, lastSeen: Date(timeIntervalSince1970: seen))
            fix.count = count
            if fix.lastSeen.timeIntervalSince1970 != seen { fix.lastSeen = Date(timeIntervalSince1970: seen) }
            return fix
        }
    }

    /// Learns from the user turning `typed` into `edited`. Returns the fixes it recorded.
    @discardableResult
    func learn(typed: String, edited: String, weight: Int = 1) -> [(heard: String, meant: String)] {
        guard let result = Core.text(["op": "learn", "fixes": fixes.map(\.json), "typed": typed, "edited": edited,
                                      "weight": weight, "now": Date().timeIntervalSince1970]) as? [String: Any],
              let list = Self.fromCore(result["fixes"], keeping: fixes) else { return [] }
        let pairs = (result["pairs"] as? [[String]] ?? []).compactMap { $0.count == 2 ? ($0[0], $0[1]) : nil }
        if !pairs.isEmpty {
            fixes = list
            save()
        }
        return pairs
    }

    /// Applies the fixes that apply by themselves, longest first.
    func apply(_ text: String) -> String {
        Core.text(["op": "applyFixes", "fixes": fixes.map(\.json), "text": text]) as? String ?? text
    }

    /// For the corrector's prompt: fixes that may matter for this text, most relevant first, the
    /// confirmed ones apart from those made once.
    func hints(for text: String, limit: Int = 20) -> Hints {
        let result = Core.text(["op": "hints", "fixes": fixes.map(\.json), "text": text, "limit": limit]) as? [String: String]
        return Hints(sure: result?["sure"] ?? "", once: result?["once"] ?? "")
    }

    /// English words the user corrected to (push, commit), for the speech decoder to favour.
    var hotwords: [String] {
        Core.text(["op": "learnedHotwords", "fixes": fixes.map(\.json)]) as? [String] ?? []
    }

    /// The words the word memory remembers (`WordMemory`): what the fixes corrected to, long enough to find by sound.
    var memoryWords: [String] { Self.memoryWords(fixes) }

    static func memoryWords(_ fixes: [LearnedFix]) -> [String] {
        Core.text(["op": "memoryWords", "fixes": fixes.map(\.json)]) as? [String] ?? []
    }

    /// Words the user has corrected to, for the corrector's vocabulary.
    var terms: [String] {
        Core.text(["op": "learnedTerms", "fixes": fixes.map(\.json)]) as? [String] ?? []
    }

    /// The vocabulary the correction model is given for `text`: the user's own, then the words they corrected
    /// to, as many as fit (most corrected first), and any further one whose misheard form is in `text`.
    func vocabulary(_ user: String, for text: String) -> String {
        Core.text(["op": "correctionVocabulary", "vocabulary": user, "fixes": fixes.map(\.json), "text": text]) as? String ?? user
    }

    /// Words the corrector must leave where they are: the user's vocabulary and what they corrected to,
    /// except what a fix of theirs says to change.
    func keep(vocabulary: String) -> [String] {
        Core.text(["op": "keep", "fixes": fixes.map(\.json), "vocabulary": vocabulary]) as? [String] ?? []
    }

    func delete(_ fix: LearnedFix) {
        fixes.removeAll { $0.id == fix.id }
        save()
    }

    func clear() {
        fixes.removeAll()
        save()
    }

    private func save() {
        guard let url else { return }
        Storage.save(fixes, to: url)
    }
}

/// The changes between what was typed and what the user turned it into. In the shared core (core/src/text.rs).
enum TextDiff {
    /// The word substitutions (heard, meant): nothing when the edit looks like a rewrite rather than a fix.
    static func fixes(from typed: String, to edited: String) -> [(heard: String, meant: String)] {
        (Core.text(["op": "fixes", "typed": typed, "edited": edited]) as? [[String]] ?? [])
            .compactMap { $0.count == 2 ? ($0[0], $0[1]) : nil }
    }

    /// `edited` with its changes vetted: `vet` gets each change as (original, edited) text and returns
    /// what to put there.
    static func merge(_ original: String, _ edited: String, vet: (String, String) -> String) -> String {
        guard let pieces = Core.text(["op": "pieces", "original": original, "edited": edited]) as? [[String: String]] else { return edited }
        return pieces.map { $0["same"] ?? vet($0["removed"] ?? "", $0["added"] ?? "") }.joined()
    }

    /// `typed` with just the user's substitutions, where they made them: the training label for the audio.
    static func substitutions(from typed: String, to edited: String) -> String {
        Core.text(["op": "substitutions", "typed": typed, "edited": edited]) as? String ?? typed
    }

    /// Whether `text` has `term` in it: as a whole word, in any case, when the term is English.
    static func contains(_ text: String, term: String) -> Bool {
        Core.text(["op": "containsTerm", "text": text, "term": term]) as? Bool ?? false
    }

    /// English words and numbers as one token each; every other character on its own.
    static func tokens(_ text: String) -> [String] {
        Core.text(["op": "tokens", "text": text]) as? [String] ?? []
    }
}
