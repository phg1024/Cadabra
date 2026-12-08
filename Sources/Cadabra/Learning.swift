import Foundation
import Combine

/// One correction the user made: what was typed, and what they changed it to.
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
    var applies: Bool { confirmed && !Phonetic.isEnglishWord(core.heard) }

    /// A mishearing rather than the user rewriting what they said: the two sides sound alike.
    var soundsAlike: Bool { Phonetic.similar(core.heard, core.meant) }

    /// The two sides without the neighbours kept for context: 有铺 → 有push is 铺 → push.
    var core: (heard: String, meant: String) { Self.core(heard: heard, meant: meant) }

    static func core(heard: String, meant: String) -> (heard: String, meant: String) {
        var heard = TextDiff.tokens(heard)[...], meant = TextDiff.tokens(meant)[...]
        while heard.count > 1, meant.count > 1, heard.first == meant.first { heard.removeFirst(); meant.removeFirst() }
        while heard.count > 1, meant.count > 1, heard.last == meant.last { heard.removeLast(); meant.removeLast() }
        return (heard.joined().trimmingCharacters(in: .whitespaces), meant.joined().trimmingCharacters(in: .whitespaces))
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
    static let limit = 1000

    @Published private(set) var fixes: [LearnedFix] = []
    private let url: URL?

    init(url: URL? = LearnedFixes.defaultURL()) {
        self.url = url
        guard let url else { return }
        fixes = Storage.load([LearnedFix].self, from: url) ?? []
        // Learned before the sound-alike check: rewrites taken for mishearings. The file as it was is kept.
        let kept = fixes.filter(\.soundsAlike)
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

    /// Learns from the user turning `typed` into `edited`. Returns the fixes it recorded.
    @discardableResult
    func learn(typed: String, edited: String, weight: Int = 1) -> [(heard: String, meant: String)] {
        // Only what sounds like what was typed: changing the wording is not a mishearing to learn.
        let pairs = TextDiff.fixes(from: typed, to: edited).filter { pair in
            let core = LearnedFix.core(heard: pair.heard, meant: pair.meant)
            return Phonetic.similar(core.heard, core.meant)
        }
        for (heard, meant) in pairs {
            if let i = fixes.firstIndex(where: { $0.heard == heard && $0.meant == meant }) {
                fixes[i].count += weight
                fixes[i].lastSeen = Date()
            } else {
                fixes.append(LearnedFix(heard: heard, meant: meant, count: weight, lastSeen: Date()))
            }
            // The user changed their mind: an older fix of the same words the other way round goes.
            fixes.removeAll { $0.heard == meant && $0.meant == heard }
        }
        if fixes.count > Self.limit {
            fixes.sort { $0.lastSeen > $1.lastSeen }
            fixes.removeLast(fixes.count - Self.limit)
        }
        if !pairs.isEmpty { save() }
        return pairs
    }

    /// Applies the confirmed fixes, longest first.
    func apply(_ text: String) -> String {
        Self.apply(fixes.filter(\.applies), to: text)
    }

    static func apply(_ fixes: [LearnedFix], to text: String) -> String {
        var text = text
        for fix in fixes.sorted(by: { $0.heard.count > $1.heard.count }) {
            if fix.heard.allSatisfy({ $0.isASCII }) {
                // English: whole words only, any case ("Deline" as well as "deline").
                let pattern = "(?<![A-Za-z0-9])" + NSRegularExpression.escapedPattern(for: fix.heard) + "(?![A-Za-z0-9])"
                guard let regex = try? NSRegularExpression(pattern: pattern, options: .caseInsensitive) else { continue }
                text = regex.stringByReplacingMatches(in: text, range: NSRange(text.startIndex..., in: text),
                                                      withTemplate: NSRegularExpression.escapedTemplate(for: fix.meant))
            } else {
                text = text.replacingOccurrences(of: fix.heard, with: fix.meant)
            }
        }
        return text
    }

    /// For the corrector's prompt: fixes that may matter for this text, most relevant first, the
    /// confirmed ones apart from those made once.
    func hints(for text: String, limit: Int = 20) -> Hints {
        let relevant = fixes.sorted { a, b in
            let (ina, inb) = (text.localizedCaseInsensitiveContains(a.heard), text.localizedCaseInsensitiveContains(b.heard))
            return ina != inb ? ina : (a.count, a.lastSeen) > (b.count, b.lastSeen)
        }.prefix(limit)
        func list(_ fixes: [LearnedFix]) -> String { fixes.map { "\($0.heard) → \($0.meant)" }.joined(separator: "；") }
        return Hints(sure: list(relevant.filter(\.confirmed)), once: list(relevant.filter { !$0.confirmed }))
    }

    /// English words the user corrected to (push, commit), for the speech decoder to favour. Learned
    /// Chinese words stay out: they are mostly everyday ones (这边), and favouring them changes others.
    var hotwords: [String] {
        var seen = Set<String>()
        return fixes.flatMap { fix in
            let meant = fix.core.meant
            return meant.ranges(of: #/[A-Za-z][A-Za-z0-9-]+/#).map { String(meant[$0]) }
        }
            .filter { seen.insert($0.lowercased()).inserted }
    }

    /// Words the user has corrected to, for the corrector's vocabulary.
    var terms: [String] {
        var seen = Set<String>()
        return fixes.sorted { $0.count > $1.count }.map(\.core.meant).filter { seen.insert($0).inserted }
    }

    /// Words the corrector must leave where they are: the user's vocabulary and what they corrected to,
    /// except what a fix of theirs says to change.
    func keep(vocabulary: String) -> [String] {
        let words = Preferences.terms(in: vocabulary)
        let changed = Set(fixes.map { $0.core.heard.lowercased() })
        var seen = Set<String>()
        return (words + terms).filter { !changed.contains($0.lowercased()) && seen.insert($0.lowercased()).inserted }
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
