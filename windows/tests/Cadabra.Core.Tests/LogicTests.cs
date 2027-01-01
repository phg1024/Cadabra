using System.Text.Json;
using Xunit;

namespace Cadabra.Tests;

// Ported from the Mac version's tests (Tests/CadabraTests), same cases and expectations.

/// <summary>
/// What is learned and applied is in the shared cases (Tests/text-cases.json, run by TextCasesTests); these are
/// the app's own parts: the list, its file, and ids and dates kept across a call into the core.
/// </summary>
public class LearnedFixesTests
{
    static LearnedFix Fix(string heard, string meant, int count = LearnedFixes.ConfirmAt) =>
        new() { Heard = heard, Meant = meant, Count = count, LastSeen = DateTime.UtcNow };

    static string TempFile() => Path.Combine(Path.GetTempPath(), $"learned-{Guid.NewGuid()}.json");

    [Fact]
    public void LearningTheSameFixAgainConfirmsItAndKeepsItsId()
    {
        var learned = new LearnedFixes(null);
        learned.Learn("试试Jaba吧", "试试Java吧");
        var id = learned.Fixes[0].Id;
        Assert.Equal(new[] { 1 }, learned.Fixes.Select(f => f.Count));
        Assert.Equal("再说一次Jaba", learned.Apply("再说一次Jaba"));
        learned.Learn("Jaba好用", "Java好用");
        Assert.Equal(new[] { 2 }, learned.Fixes.Select(f => f.Count));
        Assert.Equal(id, learned.Fixes[0].Id);
        Assert.Equal("再说一次Java", learned.Apply("再说一次Jaba"));
        Assert.Equal(new Hints("Jaba → Java"), learned.HintsFor("Jaba"));
        Assert.Equal(new[] { "Java" }, learned.Hotwords);
        Assert.Equal(new[] { "Bambu", "Java" }, learned.Keep("Bambu"));
    }

    [Fact]
    public void AWordMisheardTwoWaysGoesIntoTheVocabularyOnce()
    {
        var learned = new LearnedFixes(null);
        learned.Learn("请A站帮忙", "请Agent帮忙");
        learned.Learn("两个A证一起", "两个Agent一起");
        Assert.Equal(2, learned.Fixes.Count);
        Assert.Equal("Bambu, Agent", learned.Vocabulary("Bambu", "好"));
        Assert.Equal("Agent", learned.Vocabulary("", "好"));
    }

    [Fact]
    public void RewordingIsNotLearned()
    {
        var learned = new LearnedFixes(null);
        Assert.Empty(learned.Learn("我们用电脑来做", "我们用手机来做"));
        Assert.Empty(learned.Fixes);
    }

    [Fact]
    public void AFixTellsWhatItIs()
    {
        Assert.False(Fix("evaluate", "evaluator").Applies);
        Assert.True(Fix("Jaba", "Java").Applies);
        Assert.False(Fix("Jaba", "Java", 1).Applies);
        Assert.True(Fix("不许", "push").SoundsAlike);
        Assert.False(Fix("电脑", "手机").SoundsAlike);
        Assert.Equal(("铺", "push"), Fix("有铺", "有push").Core);
        Assert.Equal(new[] { "Bambu", "OrcaSlicer", "Kuma", "Ender" }, Preferences.TermsIn("Bambu, OrcaSlicer，Kuma\r\n Ender "));
    }

    [Fact]
    public void JunkLearnedBeforeTheCheckIsCleanedUpWithABackup()
    {
        var path = TempFile();
        var aside = Path.ChangeExtension(path, "before-cleanup.json");
        try
        {
            var push = Fix("不许", "push");
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { Fix("电脑", "手机"), push }, Storage.Json));
            var learned = new LearnedFixes(path);
            Assert.Equal(new[] { "push" }, learned.Fixes.Select(f => f.Meant));
            Assert.Equal(new[] { push.Id }, learned.Fixes.Select(f => f.Id));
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
            learned.Learn("用不许", "用push");
            var written = JsonSerializer.Serialize(learned.Fixes, Storage.Json);
            Assert.Contains("\"id\": \"0B5B6F66-3A3F-4C38-9E7E-2D8C1B7A9F10\"", written);
            Assert.Contains("\"count\": 4", written);
        }
        finally { File.Delete(path); }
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
            Assert.Equal(learned.Fixes.Select(f => f.Id), reloaded.Fixes.Select(f => f.Id));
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
}

public class CorrectorTests
{
    // What the model is asked and what of its answer goes through are in the shared cases (Tests/text-cases.json).
    [Fact]
    public void TheWrappersAnswer()
    {
        Assert.Equal("我的pi要接显示屏", Corrector.Answer("<text>我的pi要接显示屏</text>", "我的派要接显示屏"));
        Assert.Equal("拿ender打支架", Corrector.Answer("<text>拿push打支架</text>", "拿ender打支架", ["ender"]));
        Assert.Null(Corrector.Answer("", "改完记得不许到远端。"));
        Assert.Equal("Move it to 4 pm.", Corrector.Translation("<text>Move it to 4 pm.</text>"));
        Assert.Null(Corrector.Translation("帮我把明天的会改到四点"));
        Assert.Equal("好的，明天见。", Corrector.CleanRewrite("“好的，明天见。”"));
    }

    [Fact]
    public void OnlyABigModelIsPutToRest()
    {
        const ulong gb = 1UL << 30;
        Assert.False(Corrector.Rests(36 * gb, 128 * gb));
        Assert.True(Corrector.Rests(36 * gb, 64 * gb));
        Assert.True(Corrector.Rests(21 * gb, 48 * gb));
        Assert.False(Corrector.Rests(3 * gb, 16 * gb));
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

/// <summary>The search itself is in the shared cases (Tests/text-cases.json); these go through the app's wrapper.</summary>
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

/// <summary>
/// Right after the key, the recording bar showed (or typed) a word nobody said, "Yeah." most often: the model
/// writes one over silence or breath, though unsurely. The bar now waits for a reading it is sure enough of.
/// </summary>
public class PreviewGateTests
{
    /// <summary>Frames of (token, probability): the rest of each frame's probability goes to the blank.</summary>
    static SenseVoiceNet.Scores Scores(params (int Token, float P)[] frames)
    {
        const int v = 4;
        var logp = new List<float>();
        foreach (var (token, p) in frames)
        {
            var row = Enumerable.Repeat(MathF.Log(1e-6f), v).ToArray();
            row[token] = MathF.Log(p);
            if (token != SenseVoiceNet.Blank) row[SenseVoiceNet.Blank] = MathF.Log(Math.Max(1e-6f, (1 - p) / 2));
            logp.AddRange(row);
        }
        return new SenseVoiceNet.Scores(logp.ToArray(), frames.Length, v);
    }

    [Fact]
    public void SurenessIsTakenOncePerWrittenToken()
    {
        var s = Scores((0, 0.9f), (1, 0.9f), (1, 0.95f), (0, 0.8f), (2, 0.5f), (1, 0.7f));
        var sure = SenseVoiceNet.Sureness(s);
        Assert.Equal(3, sure.Count);
        Assert.Equal(0.9f, sure[0], 0.0001f);
        Assert.Equal(0.5f, sure[1], 0.0001f);
        Assert.Equal(0.7f, sure[2], 0.0001f);
        Assert.Equal(0.7f, SenseVoiceNet.Confidence(s), 0.0001f);
        Assert.Equal(0f, SenseVoiceNet.Confidence(Scores((0, 0.99f), (0, 0.99f))));
    }

    static Transcript Reading(string text, float confidence, double seconds = 0.8) => new(text, seconds, 0, confidence);

    [Fact]
    public void AnUnsureFirstWordIsHeldBack()
    {
        Assert.False(PreviewGate.Shows(Reading("Yeah.", 0.55f), started: false));
        Assert.False(PreviewGate.Shows(Reading("嗯。", 0.6f), started: false));
        Assert.True(PreviewGate.Shows(Reading("你去看一下", 0.87f), started: false));
    }

    [Fact]
    public void NothingIsShownForPunctuationAlone()
    {
        Assert.False(PreviewGate.Shows(Reading("。", 0.95f), started: false));
        Assert.False(PreviewGate.Shows(Reading(" . ", 0.95f), started: false));
    }

    [Fact]
    public void LessIsAskedAsTheRecordingGoesOn()
    {
        Assert.False(PreviewGate.Shows(Reading("开饭时间", 0.72f), started: false));
        Assert.True(PreviewGate.Shows(Reading("开饭时间", 0.72f, 1.6), started: false));
        Assert.True(PreviewGate.Shows(Reading("开饭时间", 0.65f, 2.4), started: false));
        Assert.False(PreviewGate.Shows(Reading("Yeah.", 0.5f, 2.4), started: false));
    }

    [Fact]
    public void OnceStartedEveryReadingIsShown() =>
        Assert.True(PreviewGate.Shows(Reading("你去看一下 yeah", 0.4f), started: true));
}

/// <summary>
/// Where the recording bar goes on Windows. It went below the caret when the system caret or the character after
/// the caret had a rectangle, else to the bottom of the screen: at the end of the text (where dictation mostly goes)
/// in browsers and most modern apps neither has one, so the bar seldom found the field. Now as on the Mac.
/// </summary>
public class BarPlacementTests
{
    static readonly System.Drawing.Rectangle Screen = new(0, 0, 1920, 1040);
    static readonly System.Drawing.Size Bar = new(400, 70);   // with 12 px of shadow room on each side
    const int Room = 12;

    [Fact]
    public void TheTextAtTheCaretComesFirstThenTheCaretThenAnInputBoxSizedField()
    {
        var text = new System.Drawing.Rectangle(500, 600, 12, 24);
        var caret = new System.Drawing.Rectangle(510, 600, 2, 24);
        var field = new System.Drawing.Rectangle(300, 580, 800, 60);
        Assert.Equal(new BarPlacement.Anchor(text, "text"), BarPlacement.Pick(text, caret, field, 1));
        Assert.Equal(new BarPlacement.Anchor(caret, "caret"), BarPlacement.Pick(null, caret, field, 1));
        Assert.Equal(new BarPlacement.Anchor(field, "field"), BarPlacement.Pick(null, null, field, 1));
        Assert.Null(BarPlacement.Pick(null, null, null, 1));
    }

    [Fact]
    public void ADocumentSizedFieldOrAnEmptyRectangleIsNoAnchor()
    {
        Assert.Null(BarPlacement.Pick(null, null, new System.Drawing.Rectangle(0, 80, 1200, 900), 1));
        Assert.NotNull(BarPlacement.Pick(null, null, new System.Drawing.Rectangle(0, 80, 1200, 400), 2));   // 200 at 96 DPI
        Assert.Null(BarPlacement.Pick(new System.Drawing.Rectangle(500, 600, 0, 0), null, null, 1));
        // an empty Win32 text box answers with all of itself for the character at the caret
        var whole = new System.Drawing.Rectangle(72, 183, 880, 377);
        var caret = new System.Drawing.Rectangle(72, 185, 2, 20);
        Assert.Equal(new BarPlacement.Anchor(caret, "caret"), BarPlacement.Pick(whole, caret, whole, 1));
        // a caret some apps leave at the corner of the screen
        Assert.Null(BarPlacement.Pick(null, new System.Drawing.Rectangle(0, 0, 2, 16), null, 1));
    }

    [Fact]
    public void TheBarSitsJustAboveTheAnchorCenteredOnIt()
    {
        var anchor = new System.Drawing.Rectangle(500, 600, 200, 40);
        var at = BarPlacement.Origin(anchor, Bar, Screen, Room, 1);
        Assert.Equal(600 - 4, at.Y + Bar.Height - Room);   // the bar's bottom, 4 px above the anchor
        Assert.Equal(600, at.X + Bar.Width / 2);            // centered on it
    }

    [Fact]
    public void BelowItWhenTheScreenEndsFirst()
    {
        var anchor = new System.Drawing.Rectangle(500, 20, 200, 30);
        var at = BarPlacement.Origin(anchor, Bar, Screen, Room, 1);
        Assert.Equal(20 + 30 + 4, at.Y + Room);   // the bar's top, 4 px below the anchor
    }

    [Fact]
    public void ItStaysOnTheScreenAtTheEdges()
    {
        var at = BarPlacement.Origin(new System.Drawing.Rectangle(1900, 600, 2, 20), Bar, Screen, Room, 1);
        Assert.Equal(1920 - Bar.Width + Room, at.X);
        at = BarPlacement.Origin(new System.Drawing.Rectangle(5, 600, 2, 20), Bar, Screen, Room, 1);
        Assert.Equal(-Room, at.X);
    }

    [Fact]
    public void WithoutAnAnchorItGoesToTheBottomMiddle()
    {
        var at = BarPlacement.Origin(null, Bar, Screen, Room, 1);
        Assert.Equal((1920 - Bar.Width) / 2, at.X);
        Assert.True(at.Y > 900);
        // an anchor on another screen doesn't count here
        Assert.Equal(at, BarPlacement.Origin(new System.Drawing.Rectangle(3000, 600, 2, 20), Bar, Screen, Room, 1));
    }
}

/// <summary>
/// Pieces of a growing recording are read once (see ReadCache): only while they are the very same samples. Live
/// typing read the whole recording again every 0.8 s and slowed down as the talk went on (1.3 s per read at 90 s
/// on the Mac); now each read takes about the same however long the talk.
/// </summary>
public class ReadCacheTests
{
    static readonly float[] Audio = Enumerable.Range(0, 100).Select(i => i / 100f).ToArray();

    [Fact]
    public void TheSameSamplesAreReadOnce()
    {
        var cache = new ReadCache<int>();
        int reads = 0;
        for (int i = 0; i < 3; i++)
        {
            cache.Begin();
            Assert.Equal(7, cache.Value(Audio, 0, 40, "auto", _ => { reads++; return 7; }));
            cache.End();
        }
        Assert.Equal(1, reads);
        Assert.Equal(1, cache.Hits);
    }

    [Fact]
    public void TheReadGetsThePieceAlone()
    {
        var cache = new ReadCache<float[]>();
        cache.Begin();
        Assert.Equal(Audio[40..80], cache.Value(Audio, 40, 80, "", s => s));
        cache.End();
    }

    [Fact]
    public void OtherSamplesInTheSamePlaceAreReadAgain()
    {
        var cache = new ReadCache<int>();
        cache.Begin(); cache.Value(Audio, 0, 40, "", _ => 1); cache.End();
        var other = (float[])Audio.Clone();
        other[10] = 0.5f;   // a new recording
        cache.Begin();
        Assert.Equal(2, cache.Value(other, 0, 40, "", _ => 2));
        Assert.Equal(0, cache.Hits);
        cache.End();
    }

    [Fact]
    public void AReadInAnotherPlaceOrWithOtherHotwordsIsNotReused()
    {
        var cache = new ReadCache<int>();
        cache.Begin(); cache.Value(Audio, 0, 40, "auto", _ => 1); cache.End();
        cache.Begin();
        Assert.Equal(2, cache.Value(Audio, 0, 41, "auto", _ => 2));   // the piece grew
        Assert.Equal(3, cache.Value(Audio, 0, 40, "auto\nCadabra", _ => 3));
        Assert.Equal(0, cache.Hits);
        cache.End();
    }

    [Fact]
    public void ReadsTheLastRecognitionDidntUseAreDropped()
    {
        var cache = new ReadCache<int>();
        cache.Begin(); cache.Value(Audio, 0, 40, "", _ => 1); cache.Value(Audio, 40, 80, "", _ => 2); cache.End();
        Assert.Equal(2, cache.Count);
        cache.Begin(); cache.Value(Audio, 0, 40, "", _ => 9); cache.End();
        Assert.Equal(1, cache.Count);
        int reads = 0;
        cache.Begin(); cache.Value(Audio, 40, 80, "", _ => { reads++; return 2; }); cache.End();
        Assert.Equal(1, reads);
    }

    [Fact]
    public void AFailedReadIsntKept()
    {
        var cache = new ReadCache<int>();
        cache.Begin();
        Assert.Throws<InvalidOperationException>(() => cache.Value(Audio, 0, 40, "", _ => throw new InvalidOperationException()));
        cache.End();
        Assert.Equal(0, cache.Count);
    }
}
