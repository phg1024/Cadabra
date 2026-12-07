using System.Text.Json;
using Xunit;

namespace Cadabra.Tests;

// Ported from the Mac version's tests (Tests/CadabraTests), same cases and expectations.

public class LearnedFixesTests
{
    static LearnedFix Fix(string heard, string meant, int count = LearnedFixes.ConfirmAt) =>
        new() { Heard = heard, Meant = meant, Count = count, LastSeen = DateTime.UtcNow };

    static string TempFile() => Path.Combine(Path.GetTempPath(), $"learned-{Guid.NewGuid()}.json");

    [Fact]
    public void LearningTheSameFixAgainConfirmsIt()
    {
        var learned = new LearnedFixes(null);
        learned.Learn("试试Jaba吧", "试试Java吧");
        Assert.Equal(new[] { 1 }, learned.Fixes.Select(f => f.Count));
        Assert.Equal("再说一次Jaba", learned.Apply("再说一次Jaba"));
        learned.Learn("Jaba好用", "Java好用");
        Assert.Equal(new[] { 2 }, learned.Fixes.Select(f => f.Count));
        Assert.Equal("再说一次Java", learned.Apply("再说一次Jaba"));
    }

    [Fact]
    public void AFixMadeInHistoryIsConfirmedAtOnce()
    {
        var learned = new LearnedFixes(null);
        learned.Learn("用不许", "用push", LearnedFixes.ConfirmAt);
        Assert.True(learned.Fixes[0].Confirmed);
    }

    [Fact]
    public void ChangingYourMindDropsTheOppositeFix()
    {
        var learned = new LearnedFixes(null);
        learned.Learn("问杰森一下", "问JSON一下");
        learned.Learn("问JSON一下", "问杰森一下");
        Assert.Equal(new[] { "JSON → 杰森" }, learned.Fixes.Select(f => $"{f.Heard} → {f.Meant}"));
    }

    [Fact]
    public void RewordingIsNotLearned()
    {
        var learned = new LearnedFixes(null);
        learned.Learn("我们用电脑来做", "我们用手机来做");
        learned.Learn("OK", "Sure");
        learned.Learn("the engine is slow", "the model is slow");
        Assert.Empty(learned.Fixes);
        learned.Learn("问派森吧", "问Python吧");
        Assert.Equal(new[] { "Python" }, learned.Fixes.Select(f => f.Meant));
    }

    [Fact]
    public void APlainEnglishWordIsOnlyAHint()
    {
        Assert.False(Fix("evaluate", "evaluator").Applies);
        Assert.True(Fix("Jaba", "Java").Applies);
        var learned = new LearnedFixes(null);
        learned.Learn("the evaluate run", "the evaluator run", LearnedFixes.ConfirmAt);
        Assert.Equal("the evaluate run", learned.Apply("the evaluate run"));
    }

    [Fact]
    public void JunkLearnedBeforeTheCheckIsCleanedUpWithABackup()
    {
        var path = TempFile();
        var aside = Path.ChangeExtension(path, "before-cleanup.json");
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { Fix("电脑", "手机"), Fix("不许", "push") }, Storage.Json));
            var learned = new LearnedFixes(path);
            Assert.Equal(new[] { "push" }, learned.Fixes.Select(f => f.Meant));
            Assert.True(File.Exists(aside));
        }
        finally { File.Delete(path); File.Delete(aside); }
    }

    [Fact]
    public void ReadsTheMacsFile()
    {
        var path = TempFile();
        try
        {
            File.WriteAllText(path, """
                [
                  { "count" : 3, "heard" : "不许", "id" : "0B5B6F66-3A3F-4C38-9E7E-2D8C1B7A9F10", "lastSeen" : "2026-11-24T08:01:02Z", "meant" : "push" }
                ]
                """);
            var learned = new LearnedFixes(path);
            var fix = Assert.Single(learned.Fixes);
            Assert.Equal(3, fix.Count);
            Assert.Equal(new DateTime(2026, 11, 24, 8, 1, 2, DateTimeKind.Utc), fix.LastSeen);
            Assert.Equal("用push", learned.Apply("用不许"));
            var written = JsonSerializer.Serialize(learned.Fixes, Storage.Json);
            Assert.Contains("\"id\": \"0B5B6F66-3A3F-4C38-9E7E-2D8C1B7A9F10\"", written);
            Assert.Contains("\"lastSeen\": \"2026-11-24T08:01:02Z\"", written);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void EnglishFixesReplaceWholeWordsInAnyCase()
    {
        var fixes = new[] { Fix("deline", "Deline") };
        Assert.Equal("Deline and Deline", LearnedFixes.Apply(fixes, "DELINE and deline"));
        Assert.Equal("delineate", LearnedFixes.Apply(fixes, "delineate"));
        Assert.Equal("去Deline吧", LearnedFixes.Apply(fixes, "去deline吧"));
    }

    [Fact] public void ChineseFixesReplaceEveryOccurrence() => Assert.Equal("键盘和pi，鼠标和pi", LearnedFixes.Apply([Fix("和派", "和pi")], "键盘和派，鼠标和派"));
    [Fact] public void LongerFixesGoFirst() => Assert.Equal("Raspberry Pi和pi", LearnedFixes.Apply([Fix("派", "pi"), Fix("树莓派", "Raspberry Pi")], "树莓派和派"));
    [Fact] public void ReplacementTextIsLiteral() => Assert.Equal("one $1", LearnedFixes.Apply([Fix("dollar", "$1")], "one dollar"));

    [Fact]
    public void HintsPutFixesForThisTextFirst()
    {
        var learned = new LearnedFixes(null);
        learned.Learn("试试dation吧", "试试dictation吧", 5);
        learned.Learn("记得不许上去", "记得push上去");
        Assert.Equal(new Hints("dation → dictation", "不许 → push"), learned.HintsFor("可以不许吗"));
        Assert.Equal(new Hints(Once: "不许 → push"), learned.HintsFor("可以不许吗", 1));
        learned.Learn("记得不许上去", "记得push上去");
        Assert.Equal(new Hints("不许 → push；dation → dictation"), learned.HintsFor("可以不许吗"));
        Assert.Equal(new[] { "dictation", "push" }, learned.Terms);
    }

    [Fact]
    public void KeepIsVocabularyAndTermsButNotWhatAFixChanges()
    {
        var learned = new LearnedFixes(null);
        learned.Learn("记得不许上去", "记得push上去");
        learned.Learn("拿push打支架", "拿pushes打支架");
        Assert.Equal(new[] { "Bambu", "OrcaSlicer", "Kuma", "Ender", "pushes" }, learned.Keep("Bambu, OrcaSlicer，Kuma\n Ender "));
        Assert.Equal(new[] { "pushes" }, learned.Keep(""));
    }

    [Fact]
    public void ContainsTerm()
    {
        Assert.True(TextDiff.Contains("拿Ender打支架", "ender"));
        Assert.False(TextDiff.Contains("rendering", "ender"));
        Assert.True(TextDiff.Contains("接上dwin的屏", "dwin"));
        Assert.True(TextDiff.Contains("把板清了", "板"));
    }

    [Fact]
    public void TermsLeaveOutTheNeighbourKeptForContext()
    {
        var learned = new LearnedFixes(null);
        learned.Learn("昨天没有铺过去", "昨天没有push过去");
        learned.Learn("问派森吧", "问Python吧");
        Assert.Equal(new[] { "有铺", "派森" }, learned.Fixes.Select(f => f.Heard));
        Assert.Equal(new[] { "push", "Python" }, learned.Terms);
        Assert.Equal(new[] { "push", "Python" }, learned.Keep(""));
        Assert.Equal(("铺", "push"), learned.Fixes[0].Core);
        Assert.Equal(("dation", "dictation"), Fix("dation", "dictation", 1).Core);
        Assert.Equal(("The Luga Halla", "beluga Halluga"), Fix("The Luga Halla", "beluga Halluga", 1).Core);
    }

    [Fact]
    public void FixesSurviveARestart()
    {
        var path = TempFile();
        try
        {
            var learned = new LearnedFixes(path);
            learned.Learn("试试dation吧", "试试dictation吧");
            Storage.Flush();
            var reloaded = new LearnedFixes(path);
            Assert.Equal(new[] { "dation" }, reloaded.Fixes.Select(f => f.Heard));
            Assert.Equal(new[] { "dictation" }, reloaded.Fixes.Select(f => f.Meant));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void DeleteAndClear()
    {
        var learned = new LearnedFixes(null);
        learned.Learn("试试dation吧", "试试dictation吧");
        learned.Learn("记得不许上去", "记得push上去");
        learned.Delete(learned.Fixes[0].Id);
        Assert.Equal(new[] { "push" }, learned.Fixes.Select(f => f.Meant));
        learned.Clear();
        Assert.Empty(learned.Fixes);
    }

    [Fact]
    public void LearnedHotwordsAreTheEnglishWordsCorrectedTo()
    {
        var learned = new LearnedFixes(null);
        learned.Learn("有铺上去", "有push上去");
        learned.Learn("问派森吧", "问Python吧");
        learned.Learn("放在这件桌上", "放在这边桌上");
        Assert.Equal(new HashSet<string> { "push", "Python" }, learned.Hotwords.ToHashSet());
    }
}

public class CorrectorTests
{
    [Fact]
    public void VetUndoesTranslatingEnglish()
    {
        Assert.Equal("Eruption", Corrector.Vet("Eruption", "喷发"));
        Assert.Equal("pi", Corrector.Vet("派", "pi"));
        Assert.Equal("dictation", Corrector.Vet("dation", "dictation"));
    }

    [Fact]
    public void WordsAddedOutOfNothingAreUndone()
    {
        Assert.Equal("", Corrector.Vet("", "上一句话。"));
        Assert.Equal("，", Corrector.Vet("", "，"));
        var text = "这个功能下周再上线，先把文档写完。";
        Assert.Equal(text, Corrector.Answer("上一句话。" + text, text));
    }

    [Fact]
    public void VetUndoesSwapsThatDontSoundAlike()
    {
        Assert.Equal("拳头", Corrector.Vet("拳头", "苹果"));
        Assert.Equal("engine", Corrector.Vet("engine", "model"));
        Assert.Equal("系统", Corrector.Vet("时现", "系统"));
        Assert.Equal("commit", Corrector.Vet("肯贝", "commit"));
        Assert.Equal("4", Corrector.Vet("四", "4"));
        Assert.Equal("GitHub", Corrector.Vet("github", "GitHub"));
    }

    [Fact]
    public void VetUndoesSpacingChanges()
    {
        Assert.Equal(" ", Corrector.Vet(" ", "  "));
        Assert.Equal("", Corrector.Vet("", " "));
        Assert.Equal("pi", Corrector.Vet("派", " pi "));
        Assert.Equal(" pi", Corrector.Vet(" 派", " pi"));
    }

    [Fact]
    public void RespaceDropsSpacesBetweenChineseAndEnglish()
    {
        Assert.Equal("用pi打印", Corrector.Respace("用 pi 打印", "用派打印"));
        Assert.Equal("用3D打印", Corrector.Respace("用 3D 打印", "用3D打印"));
    }

    [Fact]
    public void RespaceKeepsSpacesTheRecognizerHad()
    {
        Assert.Equal("用 pi 打印", Corrector.Respace("用 pi 打印", "用 pi 打印"));
        Assert.Equal("hello world", Corrector.Respace("hello world", "hello word"));
    }

    [Fact] public void AnswerStripsThinkingAndTags() => Assert.Equal("我的pi要接显示屏", Corrector.Answer("<think>\n\n</think>\n\n<text>我的pi要接显示屏</text>", "我的派要接显示屏"));
    [Fact] public void AnswerKeepsEnglishTheModelTranslated() => Assert.Equal("火山Eruption了吗", Corrector.Answer("<text>火山喷发了吗</text>", "火山Eruption了吗"));

    [Fact]
    public void AnswerDropsWhatTheModelSaysAroundIt()
    {
        Assert.Equal("改完记得push到远端。", Corrector.Answer("好的，以下是修改后的文字：改完记得push到远端。如果还有其他需要请告诉我。", "改完记得不许到远端。"));
        Assert.Null(Corrector.Answer("", "改完记得不许到远端。"));
    }

    [Fact]
    public void WordsTakenOutAreKeptUnlessTheyWereAStutter()
    {
        Assert.Equal("他特别喜欢，特别有成就感。", Corrector.Answer("他特别喜欢，有成就感。", "他特别喜欢，特别有成就感。"));
        Assert.Equal("还打开了电脑，惊呆了。", Corrector.Answer("还打开了电脑，惊呆。", "还打开了电脑，惊呆了。"));
        Assert.Equal("你让他重新画了吗？", Corrector.Answer("你让他重新画了吗？", "你让你让他重新画了吗？"));
        Assert.Equal("把英文改一下", Corrector.Answer("把英文改一下", "把英英文改一下"));
        Assert.Equal("check the log", Corrector.Answer("check the log", "check the the log"));
        Assert.Equal("好的，就这样", Corrector.Answer("好的，就这样", "好的就这样"));
    }

    [Fact]
    public void AnswerKeepsTheUsersTermsWhereTheyWere()
    {
        string[] keep = ["ender", "push", "commit"];
        Assert.Equal("拿ender打支架", Corrector.Answer("<text>拿push打支架</text>", "拿ender打支架", keep));
        Assert.Equal("拿Ender打支架", Corrector.Answer("<text>拿Ender打支架</text>", "拿ender打支架", keep));
        Assert.Equal("改完记得push到远端", Corrector.Answer("<text>改完记得push到远端</text>", "改完记得不许到远端", keep));
        Assert.Equal("用dwin的屏", Corrector.Answer("<text>用dwin的屏</text>", "用对应的屏", ["dwin"]));
    }

    [Fact]
    public void AnswerCountsEnglishWordsAsWordsNotLetters() =>
        Assert.Equal("还没有push到远端的commit有几个？", Corrector.Answer("还没有 push 到远端的 commit 有几个？", "还没有铺到远端的肯贝有几个？"));

    [Fact] public void AnswerAllowsShortPhrasesSomeSlack() => Assert.Equal("Aloha!", Corrector.Answer("Aloha!", "啊lo下。"));

    [Fact]
    public void OnlyABigModelIsPutToRest()
    {
        const ulong gb = 1UL << 30;
        Assert.False(Corrector.Rests(36 * gb, 128 * gb));
        Assert.True(Corrector.Rests(36 * gb, 64 * gb));
        Assert.True(Corrector.Rests(21 * gb, 48 * gb));
        Assert.False(Corrector.Rests(3 * gb, 16 * gb));
    }

    [Fact]
    public void ThePromptCarriesTheHintsAndTheContext()
    {
        var prompt = Corrector.SystemPrompt("Bambu", new Hints("不许 → push", "模型 → 波形"), new FocusContext("你看看", "吧"));
        Assert.Contains("说话人常用的词：Bambu", prompt);
        Assert.Contains("照着改：不许 → push", prompt);
        Assert.Contains("仅供参考", prompt);
        Assert.Contains("你看看⟨光标⟩吧", prompt);
        Assert.DoesNotContain("仅供参考", Corrector.SystemPrompt("", new Hints("a → b"), null));
        Assert.DoesNotContain("改过", Corrector.SystemPrompt("", default, null));   // no hints at all
    }
}

public class RewriteTests
{
    [Fact]
    public void CleanRewriteLeavesJustTheText()
    {
        Assert.Equal("See you at 3.", Corrector.CleanRewrite("<think>\n\n</think>\n\nSee you at 3."));
        Assert.Equal("- one\n- two", Corrector.CleanRewrite("```markdown\n- one\n- two\n```"));
        Assert.Equal("好的，明天见。", Corrector.CleanRewrite("“好的，明天见。”"));
        Assert.Equal("\"a\" and \"b\"", Corrector.CleanRewrite("\"a\" and \"b\""));   // not one quote around it all
        Assert.Equal("改好了", Corrector.CleanRewrite("<文字>改好了</文字>"));
    }

    [Fact]
    public void TranslationIsEnglishOrNothing()
    {
        Assert.Equal("Move tomorrow's meeting to 4 pm.", Corrector.Translation("<think>\n\n</think>\n\n<text>Move tomorrow's meeting to 4 pm.</text>"));
        Assert.Equal("Ask Peter to bring the projector.", Corrector.Translation("“Ask Peter to bring the projector.”"));
        Assert.Equal("Tell 张伟 the build is green.", Corrector.Translation("Tell 张伟 the build is green."));   // a name left as written
        Assert.Null(Corrector.Translation("帮我把明天的会改到四点"));   // not translated
        Assert.Null(Corrector.Translation("   "));
    }
}

public class CorrectionModelTests
{
    [Fact]
    public void TheBiggestModelThatFitsIsRecommended()
    {
        const ulong GB = 1UL << 30;
        Assert.Equal(CorrectionModel.Qwen4A3B, CorrectionModels.RecommendedFor(128 * GB));
        Assert.Equal(CorrectionModel.Qwen4A3B, CorrectionModels.RecommendedFor(64 * GB));
        Assert.Equal(CorrectionModel.Qwen36bA3B, CorrectionModels.RecommendedFor(48 * GB));
        Assert.Equal(CorrectionModel.Qwen4B, CorrectionModels.RecommendedFor(32 * GB));
    }

    [Fact]
    public void QwenFourIsTwoFilesLoadedFromTheFirst()
    {
        Assert.Equal(36_239_364_384, CorrectionModel.Qwen4A3B.Bytes());
        Assert.EndsWith("-00001-of-00002.gguf", CorrectionModel.Qwen4A3B.FileName());
        Assert.Equal(CorrectionModel.Qwen4A3B.Parts()[1].Name, GgufInfo.SplitPath(CorrectionModel.Qwen4A3B.FileName(), 2, 2));
        Assert.Contains("/UD-Q4_K_XL/", CorrectionModel.Qwen4A3B.Url(CorrectionModel.Qwen4A3B.Parts()[1]).AbsolutePath);
    }

    [Fact]
    public void QwenFourPromptTurnsThinkingOff()
    {
        var prompt = Corrector.QwenFourPrompt("SYS", "USER");
        Assert.StartsWith("<|im_start|>system\nReasoning effort is set to off.<|im_end|>\n<|im_start|>system\nSYS<|im_end|>", prompt);
        Assert.EndsWith("<|im_start|>assistant\n<think></think>", prompt);
    }

    [Fact]
    public void TheSavedChoiceIsReadByName()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cadabra-model-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{ \"correctionModel\": \"qwen36bA3B\" }");
            Assert.Equal(CorrectionModel.Qwen36bA3B, Preferences.Load(path).CorrectionModel);
            File.WriteAllText(path, "{ \"correctionModel\": \"qwen4A3B\" }");
            Assert.Equal(CorrectionModel.Qwen4A3B, Preferences.Load(path).CorrectionModel);
        }
        finally { File.Delete(path); }
    }
}

public class ModelFitTests
{
    static void Str(BinaryWriter w, string s) { var b = System.Text.Encoding.UTF8.GetBytes(s); w.Write((ulong)b.Length); w.Write(b); }

    /// <summary>A GGUF header with a few keys of each kind the reader has to step over, and no tensors.</summary>
    static string FakeModel(string dir, string name, int splits)
    {
        var path = Path.Combine(dir, name);
        using var w = new BinaryWriter(File.Create(path));
        w.Write(0x46554747u); w.Write(3u); w.Write(0ul); w.Write(7ul);
        Str(w, "general.architecture"); w.Write(8u); Str(w, "qwen35moe");
        Str(w, "tokenizer.ggml.tokens"); w.Write(9u); w.Write(8u); w.Write(3ul); Str(w, "a"); Str(w, "b"); Str(w, "c");
        Str(w, "tokenizer.ggml.scores"); w.Write(9u); w.Write(6u); w.Write(2ul); w.Write(1f); w.Write(2f);
        Str(w, "qwen35moe.rope.freq_base"); w.Write(6u); w.Write(1e6f);
        Str(w, "qwen35moe.block_count"); w.Write(4u); w.Write(40u);
        Str(w, "qwen35moe.expert_count"); w.Write(4u); w.Write(256u);
        Str(w, "split.count"); w.Write(2u); w.Write((ushort)splits);
        w.Write(new byte[1000]);
        return path;
    }

    [Fact]
    public void ReadsTheHeaderAndCountsEverySplitFile()
    {
        var dir = Directory.CreateTempSubdirectory("gguf").FullName;
        try
        {
            var first = FakeModel(dir, "m-00001-of-00002.gguf", 2);
            File.WriteAllBytes(Path.Combine(dir, "m-00002-of-00002.gguf"), new byte[5000]);
            var info = GgufInfo.Read(first)!;
            Assert.Equal("qwen35moe", info.Architecture);
            Assert.Equal(40, info.Blocks);
            Assert.True(info.IsMixtureOfExperts);
            Assert.Equal(new FileInfo(first).Length + 5000, info.Bytes);
            Assert.Null(GgufInfo.Read(Path.Combine(dir, "m-00002-of-00002.gguf")));   // not a header
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void PlansFitTheModelToTheGpu()
    {
        const long GB = 1L << 30;
        var moe = new GgufInfo("qwen35moe", 40, 256, 22 * GB);
        var dense = new GgufInfo("qwen35", 32, 0, 3 * GB);
        Assert.Equal([new LoadPlan(0, false)], LoadPlan.For(moe, 0));                       // no GPU
        Assert.Equal([new LoadPlan(-1, false), new LoadPlan(31, false), new LoadPlan(0, false)], LoadPlan.For(dense, 16 * GB));
        Assert.Equal([new LoadPlan(-1, true), new LoadPlan(26, false), new LoadPlan(0, false)], LoadPlan.For(moe, 16 * GB));
        Assert.Equal([new LoadPlan(-1, false), new LoadPlan(-1, true), new LoadPlan(39, false), new LoadPlan(0, false)], LoadPlan.For(moe, 32 * GB));
        Assert.Equal([new LoadPlan(-1, false), new LoadPlan(0, false)], LoadPlan.For(null, 8 * GB));   // unreadable header: try it all
    }
}

public class PreferencesTests
{
    [Fact]
    public void TheRewriteKeyIsOnByDefaultAndNeverTheDictationKey()
    {
        var prefs = new Preferences();
        Assert.Equal(Hotkey.RightCtrl, prefs.RewriteKey);
        Assert.Equal(LivePreview.Field, prefs.LivePreview);
        prefs.Hotkey = Hotkey.RightCtrl;
        Assert.Null(prefs.RewriteKey);
    }

    [Fact]
    public void TurningTheRewriteKeyOffIsRemembered()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cadabra-prefs-{Guid.NewGuid():N}.json");
        try
        {
            new Preferences { EditHotkey = null, LivePreview = LivePreview.Bar }.Save(path);
            Storage.Flush();
            var json = File.ReadAllText(path);
            Assert.Contains("\"editHotkey\": null", json);
            Assert.Contains("\"livePreview\": \"bar\"", json);
            var loaded = Preferences.Load(path);
            Assert.Null(loaded.EditHotkey);
            Assert.Equal(LivePreview.Bar, loaded.LivePreview);
            Assert.Equal(Hotkey.RightCtrl, Preferences.Load(path + ".missing").EditHotkey);
        }
        finally { File.Delete(path); }
    }
}

public class HotwordDecoderTests
{
    static readonly string[] Pieces = ["<blk>", "不", "许", "p", "ush", "出", "去", "pu", "sh", "push"];
    static int Id(string piece) => Array.IndexOf(Pieces, piece);

    /// <summary>Frames given as the pieces worth mentioning and their log-probabilities; everything else very unlikely.</summary>
    static SenseVoiceNet.Scores Scores(params Dictionary<string, float>[] frames)
    {
        int v = Pieces.Length;
        var logp = Enumerable.Repeat(-30f, frames.Length * v).ToArray();
        for (int t = 0; t < frames.Length; t++)
            foreach (var (piece, p) in frames[t]) logp[t * v + Id(piece)] = p;
        return new SenseVoiceNet.Scores(logp, frames.Length, v);
    }

    /// <summary>不许出去, with p/ush a close second for the first two characters.</summary>
    static SenseVoiceNet.Scores Torn(float second) => Scores(
        new() { ["不"] = -0.3f, ["p"] = second }, new() { ["<blk>"] = -0.05f }, new() { ["许"] = -0.3f, ["ush"] = second },
        new() { ["<blk>"] = -0.05f }, new() { ["出"] = -0.1f }, new() { ["去"] = -0.1f }, new() { ["<blk>"] = -0.05f });

    static string? Spelled(List<int>? tokens, IReadOnlyList<string> pieces) => tokens == null ? null : string.Concat(tokens.Select(t => pieces[t]));

    [Fact]
    public void AHotwordTheModelWasTornAboutWins()
    {
        var decoder = new HotwordDecoder(["push"], Pieces);
        Assert.Equal("push出去", Spelled(decoder.Decode(Torn(-1.5f)), Pieces));
    }

    [Fact]
    public void AHotwordTheModelBarelyHeardDoesnt()
    {
        var decoder = new HotwordDecoder(["push"], Pieces);
        Assert.Null(decoder.Decode(Torn(-9)));
        Assert.Equal("不许出去", Spelled(SenseVoiceNet.Greedy(Torn(-9)), Pieces));
    }

    /// <summary>"muse home link" heard as mus|use ▁home ▁link, with HomeLink a hotword: running it on from "use" mustn't pay.</summary>
    [Fact]
    public void AHotwordDoesntRunOnFromTheEnglishWordBefore()
    {
        string[] pieces = ["<blk>", "mus", "use", "▁home", "▁link", "ho", "me", "link", "里"];
        float[] Frame(Dictionary<string, float> f) => pieces.Select(p => f.TryGetValue(p, out var v) ? v : -30f).ToArray();
        var frames = new[]
        {
            Frame(new() { ["mus"] = -0.05f }), Frame(new() { ["<blk>"] = -0.05f }), Frame(new() { ["use"] = -0.05f }),
            Frame(new() { ["▁home"] = -0.5f, ["ho"] = -1.5f }), Frame(new() { ["<blk>"] = -0.05f, ["me"] = -1.0f }),
            Frame(new() { ["▁link"] = -0.5f, ["link"] = -1.0f }), Frame(new() { ["里"] = -0.05f }),
        };
        var scores = new SenseVoiceNet.Scores(frames.SelectMany(f => f).ToArray(), frames.Length, pieces.Length);
        Assert.Equal("mususe▁homelink里", Spelled(new HotwordDecoder(["HomeLink"], pieces).Decode(scores), pieces));
    }

    [Fact]
    public void NoHotwordsMeansNoBeamSearch()
    {
        var decoder = new HotwordDecoder([], Pieces);
        Assert.True(decoder.IsEmpty);
        Assert.Null(decoder.Decode(Torn(-1.5f)));
    }

    [Fact]
    public void EverySpellingWithTheFewestPiecesOrOneMore()
    {
        var index = new Dictionary<string, int>();
        for (int i = 0; i < Pieces.Length; i++) index[Pieces[i]] = i;
        var spellings = HotwordDecoder.Spellings(Text.Chars("push"), index, 4).Select(s => string.Join("|", s.Select(t => Pieces[t]))).ToList();
        Assert.Equal("push", spellings[0]);
        Assert.Equal(new HashSet<string> { "push", "p|ush", "pu|sh" }, spellings.ToHashSet());
        Assert.Empty(HotwordDecoder.Spellings(Text.Chars("xyz"), index, 4));
    }

    [Fact]
    public void WordsTooShortToFavour()
    {
        Assert.True(HotwordDecoder.Usable("push"));
        Assert.False(HotwordDecoder.Usable("pi"));
        Assert.True(HotwordDecoder.Usable("上海"));
        Assert.False(HotwordDecoder.Usable("页"));
    }
}

public class StoreTests
{
    [Fact]
    public void SettingsRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid()}.json");
        try
        {
            var prefs = new Preferences { Hotkey = Hotkey.RightCtrl, Vocabulary = "Bambu, 派森", Correction = true };
            prefs.Save(path);
            Storage.Flush();
            var back = Preferences.Load(path);
            Assert.Equal(Hotkey.RightCtrl, back.Hotkey);
            Assert.Equal(new[] { "Bambu", "派森" }, back.VocabularyTerms);
            Assert.True(back.Correction);
            Assert.Contains("\"hotkey\": \"rightCtrl\"", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ACorruptFileIsSetAsideNotOverwritten()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"cadabra-{Guid.NewGuid()}");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "history.json");
            File.WriteAllText(path, "{ not json");
            var history = new HistoryStore(path);
            Assert.Empty(history.Entries);
            Assert.Single(Directory.GetFiles(dir, "history.json.corrupt-*"));
            history.Add(new Transcript("x", 1, 0.1), "你好");
            Storage.Flush();
            Assert.Single(new HistoryStore(path).Entries);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void WavReadsBack()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.wav");
        try
        {
            var samples = Enumerable.Range(0, 1600).Select(i => (short)(Math.Sin(i * 0.1) * 10000)).ToArray();
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write("RIFF"u8); w.Write(36 + samples.Length * 2); w.Write("WAVE"u8);
                w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16);
                w.Write("data"u8); w.Write(samples.Length * 2);
                foreach (var s in samples) w.Write(s);
            }
            var back = AudioFile.Load16kMono(path);
            Assert.Equal(samples.Length, back.Length);
            Assert.Equal(samples[10] / 32768f, back[10], 5);
        }
        finally { File.Delete(path); }
    }
}
