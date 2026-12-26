import Foundation
import Testing
@testable import Cadabra

/// Runs the real models; skipped when they aren't on this Mac (./fetch-deps.sh, or the app's Download).
struct SpeechModelTests {
    static let modelDirectory: URL? = {
        let dir = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("models/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17")
        return FileManager.default.fileExists(atPath: dir.appendingPathComponent("model.int8.onnx").path) ? dir : nil
    }()

    @Test(.enabled(if: modelDirectory != nil), arguments: ["zh", "en", "yue", "ja", "ko"])
    func transcribesTheModelsOwnSamples(_ language: String) async throws {
        let engine = ASREngine()
        try await withCheckedThrowingContinuation { (done: CheckedContinuation<Void, Error>) in
            engine.load(modelDirectory: Self.modelDirectory, language: .auto) { error in
                if let error { done.resume(throwing: error) } else { done.resume() }
            }
        }
        let samples = try AudioFile.load16kMono(Self.modelDirectory!.appendingPathComponent("test_wavs/\(language).wav"))
        let transcript = try await engine.transcribe(samples)
        #expect(transcript.text == Self.expected[language])
    }

    /// A long recording is read piece by piece: in one go, 30 s of these samples came back as four words.
    @Test(.enabled(if: modelDirectory != nil))
    func keepsEveryWordOfALongRecording() async throws {
        let engine = ASREngine()
        try await withCheckedThrowingContinuation { (done: CheckedContinuation<Void, Error>) in
            engine.load(modelDirectory: Self.modelDirectory, language: .auto) { error in
                if let error { done.resume(throwing: error) } else { done.resume() }
            }
        }
        let zh = try AudioFile.load16kMono(Self.modelDirectory!.appendingPathComponent("test_wavs/zh.wav"))
        let en = try AudioFile.load16kMono(Self.modelDirectory!.appendingPathComponent("test_wavs/en.wav"))
        let pause = [Float](repeating: 0, count: ASREngine.sampleRate * 2 / 5)
        let once = zh + pause + en + pause
        let text = try await engine.transcribe(once + once + once + once).text   // about 52 s
        #expect(text.components(separatedBy: "9点").count - 1 == 4)
        #expect(text.components(separatedBy: "presented him").count - 1 == 4)
    }

    /// While talking, the recording is recognized again and again from its start; the pieces it has grown past are
    /// read once (`ReadCache`), so each time only the end is read, however long the talk: with the very same words
    /// as reading all of it afresh. Live typing slowed down as the talk went on (1.3 s per read at 90 s).
    @Test(.enabled(if: modelDirectory != nil))
    func aGrowingRecordingReadsOnlyItsEndWithTheSameWords() async throws {
        let engine = ASREngine()
        try await withCheckedThrowingContinuation { (done: CheckedContinuation<Void, Error>) in
            engine.load(modelDirectory: Self.modelDirectory, language: .auto) { error in
                if let error { done.resume(throwing: error) } else { done.resume() }
            }
        }
        let zh = try AudioFile.load16kMono(Self.modelDirectory!.appendingPathComponent("test_wavs/zh.wav"))
        let en = try AudioFile.load16kMono(Self.modelDirectory!.appendingPathComponent("test_wavs/en.wav"))
        let pause = [Float](repeating: 0, count: ASREngine.sampleRate * 2 / 5)
        let once = zh + pause + en + pause
        let all = once + once + once   // about 39 s
        var reused = 0
        for seconds in stride(from: 13.0, through: Double(all.count) / Double(ASREngine.sampleRate), by: 0.8) {
            let samples = Array(all.prefix(Int(seconds * Double(ASREngine.sampleRate))))
            let grown = try await engine.transcribe(samples).text
            reused = max(reused, engine.reusedReads)
            if Int(seconds * 10) % 64 < 8 {   // now and then (each fresh read takes a while): the same as afresh
                let fresh = ASREngine()
                try await withCheckedThrowingContinuation { (done: CheckedContinuation<Void, Error>) in
                    fresh.load(modelDirectory: Self.modelDirectory, language: .auto) { _ in done.resume() }
                }
                #expect(try await fresh.transcribe(samples).text == grown, "at \(seconds) s")
            }
        }
        #expect(reused >= 3)
        // The whole recording, as when the key is let go: the same as afresh, mostly from what was read already.
        let final = try await engine.transcribe(all).text
        #expect(engine.reusedReads >= 3)
        engine.forgetReads()
        #expect(try await engine.transcribe(all).text == final)
        #expect(engine.reusedReads == 0)
        #expect(final.components(separatedBy: "presented him").count - 1 == 3)
    }

    /// What this model gives (the same as sherpa-onnx's own examples).
    static let expected = [
        "zh": "开饭时间早上9点至下午5点。",
        "en": "The tribal chieftain called for the boy and presented him with 50 pieces of code.",
        "yue": "呢几个字都表达唔到我想讲嘅意思。",
        "ja": "うちの中学は弁当制で持っていきない場合は50円の学校販売のパンを買う。",
        "ko": "조금만 생각을 하면서 살면 훨씬 편할 거야.",
    ]
}

/// The correction model on cases that went wrong before. Loads tens of GB, so only with CADABRA_LLM_TESTS=1.
@Suite(.serialized, .enabled(if: ProcessInfo.processInfo.environment["CADABRA_LLM_TESTS"] == "1"))
struct CorrectionModelTests {
    static let corrector: Corrector? = {
        guard let model = CorrectionModel.allCases.first(where: \.isDownloaded),
              (try? Corrector.shared.loadForCommandLine(model)) != nil else { return nil }
        // Freed before llama.cpp's own teardown at exit, which otherwise aborts with Metal still in use.
        atexit { Corrector.shared.shutDown() }
        return Corrector.shared
    }()

    /// Like the app: the learned fixes as hints, their results as vocabulary and as words to keep. An answer
    /// the checks turn down (or none at all) leaves the text as it was, as in the app.
    func correct(_ text: String, fixes: [(String, String, Int)]) async throws -> String {
        let corrector = try #require(Self.corrector, "no correction model downloaded")
        let learned = LearnedFixes(url: nil)
        for (heard, meant, times) in fixes {
            for _ in 0..<times { learned.learn(typed: "说\(heard)了", edited: "说\(meant)了") }
        }
        return (try? await corrector.correct(text, vocabulary: learned.terms.joined(separator: ", "),
                                             learned: learned.hints(for: text), keep: learned.keep(vocabulary: ""))) ?? text
    }

    /// 不许 → push and 对应 → dwin made twice, so they are rules (a fix made once is only a lead, which a model
    /// may pass up: Qwen4 does for 不许 → push).
    static let fixes = [("不许", "push", 2), ("and", "ender", 1), ("有铺", "有push", 1), ("肯贝", "commit", 1), ("对应", "dwin", 2)]
    /// The same, but 对应 → dwin made only once: 对应 is an ordinary word too, and a rule would replace every one.
    static let lead = fixes.map { $0.0 == "对应" ? ($0.0, $0.1, 1) : $0 }

    @Test(arguments: [
        // Heard right; given the other terms the model used to swap it for push.
        ("明天拿ender打一个支架。", "明天拿ender打一个支架。"),
        ("改完记得不许到远端。", "改完记得push到远端。"),
        ("还没有铺到远端的肯贝有几个？", "还没有push到远端的commit有几个？"),
        ("那块对应的屏要用串口来接。", "那块dwin的屏要用串口来接。"),
        ("今天天气不错，我们出去走走吧。", "今天天气不错，我们出去走走吧。"),
    ])
    func correctsLikeTheUserWould(_ text: String, _ expected: String) async throws {
        #expect(try await correct(text, fixes: Self.fixes) == expected)
    }

    @Test func rewritesTheSelectionAsAsked() async throws {
        let corrector = try #require(Self.corrector, "no correction model downloaded")
        let english = try await corrector.rewrite("明天下午三点开会，记得带电脑。", instruction: "翻译成英文", context: nil)
        #expect(english.range(of: "tomorrow", options: .caseInsensitive) != nil)
        #expect(!english.contains { $0.unicodeScalars.contains { $0.properties.isIdeographic } })
        let formal = try await corrector.rewrite("这个bug明天我搞定", instruction: "改得正式一点", context: nil)
        #expect(formal != "这个bug明天我搞定" && !formal.isEmpty)
        let written = try await corrector.rewrite(nil, instruction: "写一句简短的生日祝福", context: FocusContext(before: "妈妈：", after: ""))
        #expect(!written.isEmpty && written.count < 200 && !written.contains("妈妈："))
    }

    /// A name written in the text around the cursor is written the same way; without it, nothing is guessed.
    @Test func usesTheTextAroundTheCursor() async throws {
        let corrector = try #require(Self.corrector, "no correction model downloaded")
        let text = "好的，我已经跟乔纳森说过了。"
        let context = FocusContext(before: "Jonathan: 这个 PR 你看过了吗？\n我：", after: "")
        #expect(try await corrector.correct(text, vocabulary: "", context: context) == "好的，我已经跟Jonathan说过了。")
        #expect(try await corrector.correct(text, vocabulary: "") == text)
    }

    /// The model sometimes puts a learned term in place of an ordinary word that sounds nothing like it
    /// (对应 → 有push, 远端 → dwin); the sound-alike check in `vet` undoes that.
    @Test func leavesOrdinaryWordsThatSoundNothingLikeATerm() async throws {
        // Here 对应 may well be dwin (a serial screen): taught by the user, that's fine; push never is.
        let screen = try await correct("我买的那块对应的串口屏到了吗？", fixes: Self.lead)
        #expect(["我买的那块对应的串口屏到了吗？", "我买的那块dwin的串口屏到了吗？"].contains(screen))
        // 对应 the ordinary word stays when 对应 → dwin was only made once.
        #expect(try await correct("这两列数据要一一对应才行。", fixes: Self.lead) == "这两列数据要一一对应才行。")
    }
}
