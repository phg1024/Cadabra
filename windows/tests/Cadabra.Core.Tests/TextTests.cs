using System.Text.Json.Nodes;
using Xunit;

namespace Cadabra.Tests;

// Ported from the Mac version's tests (Tests/CadabraTests), same cases and expectations.

/// <summary>Every case in Tests/text-cases.json, through the app's bridge to the shared core (the core's own tests and the Mac tests run the same file).</summary>
public class TextCasesTests
{
    static JsonArray Table() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "text-cases.json")))!.AsArray();

    public static IEnumerable<object[]> Cases() => Table().Select((c, i) => new object[] { i, c!["op"]!.GetValue<string>() });

    [Fact]
    public void TheTableIsThere() => Assert.True(Table().Count >= 200);

    [Theory]
    [MemberData(nameof(Cases))]
    public void TextCase(int index, string op)
    {
        var request = Table()[index]!.DeepClone().AsObject();
        var expected = request["expect"]?.DeepClone();
        request.Remove("expect");
        request.Remove("note");
        var got = CoreLib.Text(request)?.DeepClone();
        Assert.True(JsonNode.DeepEquals(expected, got), $"{op} {request.ToJsonString()}: expected {expected?.ToJsonString() ?? "null"}, got {got?.ToJsonString() ?? "null"}");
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

    [Fact]
    public void TheWrappersAnswer()
    {
        Assert.Equal(new[] { "不许→push" }, TextDiff.Fixes("改完记得不许到远端。", "改完记得push到远端。").Select(f => $"{f.Heard}→{f.Meant}"));
        Assert.True(Phonetic.Similar("派森", "Python"));
        Assert.Equal(new FocusContext("👍", "ok"), FocusContext.Around("👍ok", 2));
        Assert.Null(new FocusContext("abc", "").Without("abc"));
        Assert.Equal("an object here", RepeatedEnding.Fix("an objectject here"));
        Assert.Equal("hello world", AsrEngine.Join("hello", "world"));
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
