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
        var reads = AsrEngine.Pieces(samples);
        // piece, window around the cut at 9 s, piece, window around the cut at 19 s, piece
        Assert.Equal(5, reads.Count);
        var pieces = AsrEngine.WholePieces(reads).Select(i => reads[i]).ToList();
        Assert.Equal(3, pieces.Count);
        Assert.All(pieces, p => Assert.True(p.End - p.Start <= 12 * rate));
        Assert.InRange(pieces[0].End / (double)rate, 8.8, 9.2);
        Assert.InRange(pieces[1].End / (double)rate, 18.8, 19.2);
        Assert.Equal(samples.Length, pieces[^1].End);
        Assert.Null(pieces[^1].KeepTo);
        foreach (var (k, i) in new[] { (0, 1), (1, 3) })
        {
            int cut = pieces[k].End;
            Assert.Equal(new AsrEngine.Piece(cut - 3 * rate, cut + 3 * rate, 2, 4), reads[i]);
        }
    }

    [Fact]
    public void ShortAudioIsOnePiece() =>
        Assert.Equal(new AsrEngine.Piece(0, 5 * AsrEngine.SampleRate, 0, null),
            Assert.Single(AsrEngine.Pieces(Enumerable.Repeat(0.1f, 5 * AsrEngine.SampleRate).ToArray())));

    [Fact] public void CleanDropsTags() => Assert.Equal("你好", AsrEngine.Clean("<|zh|><|NEUTRAL|><|Speech|>你好 "));
}

public class FontRunsTests
{
    static string Runs(string text) =>
        string.Join("|", FontRuns.Split(text).Select(r => (r.Cjk ? "C:" : "L:") + text.Substring(r.Start, r.Length)));

    [Fact]
    public void ChineseAndEnglishEachGetTheirOwnFont() =>
        Assert.Equal("C:记得把代码 |L:push |C:到 |L:GitHub|C:，然后跑 |L:CI 1.5.18", Runs("记得把代码 push 到 GitHub，然后跑 CI 1.5.18"));

    [Fact]
    public void TheTimerStaysInTheUiFont() => Assert.Equal("L:0:07", Runs("0:07"));

    [Fact]
    public void FullWidthPunctuationKanaHangulAndRareHanAreCjk()
    {
        Assert.Equal("C:好！（对）", Runs("好！（对）"));
        Assert.Equal("C:かな한글", Runs("かな한글"));
        Assert.Equal("L:a|C:𠀋|L:b", Runs("a𠀋b"));   // a Han character outside the BMP: one run of two code units
        Assert.Equal(new FontRuns.Run(1, 2, true), FontRuns.Split("a𠀋b")[1]);
    }

    [Fact]
    public void LeadingSpaceAndEmptyText()
    {
        Assert.Empty(FontRuns.Split(""));
        Assert.Equal("L: |C:好的", Runs(" 好的"));   // nothing before the space to go with
    }
}

/// <summary>Live typing stays out of terminals (the list is the shared core's; Tests/text-cases.json has more).</summary>
public class TerminalTests
{
    [Fact]
    public void KnowsTerminalsByProgramName()
    {
        Assert.True(Cadabra.Text.IsTerminal("WindowsTerminal"));
        Assert.True(Cadabra.Text.IsTerminal("putty.exe"));
        Assert.False(Cadabra.Text.IsTerminal("notepad"));
        Assert.False(Cadabra.Text.IsTerminal(""));
    }
}
