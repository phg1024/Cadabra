import Foundation
import Testing
@testable import Cadabra

/// The word memory: matching and the study are the core's (core/src/memory.rs, with its own tests); these go through
/// the app's bridge, and check the app's own rules: when to study, which recordings, when to ask, the hints.
struct WordMemoryTests {
    static let pieces = ["<blk>", "▁", "我", "们", "八", "戒", "界"]
    static func id(_ piece: String) -> Int { pieces.firstIndex(of: piece)! }

    /// Frames: blank, 八, 戒 or 界, blank; the encoder output the same each time the word is said.
    static func recording(heard: String, torn: Bool = false) -> SenseVoiceNet.Scores {
        let v = pieces.count
        let path = ["<blk>", "八", heard, "<blk>"]
        var logp = [Float](repeating: -20, count: path.count * v)
        for (t, piece) in path.enumerated() { logp[t * v + id(piece)] = -0.01 }
        if torn { logp[2 * v + id("戒")] = -1 }
        let dim = 4
        let enc = (0..<path.count * dim).map { k in Float(sin(Double(k + 1) * (k / dim == 0 || k / dim == 3 ? 3.1 : 0.7))) }
        var scores = SenseVoiceNet.Scores(logp: logp, frames: path.count, vocabulary: v)
        scores.enc = enc
        scores.dim = dim
        return scores
    }

    @Test func aStudyFindsTheWordAndItsMemoryFixesTheNextRecording() throws {
        let study = try #require(WordStudyHandle(pieces: Self.pieces, words: ["八戒"]))
        try study.add(id: "a", reference: "八戒", edited: false, scores: Self.recording(heard: "戒"))
        try study.add(id: "b", reference: "八戒", edited: true, scores: Self.recording(heard: "界", torn: true))
        try study.add(id: "c", reference: "八戒", edited: true, scores: Self.recording(heard: "界", torn: true))
        let (json, bytes) = try #require(study.run(rejected: []))
        let report = try JSONDecoder().decode(WordMemoryReport.self, from: json)
        #expect(report.better == 2 && report.worse == 0)
        #expect(report.rightBefore == 1 && report.rightAfter == 3 && report.said == 3)
        #expect(report.words.map(\.word) == ["八戒"])
        #expect(report.after < report.before)
        // Two recordings better: real, but too little to ask about.
        #expect(!report.worthAsking(inUse: []))
        var clear = report
        clear.better = WordMemoryReport.worthIt
        #expect(clear.worthAsking(inUse: []))
        #expect(!clear.worthAsking(inUse: ["八戒"]))
        clear.worse = 1
        #expect(!clear.worthAsking(inUse: []))

        let memory = try #require(WordMemoryHandle(pieces: Self.pieces))
        #expect(memory.load(bytes) == [RememberedWord(word: "八戒", times: 3)])
        let wrong = Self.recording(heard: "界", torn: true)
        let (tokens, hints) = memory.apply(wrong, tokens: [Self.id("八"), Self.id("界")])
        #expect(tokens.map { Self.pieces[$0] }.joined() == "八戒")
        #expect(hints.isEmpty)
        // Saved and read back, the same.
        let again = try #require(WordMemoryHandle(pieces: Self.pieces))
        #expect(again.load(memory.save()) == [RememberedWord(word: "八戒", times: 3)])
        // A fix the user dropped takes its word along.
        #expect(again.retain([]) == [])
        #expect(again.apply(wrong, tokens: [Self.id("八"), Self.id("界")]).0 == [Self.id("八"), Self.id("界")])
    }

    @Test func aRejectedWordIsLeftOut() throws {
        let study = try #require(WordStudyHandle(pieces: Self.pieces, words: ["八戒"]))
        for (i, heard) in ["戒", "界", "界"].enumerated() {
            try study.add(id: "\(i)", reference: "八戒", edited: true, scores: Self.recording(heard: heard, torn: heard == "界"))
        }
        let (json, _) = try #require(study.run(rejected: ["八戒"]))
        let report = try JSONDecoder().decode(WordMemoryReport.self, from: json)
        #expect(report.words.isEmpty && report.changes.isEmpty)
        #expect(report.leftOut == [["八戒", "rejected"]])
        #expect(!report.worthAsking(inUse: []))
    }

    /// A word the app already writes right everywhere (its hotwords did) is left out: only what the memory adds counts.
    @Test func comparedWithWhatTheAppTypes() throws {
        let study = try #require(WordStudyHandle(pieces: Self.pieces, words: ["八戒"]))
        for (i, heard) in ["戒", "界", "界"].enumerated() {
            try study.add(id: "\(i)", reference: "八戒", edited: true, scores: Self.recording(heard: heard, torn: heard == "界"),
                          tokens: [Self.id("八"), Self.id("戒")])
        }
        let (json, _) = try #require(study.run(rejected: []))
        let report = try JSONDecoder().decode(WordMemoryReport.self, from: json)
        #expect(report.better == 0 && report.words.isEmpty)
        #expect(report.leftOut == [["八戒", "right"]])
    }

    /// 1.5.22's memory and report were measured against the bare model: dropped, and studied again.
    @MainActor @Test func aMemoryFromTheOlderStudyIsDropped() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("wm-\(UUID())")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        try Data("CWM1....".utf8).write(to: folder.appendingPathComponent("memory.bin"))
        try Data(#"{"pending": true, "samplesAtLastStudy": 1208, "lastStudy": "2026-12-11T00:53:05Z"}"#.utf8)
            .write(to: folder.appendingPathComponent("state.json"))
        try Data("{}".utf8).write(to: folder.appendingPathComponent("report.json"))
        let memory = WordMemory(directory: folder)
        Storage.flush()
        #expect(memory.report == nil && !memory.state.pending && memory.state.lastStudy == nil)
        #expect(memory.state.study == WordMemory.study)
        #expect(try Data(contentsOf: folder.appendingPathComponent("memory.bin")).isEmpty)
        // Due again: never studied the new way.
        #expect(WordMemory.due(state: memory.state, samples: WordMemory.firstSamples, now: Date()))
        // And kept, once studied the new way.
        let again = WordMemory(directory: folder)
        #expect(again.state.study == WordMemory.study)
    }

    @Test func notAMemoryFile() throws {
        let memory = try #require(WordMemoryHandle(pieces: Self.pieces))
        #expect(memory.load(Data("hello".utf8)) == nil)
    }

    @Test func studiesOnceAWeekWithEnoughNewRecordings() {
        let now = Date()
        var state = WordMemory.State()
        #expect(!WordMemory.due(state: state, samples: WordMemory.firstSamples - 1, now: now))
        #expect(WordMemory.due(state: state, samples: WordMemory.firstSamples, now: now))
        state.lastStudy = now.addingTimeInterval(-WordMemory.every - 1)
        state.samplesAtLastStudy = 100
        #expect(!WordMemory.due(state: state, samples: 100 + WordMemory.newSamples - 1, now: now))
        #expect(WordMemory.due(state: state, samples: 100 + WordMemory.newSamples, now: now))
        state.lastStudy = now.addingTimeInterval(-3600)
        #expect(!WordMemory.due(state: state, samples: 1000, now: now))
    }

    @Test func studiesOnlyRecordingsWhoseTextIsTheUsers() {
        func sample(_ label: TrainingSample.Label, _ seconds: Double, ago: Double) -> TrainingSample {
            TrainingSample(id: UUID(), date: Date().addingTimeInterval(-ago), audio: "x.wav", duration: seconds,
                           recognized: "", text: "\(label.rawValue) \(seconds)", label: label)
        }
        let usable = WordMemory.usable([sample(.unchanged, 3, ago: 10), sample(.modelChanged, 3, ago: 20),
                                         sample(.edited, 5, ago: 30), sample(.unchanged, 45, ago: 40)])
        #expect(usable.map(\.text) == ["edited 5.0", "unchanged 3.0"])
        #expect(WordMemory.usable([sample(.unchanged, 3, ago: 10), sample(.edited, 5, ago: 30)], most: 1).map(\.text) == ["unchanged 3.0"])
    }

    @Test func theReportNamesOnlyTheWordsThatHelped() {
        let report = WordMemoryReport(recordings: 10, edited: 2, before: 4, after: 3, said: 5, rightBefore: 1, rightAfter: 3,
                                      better: 2, worse: 0,
                                      words: [.init(word: "Kotlin", said: 2, modelRight: 0, better: 1, worse: 0),
                                              .init(word: "GitHub", said: 3, modelRight: 0, better: 2, worse: 0),
                                              .init(word: "zpool", said: 1, modelRight: 0, better: 0, worse: 0)],
                                      leftOut: [["token", "right"], ["zpool", "unused"], ["Jetson", "worse"]], changes: [])
        #expect(WordMemoryReportView.remembered(report) == t("改对了：GitHub ×2、Kotlin ×1。另外 1 个词也会记住，这些录音里还没用上。",
                                                             "Fixed: GitHub ×2, Kotlin ×1. 1 more words are remembered, not needed in these recordings yet."))
        #expect(WordMemoryReportView.leftOut(report) == t("没记的：1 个本来就常写对；1 个在这些录音里没起作用；Jetson 弊大于利",
                                                          "Left out: 1 already written right; 1 changed nothing in these recordings; Jetson did more harm than good"))
    }

    @Test func hintsAreLeadsAddedOnce() {
        let hints = Hints(sure: "dation → dictation", once: "不许 → push")
        let more = hints.adding([MemoryHint(heard: "八界", word: "八戒"), MemoryHint(heard: "不许", word: "push")])
        #expect(more.sure == "dation → dictation")
        #expect(more.once == "不许 → push；八界 → 八戒")
        #expect(Hints().adding([MemoryHint(heard: "a", word: "b")]).once == "a → b")
        #expect(hints.adding([]) == hints)
    }
}
