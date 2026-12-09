import Testing
@testable import Cadabra

/// Translate into English: corrected first, exactly as without translation, then the corrected sentence translated.
@MainActor
struct EnglishDictationTests {
    struct Failed: Error {}

    @Test func translatesTheCorrectedSentence() async {
        var asked: [String] = [], shown: [String] = []
        let result = await EnglishDictation.make("我用不许发上去", ready: {}, correct: { _ in "我用push发上去" },
                                                 translate: { asked.append($0); return "I pushed it up" },
                                                 translating: { shown.append($0) })
        #expect(asked == ["我用push发上去"])
        #expect(shown == ["我用push发上去"])
        #expect(result == EnglishDictation(corrected: "我用push发上去", translated: "I pushed it up"))
        #expect(result.text(recognized: "我用不许发上去") == "I pushed it up")
        #expect(!EnglishDictation.learnable(translated: result.translated))
    }

    @Test func withoutACorrectionTheRecognizedTextIsTranslated() async {
        var asked: [String] = [], shown: [String] = []
        let result = await EnglishDictation.make("你好", ready: {}, correct: { _ in nil },
                                                 translate: { asked.append($0); return "Hello" },
                                                 translating: { shown.append($0) })
        #expect(asked == ["你好"])
        #expect(shown.isEmpty)
        #expect(result.text(recognized: "你好") == "Hello")
    }

    @Test func aFailedTranslationTypesTheCorrectedChineseAndLearnsFromIt() async {
        let result = await EnglishDictation.make("我用不许发上去", ready: {}, correct: { _ in "我用push发上去" },
                                                 translate: { _ in throw Failed() })
        #expect(result.failed)
        #expect(result.translated == nil)
        #expect(result.text(recognized: "我用不许发上去") == "我用push发上去")
        #expect(EnglishDictation.learnable(translated: result.translated))
    }

    @Test func aModelThatNeverGetsReadyLeavesTheTextAsHeard() async {
        var corrected = false, translated = false
        let result = await EnglishDictation.make("你好", ready: { throw Failed() },
                                                 correct: { _ in corrected = true; return "您好" },
                                                 translate: { _ in translated = true; return "Hello" })
        #expect(!corrected && !translated)
        #expect(result.failed)
        #expect(result.text(recognized: "你好") == "你好")
    }
}
