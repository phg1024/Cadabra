import Testing
@testable import Cadabra

/// The checks around the language model's answer; the model itself is in ModelTests.
struct CorrectorTests {
    @Test func vetUndoesTranslatingEnglish() {
        #expect(Corrector.vet("Eruption", "喷发") == "Eruption")
        #expect(Corrector.vet("派", "pi") == "pi")
        #expect(Corrector.vet("dation", "dictation") == "dictation")
    }

    @Test func wordsAddedOutOfNothingAreUndone() {
        #expect(Corrector.vet("", "上一句话。") == "")
        #expect(Corrector.vet("", "，") == "，")   // punctuation may be added
        let text = "这个功能下周再上线，先把文档写完。"
        #expect(Corrector.answer("上一句话。" + text, for: text) == text)   // the text before the cursor, copied in
    }

    @Test func vetUndoesSwapsThatDontSoundAlike() {
        #expect(Corrector.vet("拳头", "苹果") == "拳头")        // a term the model likes, not a mishearing
        #expect(Corrector.vet("engine", "model") == "engine")
        #expect(Corrector.vet("时现", "系统") == "系统")
        #expect(Corrector.vet("肯贝", "commit") == "commit")   // English heard as Chinese
        #expect(Corrector.vet("四", "4") == "4")
        #expect(Corrector.vet("github", "GitHub") == "GitHub")
    }

    @Test func vetUndoesSpacingChanges() {
        #expect(Corrector.vet(" ", "  ") == " ")
        #expect(Corrector.vet("", " ") == "")
        #expect(Corrector.vet("派", " pi ") == "pi")
        #expect(Corrector.vet(" 派", " pi") == " pi")
    }

    @Test func respaceDropsSpacesBetweenChineseAndEnglish() {
        #expect(Corrector.respace("用 pi 打印", like: "用派打印") == "用pi打印")
        #expect(Corrector.respace("用 3D 打印", like: "用3D打印") == "用3D打印")
    }

    @Test func respaceKeepsSpacesTheRecognizerHad() {
        #expect(Corrector.respace("用 pi 打印", like: "用 pi 打印") == "用 pi 打印")
        #expect(Corrector.respace("hello world", like: "hello word") == "hello world")
    }

    @Test func answerStripsThinkingAndTags() {
        #expect(Corrector.answer("<think>\n\n</think>\n\n<text>我的pi要接显示屏</text>", for: "我的派要接显示屏") == "我的pi要接显示屏")
    }

    @Test func answerKeepsEnglishTheModelTranslated() {
        #expect(Corrector.answer("<text>火山喷发了吗</text>", for: "火山Eruption了吗") == "火山Eruption了吗")
    }

    @Test func answerDropsWhatTheModelSaysAroundIt() {
        // The chatter is words added out of nothing, so it goes; the fix inside stays.
        #expect(Corrector.answer("好的，以下是修改后的文字：改完记得push到远端。如果还有其他需要请告诉我。",
                                 for: "改完记得不许到远端。") == "改完记得push到远端。")
        #expect(Corrector.answer("", for: "改完记得不许到远端。") == nil)
    }

    @Test func wordsTakenOutAreKeptUnlessTheyWereAStutter() {
        #expect(Corrector.answer("他特别喜欢，有成就感。", for: "他特别喜欢，特别有成就感。") == "他特别喜欢，特别有成就感。")
        #expect(Corrector.answer("还打开了电脑，惊呆。", for: "还打开了电脑，惊呆了。") == "还打开了电脑，惊呆了。")
        #expect(Corrector.answer("你让他重新画了吗？", for: "你让你让他重新画了吗？") == "你让他重新画了吗？")
        #expect(Corrector.answer("把英文改一下", for: "把英英文改一下") == "把英文改一下")
        #expect(Corrector.answer("check the log", for: "check the the log") == "check the log")
        #expect(Corrector.answer("好的，就这样", for: "好的就这样") == "好的，就这样")   // punctuation may still go in
    }

    @Test func answerKeepsTheUsersTermsWhereTheyWere() {
        let keep = ["ender", "push", "commit"]
        #expect(Corrector.answer("<text>拿push打支架</text>", for: "拿ender打支架", keep: keep) == "拿ender打支架")
        #expect(Corrector.answer("<text>拿Ender打支架</text>", for: "拿ender打支架", keep: keep) == "拿Ender打支架")
        #expect(Corrector.answer("<text>改完记得push到远端</text>", for: "改完记得不许到远端", keep: keep) == "改完记得push到远端")
        #expect(Corrector.answer("<text>用dwin的屏</text>", for: "用对应的屏", keep: ["dwin"]) == "用dwin的屏")
    }

    @Test func answerCountsEnglishWordsAsWordsNotLetters() {
        #expect(Corrector.answer("还没有 push 到远端的 commit 有几个？", for: "还没有铺到远端的肯贝有几个？") == "还没有push到远端的commit有几个？")
    }

    @Test func answerAllowsShortPhrasesSomeSlack() {
        #expect(Corrector.answer("Aloha!", for: "啊lo下。") == "Aloha!")
    }

    @Test func rewriteAnswersLoseWrappers() {
        #expect(Corrector.cleanRewrite("<think>\n\n</think>\n\nSee you at 3.") == "See you at 3.")
        #expect(Corrector.cleanRewrite("```markdown\n- one\n- two\n```") == "- one\n- two")
        #expect(Corrector.cleanRewrite("“好的，明天见。”") == "好的，明天见。")
        #expect(Corrector.cleanRewrite("\"a\" and \"b\"") == "\"a\" and \"b\"")   // not one quote around it all
        #expect(Corrector.cleanRewrite("<文字>改好了</文字>") == "改好了")
    }

    @Test func translationIsEnglishOrNothing() {
        #expect(Corrector.translation("<think>\n\n</think>\n\n<text>Move tomorrow's meeting to 4 pm.</text>") == "Move tomorrow's meeting to 4 pm.")
        #expect(Corrector.translation("“Ask Peter to bring the projector.”") == "Ask Peter to bring the projector.")
        #expect(Corrector.translation("Tell 张伟 the build is green.") == "Tell 张伟 the build is green.")   // a name left as written
        #expect(Corrector.translation("帮我把明天的会改到四点") == nil)   // not translated
        #expect(Corrector.translation("   ") == nil)
    }

    @Test func onlyABigModelIsPutToRest() {
        let gb: UInt64 = 1 << 30
        #expect(!Corrector.rests(modelBytes: 36 * gb, memory: 128 * gb))   // Qwen4 on a 128 GB Mac stays
        #expect(Corrector.rests(modelBytes: 36 * gb, memory: 64 * gb))     // on a 64 GB one it rests
        #expect(Corrector.rests(modelBytes: 21 * gb, memory: 48 * gb))     // and so does Qwen3.6 on 48 GB
        #expect(!Corrector.rests(modelBytes: 3 * gb, memory: 16 * gb))     // the 4B model stays even on 16 GB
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
