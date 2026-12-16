import Foundation
import Testing
@testable import Cadabra

/// Right after the key, the recording bar showed (or typed) a word nobody said, "Yeah." most often: the model
/// writes one over silence or breath, though unsurely. The bar now waits for a reading it is sure enough of.
struct PreviewSurenessTests {
    /// Frames of (token, probability): the rest of each frame's probability goes to the blank.
    static func scores(_ frames: [(Int, Float)], vocabulary: Int = 4) -> SenseVoiceNet.Scores {
        var logp: [Float] = []
        for (token, p) in frames {
            var row = [Float](repeating: log(1e-6), count: vocabulary)
            row[token] = log(p)
            if token != SenseVoiceNet.blank { row[SenseVoiceNet.blank] = log(max(1e-6, (1 - p) / 2)) }
            logp += row
        }
        return SenseVoiceNet.Scores(logp: logp, frames: frames.count, vocabulary: vocabulary)
    }

    @Test func surenessIsTakenOncePerWrittenToken() {
        // blank, token 1 (twice: one token), blank, token 2, token 1
        let s = Self.scores([(0, 0.9), (1, 0.9), (1, 0.95), (0, 0.8), (2, 0.5), (1, 0.7)])
        let sure = SenseVoiceNet.sureness(s)
        #expect(sure.count == 3)
        #expect(abs(sure[0] - 0.9) < 1e-4 && abs(sure[1] - 0.5) < 1e-4 && abs(sure[2] - 0.7) < 1e-4)
        #expect(abs(SenseVoiceNet.confidence(s) - 0.7) < 1e-4)
        #expect(SenseVoiceNet.confidence(Self.scores([(0, 0.99), (0, 0.99)])) == 0)
    }

    static func reading(_ text: String, _ confidence: Float, seconds: Double = 0.8) -> Transcript {
        Transcript(text: text, duration: seconds, latency: 0, confidence: confidence)
    }

    @Test func anUnsureFirstWordIsHeldBack() {
        #expect(!AppModel.showsPreview(Self.reading("Yeah.", 0.55), started: false))
        #expect(!AppModel.showsPreview(Self.reading("嗯。", 0.6), started: false))
        #expect(AppModel.showsPreview(Self.reading("你去看一下", 0.87), started: false))
    }

    @Test func nothingIsShownForPunctuationAlone() {
        #expect(!AppModel.showsPreview(Self.reading("。", 0.95), started: false))
        #expect(!AppModel.showsPreview(Self.reading(" . ", 0.95), started: false))
    }

    @Test func lessIsAskedAsTheRecordingGoesOn() {
        #expect(!AppModel.showsPreview(Self.reading("开饭时间", 0.72), started: false))
        #expect(AppModel.showsPreview(Self.reading("开饭时间", 0.72, seconds: 1.6), started: false))
        #expect(AppModel.showsPreview(Self.reading("开饭时间", 0.65, seconds: 2.4), started: false))
        #expect(!AppModel.showsPreview(Self.reading("Yeah.", 0.5, seconds: 2.4), started: false))
    }

    @Test func onceStartedEveryReadingIsShown() {
        #expect(AppModel.showsPreview(Self.reading("你去看一下 yeah", 0.4), started: true))
    }
}

/// The same on the real model, with brown noise standing in for the moment of breath after the key.
struct PreviewSurenessModelTests {
    static let net: SenseVoiceNet? = SpeechModelTests.modelDirectory.flatMap { try? SenseVoiceNet(modelDirectory: $0) }

    static func brownNoise(seconds: Double, level: Float) -> [Float] {
        var state: UInt64 = 0x9E3779B97F4A7C15, walk: Float = 0
        var out: [Float] = []
        for _ in 0..<Int(seconds * Double(ASREngine.sampleRate)) {
            state = state &* 6364136223846793005 &+ 1442695040888963407
            walk = walk * 0.995 + (Float(state >> 40) / Float(1 << 24) - 0.5)
            out.append(walk)
        }
        let rms = sqrt(out.reduce(0) { $0 + $1 * $1 } / Float(out.count))
        return out.map { $0 / rms * level }
    }

    @Test(.enabled(if: net != nil)) func noiseReadsAsAWordButUnsurely() throws {
        let scores = try Self.net!.scores(Self.brownNoise(seconds: 0.8, level: 0.005), language: "auto")
        let text = Self.net!.text(SenseVoiceNet.greedy(scores)).trimmingCharacters(in: .whitespaces)
        #expect(!text.trimmingCharacters(in: .punctuationCharacters).isEmpty)   // it does make up a word
        #expect(!AppModel.showsPreview(Transcript(text: text, duration: 0.8, latency: 0,
                                                  confidence: SenseVoiceNet.confidence(scores)), started: false))
    }

    @Test(.enabled(if: net != nil), arguments: ["zh", "en", "yue", "ja", "ko"])
    func speechIsShown(_ language: String) throws {
        let samples = try AudioFile.load16kMono(SpeechModelTests.modelDirectory!.appendingPathComponent("test_wavs/\(language).wav"))
        let scores = try Self.net!.scores(samples, language: "auto")
        let reading = Transcript(text: Self.net!.text(SenseVoiceNet.greedy(scores)), duration: Double(samples.count) / 16000,
                                 latency: 0, confidence: SenseVoiceNet.confidence(scores))
        #expect(AppModel.showsPreview(reading, started: false))
    }
}
