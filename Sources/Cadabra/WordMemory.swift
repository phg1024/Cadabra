import CCadabraCore
import Combine
import Foundation
import os

private let log = Logger(subsystem: "com.peihongguo.Cadabra", category: "word-memory")

/// A word the memory found less surely: what the model wrote, and the remembered word (a lead for the
/// correction model, not a fix).
struct MemoryHint: Equatable {
    let heard: String
    let word: String
}

/// A remembered word and how many times the memory holds of the user saying it.
struct RememberedWord: Equatable, Hashable {
    let word: String
    let times: Int
}

// MARK: - The core's memory and study

/// The word memory the engine reads with (core/src/memory.rs). Not thread-safe: the engine's queue owns it.
final class WordMemoryHandle {
    private let pointer: OpaquePointer

    init?(pieces: [String]) {
        guard let request = try? JSONSerialization.data(withJSONObject: ["pieces": pieces]),
              let pointer = String(data: request, encoding: .utf8).flatMap({ cadabra_memory_new($0) }) else { return nil }
        self.pointer = pointer
    }

    deinit { cadabra_memory_free(pointer) }

    /// Reads a saved memory in place of what it held; the words in it, nil if the bytes aren't a memory.
    func load(_ data: Data) -> [RememberedWord]? {
        let answer = data.withUnsafeBytes { cadabra_memory_load(pointer, $0.bindMemory(to: UInt8.self).baseAddress, $0.count) }
        guard let json = Core.answer(answer) as? [String: Any], let words = json["words"] else { return nil }
        return Self.words(words)
    }

    func save() -> Data {
        var length = 0
        guard let bytes = cadabra_memory_save(pointer, &length) else { return Data() }
        defer { cadabra_free_bytes(bytes, length) }
        return Data(bytes: bytes, count: length)
    }

    /// Keeps only `words`; the words left.
    func retain(_ words: [String]) -> [RememberedWord] {
        Self.words(Core.request(["op": "retain", "words": words]) { cadabra_memory_handle(pointer, $0) } ?? [])
    }

    /// `tokens` read from `scores` with the remembered words put in, and the hints from less close matches.
    func apply(_ scores: SenseVoiceNet.Scores, tokens: [Int]) -> ([Int], [MemoryHint]) {
        guard scores.dim > 0, scores.enc.count >= scores.frames * scores.dim, !tokens.isEmpty else { return (tokens, []) }
        let ids = tokens.map { UInt($0) }
        let answer = scores.logp.withUnsafeBufferPointer { logp in
            scores.enc.withUnsafeBufferPointer { enc in
                ids.withUnsafeBufferPointer {
                    cadabra_memory_apply(pointer, logp.baseAddress, scores.frames, scores.vocabulary, SenseVoiceNet.blank,
                                         enc.baseAddress, scores.dim, $0.baseAddress, $0.count)
                }
            }
        }
        guard let json = Core.answer(answer) as? [String: Any], let out = json["tokens"] as? [Int] else { return (tokens, []) }
        let hints = (json["hints"] as? [[String: String]] ?? []).compactMap { h in
            h["heard"].flatMap { heard in h["word"].map { MemoryHint(heard: heard, word: $0) } }
        }
        return (out, hints)
    }

    static func words(_ json: Any) -> [RememberedWord] {
        (json as? [[Any]] ?? []).compactMap { pair in
            guard pair.count == 2, let word = pair[0] as? String, let times = pair[1] as? Int else { return nil }
            return RememberedWord(word: word, times: times)
        }
    }
}

/// Leave-one-out on the saved recordings (core/src/memory.rs, `Study`).
final class WordStudyHandle {
    private let pointer: OpaquePointer

    /// `fixes`: the learned fixes the app applies to what it reads (`LearnedFix.json`).
    init?(pieces: [String], words: [String], fixes: [[String: Any]] = []) {
        guard let request = try? JSONSerialization.data(withJSONObject: ["pieces": pieces, "words": words, "blank": SenseVoiceNet.blank,
                                                                          "fixes": fixes]),
              let pointer = String(data: request, encoding: .utf8).flatMap({ cadabra_study_new($0) }) else { return nil }
        self.pointer = pointer
    }

    deinit { cadabra_study_free(pointer) }

    struct Failure: LocalizedError {
        let errorDescription: String?
    }

    /// One recording, oldest first: its scores (with the encoder output), the text the user ended up with, and what
    /// the app reads there without the memory (`tokens`, with its hotwords; nil: the model's best reading).
    func add(id: String, reference: String, edited: Bool, scores: SenseVoiceNet.Scores, tokens: [Int]? = nil) throws {
        guard scores.dim > 0 else { throw Failure(errorDescription: "no encoder output") }
        var sample: [String: Any] = ["id": id, "reference": reference, "edited": edited]
        if let tokens { sample["tokens"] = tokens }
        guard let request = try? JSONSerialization.data(withJSONObject: sample),
              let text = String(data: request, encoding: .utf8) else { return }
        let answer = scores.logp.withUnsafeBufferPointer { logp in
            scores.enc.withUnsafeBufferPointer { enc in
                cadabra_study_add(pointer, text, logp.baseAddress, scores.frames, scores.vocabulary, enc.baseAddress, scores.dim)
            }
        }
        if let json = Core.answer(answer) as? [String: Any], let error = json["error"] as? String {
            throw Failure(errorDescription: error)
        }
    }

    /// The report (as JSON) and the memory it chose.
    func run(rejected: [String]) -> (report: Data, memory: Data)? {
        guard let request = try? JSONSerialization.data(withJSONObject: ["rejected": rejected]),
              let text = String(data: request, encoding: .utf8) else { return nil }
        let answer = cadabra_study_run(pointer, text)
        defer { cadabra_free_string(answer) }
        guard let answer else { return nil }
        let report = Data(String(cString: answer).utf8)
        if let json = try? JSONSerialization.jsonObject(with: report) as? [String: Any], json["error"] != nil { return nil }
        var length = 0
        guard let bytes = cadabra_study_memory(pointer, &length) else { return nil }
        defer { cadabra_free_bytes(bytes, length) }
        return (report, Data(bytes: bytes, count: length))
    }
}

// MARK: - The report

/// What the study found (core/src/memory.rs, `Report`).
struct WordMemoryReport: Codable, Equatable {
    struct Word: Codable, Equatable, Hashable {
        let word: String
        let said: Int
        let modelRight: Int
        let better: Int
        let worse: Int
    }

    struct Change: Codable, Equatable, Identifiable {
        let id: String
        let verdict: String
        let before: String
        let after: String
        let reference: String
        let words: [String]
    }

    var recordings: Int
    var edited: Int
    /// Characters wrong per hundred, without and with the memory.
    var before: Double
    var after: Double
    var said: Int
    var rightBefore: Int
    var rightAfter: Int
    var better: Int
    var worse: Int
    var words: [Word]
    /// [word, why]: "right" (the app already writes it right), "unused" (changed nothing), "worse" (did more harm
    /// than good), "rejected".
    var leftOut: [[String]]
    var changes: [Change]
    /// When the study ran (set by the app).
    var date: Date?

    /// How many more recordings must get better than worse before the user is asked: on top of the hotwords and
    /// learned fixes, a gain of one or two recordings in a thousand isn't worth a question (or the time it costs).
    static let worthIt = 5

    /// Worth asking the user about: it helps clearly, and it isn't what is already in use.
    func worthAsking(inUse: Set<String>) -> Bool {
        after < before && better - worse >= Self.worthIt && !words.isEmpty && Set(words.map(\.word)) != inUse
    }
}

// MARK: - The memory in the app

/// The word memory: a study of the saved recordings now and then (about once a week, when there are new ones),
/// a report, and the memory the user said yes to, which the engine reads with. Files in
/// ~/Library/Application Support/Cadabra/WordMemory/ (owner-only): memory.bin (in use), candidate.bin and
/// report.json (the latest study), state.json.
@MainActor
final class WordMemory: ObservableObject {
    static let shared = WordMemory()

    /// How often a study may run, and how many new recordings it needs (the first: how many at all).
    nonisolated static let every: TimeInterval = 7 * 24 * 3600
    nonisolated static let newSamples = 20
    nonisolated static let firstSamples = 50
    /// Longer recordings are left out of the study (read in one go, they'd be slow and hard to align).
    nonisolated static let longest = 30.0
    /// At most this many (the latest): a study's time and memory grow with them.
    nonisolated static let most = 2000
    /// 1: against the model's own best reading (1.5.22, which made the memory look far better than it is);
    /// 2: against what the app types without the memory (hotwords, then learned fixes).
    nonisolated static let study = 2

    struct State: Codable, Equatable {
        /// How the study compared (`WordMemory.study`; nil: 1.5.22's); a memory or report from an older one is dropped.
        var study: Int?
        var lastStudy: Date?
        var samplesAtLastStudy = 0
        /// A report waiting for the user's answer.
        var pending = false
        var acceptedAt: Date?
    }

    @Published private(set) var inUse: [RememberedWord] = []
    @Published private(set) var report: WordMemoryReport?
    @Published private(set) var state = State()
    @Published private(set) var studying = false
    @Published private(set) var lastError: String?

    let directory: URL
    private weak var engine: ASREngine?
    private var timer: Timer?
    private var watching: AnyCancellable?

    init(directory: URL = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("Cadabra/WordMemory")) {
        self.directory = directory
        state = Storage.load(State.self, from: url("state.json")) ?? State(study: Self.study)
        report = Storage.load(WordMemoryReport.self, from: url("report.json"))
        if (state.study ?? 1) < Self.study { dropOlderStudy() }
    }

    /// A memory and report from an older study were measured another way: not used, and studied again soon.
    private func dropOlderStudy() {
        let (memory, report, stale) = (url("memory.bin"), url("report.json"), state.lastStudy != nil)
        Storage.queue.sync {   // before `start` reads the memory
            if FileManager.default.fileExists(atPath: memory.path) { Storage.write(Data(), to: memory) }
            if FileManager.default.fileExists(atPath: report.path) { Storage.write(Data(), to: report) }
        }
        self.report = nil
        state = State(study: Self.study)
        if stale { saveState() }
    }

    private func url(_ name: String) -> URL { directory.appendingPathComponent(name) }

    /// For snapshots: a report waiting for an answer, and nothing in use.
    static func preview(_ report: WordMemoryReport) -> WordMemory {
        let memory = WordMemory(directory: FileManager.default.temporaryDirectory.appendingPathComponent("cadabra-preview-\(UUID())"))
        memory.report = report
        memory.state = State(lastStudy: report.date, samplesAtLastStudy: report.recordings, pending: true)
        return memory
    }

    /// Whether to study now: never studied and enough recordings, or a week since the last and enough new ones.
    nonisolated static func due(state: State, samples: Int, now: Date) -> Bool {
        guard let last = state.lastStudy else { return samples >= firstSamples }
        return now.timeIntervalSince(last) >= every && samples - state.samplesAtLastStudy >= newSamples
    }

    /// The recordings a study reads: not the ones the correction model changed (the text may not be what was
    /// said), not long ones; the latest `most`, oldest first.
    nonisolated static func usable(_ samples: [TrainingSample], most: Int = most) -> [TrainingSample] {
        Array(samples.filter { $0.label != .modelChanged && $0.duration <= longest }.sorted { $0.date < $1.date }.suffix(most))
    }

    /// Starts reading with the memory in use, and studying now and then.
    func start(engine: ASREngine) {
        self.engine = engine
        engine.useMemory(try? Data(contentsOf: url("memory.bin"))) { words in
            Task { @MainActor in self.inUse = words }
        }
        // A fix the user deleted: its word goes from the memory too.
        watching = LearnedFixes.shared.$fixes.dropFirst().sink { [weak self] fixes in
            Task { @MainActor in self?.forgetDropped(fixes) }
        }
        timer = Timer.scheduledTimer(withTimeInterval: 6 * 3600, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.studyIfDue() }
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 120) { [weak self] in self?.studyIfDue() }
    }

    func studyIfDue() {
        guard Preferences.shared.learnFromEdits else { return }
        let count = Self.usable(TrainingData.shared.samples).count
        if Self.due(state: state, samples: count, now: Date()) { study() }
    }

    /// Studies the saved recordings in the background; a report worth it waits for the user.
    func study() {
        guard !studying, let model = ASREngine.defaultModelDirectory() else { return }
        let samples = Self.usable(TrainingData.shared.samples)
        let words = LearnedFixes.shared.memoryWords
        let hotwords = Self.hotwords()
        let fixes = LearnedFixes.shared.fixes.map(\.json)
        let rejected = report?.leftOut.filter { $0.last == "rejected" }.compactMap(\.first) ?? []
        let folder = TrainingData.shared.directory
        studying = true
        lastError = nil
        log.notice("study: \(samples.count) recordings, \(words.count) words")
        Task.detached(priority: .background) {
            let result = Result {
                try Self.run(samples: samples, in: folder, model: model, words: words, rejected: rejected, hotwords: hotwords, fixes: fixes)
            }
            await MainActor.run { self.finish(result, samples: samples.count) }
        }
    }

    /// The hotwords the app reads with (the saved vocabulary and the learned English words; not the words around
    /// the cursor, which a saved recording doesn't have).
    static func hotwords(_ prefs: Preferences = .shared) -> [String] {
        prefs.hotwords ? prefs.vocabularyTerms + LearnedFixes.shared.hotwords : []
    }

    /// Compares each recording as the app types it without the memory (its hotwords, then its learned `fixes`) with
    /// the same plus the memory: only what the memory adds counts.
    nonisolated static func run(samples: [TrainingSample], in folder: URL, model: URL, words: [String],
                                rejected: [String], hotwords: [String], fixes: [[String: Any]]) throws -> (WordMemoryReport, Data) {
        let net = try SenseVoiceNet(modelDirectory: model)
        guard net.givesEncoder else { throw WordStudyHandle.Failure(errorDescription: "the speech model gives no encoder output") }
        guard let study = WordStudyHandle(pieces: net.pieces, words: words, fixes: fixes) else {
            throw WordStudyHandle.Failure(errorDescription: "study")
        }
        let usable = hotwords.filter(HotwordDecoder.usable)
        let decoder = usable.isEmpty ? nil : HotwordDecoder(words: usable, pieces: net.pieces)
        for sample in samples {
            // Each recording's buffers freed before the next (this runs on a thread with no pool of its own).
            guard let scores = try autoreleasepool(invoking: { () throws -> SenseVoiceNet.Scores? in
                guard let audio = try? AudioFile.load16kMono(folder.appendingPathComponent(sample.audio)) else { return nil }
                return try net.scores(audio, language: "auto")
            }), scores.frames > 0 else { continue }
            let tokens = decoder?.decode(scores) ?? SenseVoiceNet.greedy(scores)
            try study.add(id: sample.id.uuidString, reference: sample.text, edited: sample.label == .edited, scores: scores, tokens: tokens)
        }
        guard let (json, memory) = study.run(rejected: rejected) else { throw WordStudyHandle.Failure(errorDescription: "study run") }
        var report = try JSONDecoder().decode(WordMemoryReport.self, from: json)
        report.date = Date()
        return (report, memory)
    }

    private func finish(_ result: Result<(WordMemoryReport, Data), Error>, samples: Int) {
        studying = false
        switch result {
        case .failure(let error):
            lastError = error.localizedDescription
            log.error("study failed: \(error.localizedDescription, privacy: .public)")
        case .success(let (report, memory)):
            let candidate = url("candidate.bin")
            Storage.queue.async { Storage.write(memory, to: candidate) }
            Storage.save(report, to: url("report.json"))
            self.report = report
            state.lastStudy = report.date
            state.samplesAtLastStudy = samples
            state.pending = report.worthAsking(inUse: Set(inUse.map(\.word)))
            saveState()
            log.notice("study: \(report.recordings) recordings, \(report.words.count) words kept, \(report.better) better, \(report.worse) worse, pending \(self.state.pending)")
        }
    }

    /// The user said yes: the engine reads with the memory the latest study chose.
    func accept() {
        Storage.flush()
        guard let data = try? Data(contentsOf: url("candidate.bin")) else { return }
        let target = url("memory.bin")
        Storage.queue.async { Storage.write(data, to: target) }
        state.pending = false
        state.acceptedAt = Date()
        saveState()
        engine?.useMemory(data) { words in Task { @MainActor in self.inUse = words } }
    }

    /// Not now: the report stays (Settings › Vocabulary) and the memory in use doesn't change.
    func dismiss() {
        state.pending = false
        saveState()
    }

    /// Stops reading with the memory (Settings › Vocabulary › Forget).
    func forgetAll() {
        let target = url("memory.bin")
        Storage.queue.async { Storage.write(Data(), to: target) }
        inUse = []
        engine?.useMemory(nil)
    }

    private func forgetDropped(_ fixes: [LearnedFix]) {
        let words = Set(LearnedFixes.memoryWords(fixes).map { $0.lowercased() })
        let keep = inUse.map(\.word).filter { words.contains($0.lowercased()) }
        guard keep.count < inUse.count, let data = try? Data(contentsOf: url("memory.bin")) else { return }
        // Rewrite the saved memory without the dropped words, then read with it.
        DispatchQueue.global(qos: .utility).async {
            let pieces = (try? String(contentsOf: (ASREngine.defaultModelDirectory() ?? URL(fileURLWithPath: "/"))
                .appendingPathComponent("tokens.txt"), encoding: .utf8))?
                .split(separator: "\n").map { line in line.lastIndex(of: " ").map { String(line[..<$0]) } ?? String(line) } ?? []
            guard let handle = WordMemoryHandle(pieces: pieces), handle.load(data) != nil else { return }
            _ = handle.retain(keep)
            let kept = handle.save()
            Task { @MainActor in
                let target = self.url("memory.bin")
                Storage.queue.async { Storage.write(kept, to: target) }
                self.engine?.useMemory(kept) { words in Task { @MainActor in self.inUse = words } }
            }
        }
    }

    private func saveState() {
        Storage.save(state, to: url("state.json"))
    }
}

extension Hints {
    /// With the word memory's leads added to the ones made once (they are leads too, not rules).
    func adding(_ memory: [MemoryHint]) -> Hints {
        let new = memory.map { "\($0.heard) → \($0.word)" }.filter { !once.contains($0) && !sure.contains($0) }
        guard !new.isEmpty else { return self }
        var hints = self
        hints.once = ([once].filter { !$0.isEmpty } + new).joined(separator: "；")
        return hints
    }
}
