using System.Text.Json;
using Xunit;

namespace Cadabra.Tests;

// Ported from the Mac version's tests (Tests/CadabraTests), same cases and expectations.

public class PhoneticTests
{
    [Theory]
    [InlineData("不许", "push"), InlineData("派森", "Python"), InlineData("杰森", "JSON"), InlineData("and", "ender"), InlineData("赛福瑞", "Safari"),
     InlineData("锅", "Go"), InlineData("dation", "dictation"), InlineData("12夜", "12页"), InlineData("Jaba", "Java")]
    public void MishearingsSoundAlike(string heard, string meant) => Assert.True(Phonetic.Similar(heard, meant));

    [Theory]
    [InlineData("电脑", "手机"), InlineData("engine", "model"), InlineData("Swift", "Rust"), InlineData("OK", "Sure"), InlineData("拳头", "苹果"),
     InlineData("commit", "桌子"), InlineData("明天见", "好的")]
    public void RewritesDont(string heard, string meant) => Assert.False(Phonetic.Similar(heard, meant));

    [Fact]
    public void EnglishWords()
    {
        Assert.True(Phonetic.IsEnglishWord("evaluate"));
        Assert.True(Phonetic.IsEnglishWord("push"));
        Assert.False(Phonetic.IsEnglishWord("Jaba"));
        Assert.False(Phonetic.IsEnglishWord("不许"));
    }

    /// <summary>Keys and verdicts computed by the Mac version's code on the same text.</summary>
    [Fact]
    public void SameKeysAsTheMac()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "phonetic-golden.json")));
        var failures = new List<string>();
        foreach (var k in doc.RootElement.GetProperty("keys").EnumerateArray())
        {
            string text = k.GetProperty("text").GetString()!, key = k.GetProperty("key").GetString()!;
            if (Phonetic.Key(text) != key) failures.Add($"{text}: {Phonetic.Key(text)} != {key}");
        }
        foreach (var p in doc.RootElement.GetProperty("pairs").EnumerateArray())
        {
            string a = p.GetProperty("a").GetString()!, b = p.GetProperty("b").GetString()!;
            if (Phonetic.Similar(a, b) != p.GetProperty("similar").GetBoolean()) failures.Add($"{a} ~ {b}");
        }
        Assert.Empty(failures);
    }
}

public class TextDiffTests
{
    static List<string> Fixes(string typed, string edited) => TextDiff.Fixes(typed, edited).Select(f => $"{f.Heard} → {f.Meant}").ToList();

    [Fact]
    public void TokensSplitEnglishWordsFromEveryOtherCharacter()
    {
        Assert.Equal(new[] { "用", "pi", "打", "3D", "件" }, TextDiff.Tokens("用pi打3D件"));
        Assert.Equal(new[] { "don't", " ", "stop", "." }, TextDiff.Tokens("don't stop."));
        Assert.Empty(TextDiff.Tokens(""));
    }

    [Fact]
    public void DiffFindsSubstitutionsInsertionsAndDeletions()
    {
        var hunks = TextDiff.Diff(["a", "b", "c"], ["a", "x", "c", "d"]);
        Assert.Equal(new[] { 1, 3 }, hunks.Select(h => h.Start));
        Assert.Equal(new[] { "b" }, hunks[0].Removed);
        Assert.Empty(hunks[1].Removed);
        Assert.Equal(new[] { "x" }, hunks[0].Added);
        Assert.Equal(new[] { "d" }, hunks[1].Added);
    }

    [Fact] public void EnglishWordMisheard() => Assert.Equal(new[] { "dation → dictation" }, Fixes("我想试试用dation写邮件", "我想试试用dictation写邮件"));
    [Fact] public void ChineseHeardAsEnglishTerm() => Assert.Equal(new[] { "不许 → push" }, Fixes("改完记得不许到远端。", "改完记得push到远端。"));
    [Fact] public void SingleChineseCharacterKeepsANeighbour() => Assert.Equal(new[] { "大道 → 大岛" }, Fixes("我们去大道上看看", "我们去大岛上看看"));
    [Fact] public void TwoChangesInOneSentence() => Assert.Equal(new[] { "有铺 → 有push", "肯贝 → commit" }, Fixes("还没有铺到远端的肯贝有几个", "还没有push到远端的commit有几个"));
    [Fact] public void WordsSeparatedOnlyBySpaceAreOneChange() => Assert.Equal(new[] { "The Luga Halla → beluga Halluga" }, Fixes("The Luga Halla.", "beluga Halluga."));

    [Fact]
    public void AddingOrDeletingWordsIsNotAFix()
    {
        Assert.Empty(Fixes("我去吃饭", "我马上去吃饭"));
        Assert.Empty(Fixes("我马上去吃饭", "我去吃饭"));
    }

    [Fact] public void ARewriteIsNotAFix() => Assert.Empty(Fixes("今天天气很好我们出去走走吧", "明天要下雨所以留在家里看书"));

    [Fact]
    public void NothingChanged()
    {
        Assert.Empty(Fixes("一样的话", "一样的话"));
        Assert.Empty(Fixes("", "加了一句"));
    }

    [Fact]
    public void ShortCaseChangesAreIgnoredButLongOnesKept()
    {
        Assert.Empty(Fixes("把pi接上网", "把Pi接上网"));
        Assert.Equal(new[] { "github → GitHub" }, Fixes("放到github上", "放到GitHub上"));
    }

    [Fact]
    public void PunctuationOnlyIsNotAFix()
    {
        Assert.Empty(Fixes("好吧。", "好吧！"));
        Assert.Empty(Fixes("你好，我是谁", "你好。我是谁"));
    }

    [Fact]
    public void TrainingLabelTakesOnlyTheFixes()
    {
        Assert.Equal("dwin的屏幕，对应接口", TextDiff.Substitutions("对应的屏幕，对应接口", "dwin的屏幕，对应接口"));
        Assert.Equal("用pi打", TextDiff.Substitutions("用派打", "用pi打，然后发给你"));
        Assert.Equal("嗯用pi打", TextDiff.Substitutions("嗯用派打", "用pi打"));
    }

    [Fact]
    public void MergeAsksVetAboutEveryChange()
    {
        var seen = new List<string>();
        var merged = TextDiff.Merge("我用派打印", "我用pi打印了", (original, edited) => { seen.Add($"{original}|{edited}"); return edited; });
        Assert.Equal("我用pi打印了", merged);
        Assert.Equal(new[] { "派|pi", "|了" }, seen);
    }

    [Fact] public void MergeCanUndoAChange() => Assert.Equal("Eruption来了", TextDiff.Merge("Eruption来了", "喷发来了", (original, _) => original));
}

public class RepeatedEndingTests
{
    [Fact]
    public void DropsARepeatedEnding()
    {
        Assert.Equal("this is pending", RepeatedEnding.Fix("this is pendingending"));
        Assert.Equal("an object here", RepeatedEnding.Fix("an objectject here"));
        Assert.Equal("visualization", RepeatedEnding.Fix("visualualization"));
        Assert.Equal("muse home link里面", RepeatedEnding.Fix("mususe home link里面"));
    }

    [Fact]
    public void LeavesRealWordsAndNamesAlone()
    {
        Assert.Equal("singing and dancing", RepeatedEnding.Fix("singing and dancing"));
        Assert.Equal("Mississippi", RepeatedEnding.Fix("Mississippi"));
        Assert.Equal("用ender打印", RepeatedEnding.Fix("用ender打印"));
        Assert.Equal("pushes and pulled", RepeatedEnding.Fix("pushes and pulled"));
    }
}

public class FocusContextTests
{
    [Fact]
    public void TheLiveDraftIsNotContext()
    {
        var draft = "mususe home link里面是什么东西？";
        Assert.Null(new FocusContext(draft, "").Without(draft));
        Assert.Equal(new FocusContext("你看看HomeLink。", ""), new FocusContext("你看看HomeLink。" + draft, "").Without(draft));
        Assert.Equal(new FocusContext("", "后面"), new FocusContext("link里面是什么东西？", "后面").Without(draft));
    }

    [Fact]
    public void SplitsAtTheCaret()
    {
        var text = "Hi Jonathan, 你好";
        var context = FocusContext.Around(text, 13);
        Assert.Equal("Hi Jonathan,", context.Before);
        Assert.Equal("你好", context.After);
        Assert.Empty(FocusContext.Around(text, 999).After);
        Assert.Empty(FocusContext.Around(text, -3).Before);
    }

    [Fact] public void CaretCountsUtf16() => Assert.Equal(new FocusContext("👍", "ok"), FocusContext.Around("👍ok", 2));

    [Fact]
    public void KeepsOnlyTheTextNearTheCaret()
    {
        var text = new string('a', 1000) + "|" + new string('b', 1000);
        var context = FocusContext.Around(text, 1000);
        Assert.Equal(FocusContext.BeforeLimit, context.Before.Length);
        Assert.Equal(FocusContext.AfterLimit, context.After.Length);
    }

    [Fact]
    public void WordsAreNamesAndIdentifiersNearestFirst()
    {
        var context = new FocusContext("Please ask Jonathan about the useState hook in the P2S file", "and kubectl logs");
        var words = context.Words();
        Assert.Contains("useState", words);
        Assert.Contains("P2S", words);
        Assert.Contains("kubectl", words);
        Assert.DoesNotContain("Please", words);
        Assert.DoesNotContain("about", words);
        Assert.DoesNotContain("file", words);
        Assert.True(words.IndexOf("P2S") < words.IndexOf("useState"));
    }
}

public class AsrPiecesTests
{
    [Fact]
    public void CutsAtThePauses()
    {
        int rate = AsrEngine.SampleRate;
        var samples = Enumerable.Range(0, 25 * rate).Select(i =>
        {
            double t = (double)i / rate;
            bool quiet = (t >= 8.8 && t < 9.2) || (t >= 18.8 && t < 19.2);
            return quiet ? 0f : (float)Math.Sin(i * 0.05) * 0.3f;
        }).ToArray();
        var pieces = AsrEngine.Pieces(samples.Length, i => samples[i]);
        Assert.Equal(3, pieces.Count);
        Assert.InRange(pieces[0].End / (double)rate, 8.8, 9.2);
        Assert.InRange(pieces[1].End / (double)rate, 18.8, 19.2);
        Assert.Equal(samples.Length, pieces[^1].End);
    }

    [Fact] public void ShortAudioIsOnePiece() => Assert.Single(AsrEngine.Pieces(5 * AsrEngine.SampleRate, _ => 0.1f));

    [Fact]
    public void JoinsChineseDirectlyAndEnglishWithASpace()
    {
        Assert.Equal("你好世界", AsrEngine.Join("你好", "世界"));
        Assert.Equal("hello world", AsrEngine.Join("hello", "world"));
        Assert.Equal("done. next", AsrEngine.Join("done.", "next"));
        Assert.Equal("好的OK", AsrEngine.Join("好的", "OK"));
    }

    [Fact] public void CleanDropsTags() => Assert.Equal("你好", AsrEngine.Clean("<|zh|><|NEUTRAL|><|Speech|>你好 "));
}

public class LiveTypingTests
{
    [Theory]
    [InlineData("前面的字今天天气", "今天天气", true), InlineData("hello\u00A0", "hello ", true), InlineData("x a\r\nb", "a\nb", true),
     InlineData("今天天", "今天天气", false), InlineData("abd", "abc", false), InlineData("今天天气很好", "今天天气", false)]
    public void TypedWordsMustSitRightBeforeTheCaret(string beforeCaret, string typed, bool expected) =>
        Assert.Equal(expected, Cadabra.Text.EndsWithTyped(beforeCaret, typed));
}
