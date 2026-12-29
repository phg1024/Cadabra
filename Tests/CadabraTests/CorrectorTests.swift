import Testing
@testable import Cadabra

/// The correction model's settings; the model itself is in ModelTests.
struct CorrectorTests {
    // What the model is asked and what of its answer goes through are in the shared cases (Tests/text-cases.json).
    @Test func theWrappersAnswer() {
        #expect(Corrector.answer("<text>我的pi要接显示屏</text>", for: "我的派要接显示屏") == "我的pi要接显示屏")
        #expect(Corrector.answer("<text>拿push打支架</text>", for: "拿ender打支架", keep: ["ender"]) == "拿ender打支架")
        #expect(Corrector.answer("", for: "改完记得不许到远端。") == nil)
        #expect(Corrector.translation("<text>Move it to 4 pm.</text>") == "Move it to 4 pm.")
        #expect(Corrector.translation("帮我把明天的会改到四点") == nil)
        #expect(Corrector.cleanRewrite("“好的，明天见。”") == "好的，明天见。")
    }

    @Test func onlyABigModelIsPutToRest() {
        let gb: UInt64 = 1 << 30
        #expect(!Corrector.rests(modelBytes: 36 * gb, memory: 128 * gb))   // Qwen4 on a 128 GB Mac stays
        #expect(Corrector.rests(modelBytes: 36 * gb, memory: 64 * gb))     // on a 64 GB one it rests
        #expect(Corrector.rests(modelBytes: 21 * gb, memory: 48 * gb))     // and so does Qwen3.6 on 48 GB
        #expect(!Corrector.rests(modelBytes: 3 * gb, memory: 16 * gb))     // the 4B model stays even on 16 GB
    }

    @Test func besideAnAnsweringServerTheBuiltInModelRests() {
        let gb: UInt64 = 1 << 30
        // Loaded while the local server was away, it doesn't stay once the server answers again.
        #expect(Corrector.rests(modelBytes: 36 * gb, memory: 128 * gb, serverAnswering: true))
        #expect(Corrector.rests(modelBytes: 3 * gb, memory: 16 * gb, serverAnswering: true))
        // A server that isn't answering leaves it as before: it is the one doing the correcting.
        #expect(!Corrector.rests(modelBytes: 36 * gb, memory: 128 * gb, serverAnswering: false))
    }

    @Test func theBiggestModelThatFitsIsRecommended() {
        let gb: UInt64 = 1 << 30
        #expect(CorrectionModel.recommended(memory: 128 * gb) == .qwen4A3B)
        #expect(CorrectionModel.recommended(memory: 64 * gb) == .qwen4A3B)
        #expect(CorrectionModel.recommended(memory: 48 * gb) == .qwen36bA3B)
        #expect(CorrectionModel.recommended(memory: 32 * gb) == .qwen4B)
        #expect(CorrectionModel.qwen4A3B.bytes == 36_239_364_384 && CorrectionModel.qwen4A3B.fileName.hasSuffix("-00001-of-00002.gguf"))
    }

    @Test func theOldBigModelChoiceMovesToTheNewOne() {
        #expect(CorrectionModel(saved: "qwen35bA3B") == .qwen36bA3B)
        #expect(CorrectionModel(saved: "qwen4B") == .qwen4B)
        #expect(CorrectionModel(saved: "nonsense") == nil)
    }
}
