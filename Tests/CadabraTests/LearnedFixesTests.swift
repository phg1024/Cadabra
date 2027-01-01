import Foundation
import Testing
@testable import Cadabra

/// What is learned and applied is in the shared cases (Tests/text-cases.json, run by TextCasesTests); these are
/// the app's own parts: the list, its file, and ids and dates kept across a call into the core.
struct LearnedFixesTests {
    let url = FileManager.default.temporaryDirectory.appendingPathComponent("learned-\(UUID().uuidString).json")

    func fix(_ heard: String, _ meant: String, count: Int = LearnedFixes.confirmAt) -> LearnedFix {
        LearnedFix(heard: heard, meant: meant, count: count, lastSeen: Date())
    }

    @Test func learningTheSameFixAgainConfirmsItAndKeepsItsId() {
        let learned = LearnedFixes(url: nil)
        learned.learn(typed: "试试Jaba吧", edited: "试试Java吧")
        let id = learned.fixes.first?.id
        #expect(learned.fixes.map(\.count) == [1])
        #expect(learned.apply("再说一次Jaba") == "再说一次Jaba")   // not confirmed yet
        #expect(learned.applying.isEmpty)
        learned.learn(typed: "Jaba好用", edited: "Java好用")
        #expect(learned.fixes.map(\.count) == [2])
        #expect(learned.fixes.first?.id == id)
        #expect(learned.applying == [id])
        #expect(learned.apply("再说一次Jaba") == "再说一次Java")
        #expect(learned.hints(for: "Jaba") == Hints(sure: "Jaba → Java"))
        #expect(learned.hotwords == ["Java"])
        #expect(learned.keep(vocabulary: "Bambu") == ["Bambu", "Java"])
    }

    @Test func aWordMisheardTwoWaysGoesIntoTheVocabularyOnce() {
        let learned = LearnedFixes(url: nil)
        learned.learn(typed: "请A站帮忙", edited: "请Agent帮忙")
        learned.learn(typed: "两个A证一起", edited: "两个Agent一起")
        #expect(learned.fixes.count == 2)
        #expect(learned.vocabulary("Bambu", for: "好") == "Bambu, Agent")
        #expect(learned.vocabulary("", for: "好") == "Agent")
    }

    @Test func rewordingIsNotLearned() {
        let learned = LearnedFixes(url: nil)
        #expect(learned.learn(typed: "我们用电脑来做", edited: "我们用手机来做").isEmpty)
        #expect(learned.fixes.isEmpty)
    }

    @Test func aFixTellsWhatItIs() {
        #expect(!fix("evaluate", "evaluator").applies)
        #expect(fix("Jaba", "Java").applies)
        #expect(!fix("Jaba", "Java", count: 1).applies)
        #expect(fix("不许", "push").soundsAlike)
        #expect(!fix("电脑", "手机").soundsAlike)
        #expect(fix("有铺", "有push").core == ("铺", "push"))
        #expect(Preferences.terms(in: "Bambu, OrcaSlicer，Kuma\n Ender ") == ["Bambu", "OrcaSlicer", "Kuma", "Ender"])
    }

    @Test func junkLearnedBeforeTheCheckIsCleanedUpWithABackup() throws {
        defer {
            try? FileManager.default.removeItem(at: url)
            try? FileManager.default.removeItem(at: url.deletingPathExtension().appendingPathExtension("before-cleanup.json"))
        }
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        let push = fix("不许", "push")
        try encoder.encode([fix("电脑", "手机"), push]).write(to: url)
        let learned = LearnedFixes(url: url)
        #expect(learned.fixes.map(\.meant) == ["push"])
        #expect(learned.fixes.map(\.id) == [push.id])
        #expect(learned.applying == [push.id])
        #expect(FileManager.default.fileExists(atPath: url.deletingPathExtension().appendingPathExtension("before-cleanup.json").path))
    }

    @Test func fixesSurviveARestart() throws {
        defer { try? FileManager.default.removeItem(at: url) }
        let learned = LearnedFixes(url: url)
        learned.learn(typed: "试试dation吧", edited: "试试dictation吧")
        Storage.flush()
        let reloaded = LearnedFixes(url: url)
        #expect(reloaded.fixes.map(\.heard) == ["dation"])
        #expect(reloaded.fixes.map(\.meant) == ["dictation"])
        #expect(reloaded.fixes.map(\.id) == learned.fixes.map(\.id))
        let permissions = try FileManager.default.attributesOfItem(atPath: url.path)[.posixPermissions] as? Int
        #expect(permissions == 0o600)
    }

    @Test func deleteAndClear() {
        let learned = LearnedFixes(url: nil)
        learned.learn(typed: "试试dation吧", edited: "试试dictation吧")
        learned.learn(typed: "记得不许上去", edited: "记得push上去")
        learned.delete(learned.fixes[0])
        #expect(learned.fixes.map(\.meant) == ["push"])
        learned.clear()
        #expect(learned.fixes.isEmpty)
    }
}
