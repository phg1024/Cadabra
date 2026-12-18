using System.Text.Json.Nodes;
using Xunit;

namespace Cadabra.Tests;

/// <summary>Every case in Tests/dictation-scenarios.json, through the app's bridge to the shared core (the core's own tests and the Mac tests run the same file).</summary>
public class DictationTests
{
    static JsonArray Table() =>
        (JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "dictation-scenarios.json")))!["cases"] as JsonArray)!;

    public static IEnumerable<object[]> Cases() => Table().Select(c => new object[] { c!["name"]!.GetValue<string>() });

    [Fact]
    public void TheTableIsThere() => Assert.True(Table().Count >= 10);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Scenario(string name)
    {
        var c = Table().Single(c => c!["name"]!.GetValue<string>() == name)!;
        using var dictations = new Dictations();
        foreach (var step in c["steps"]!.AsArray())
        {
            double t = step!["t"]!.GetValue<double>();
            var e = step["event"]!.AsObject();
            var expected = step["expect"]!.AsObject();
            var answer = dictations.Raw(e.DeepClone().AsObject(), t);
            Assert.NotNull(answer);
            Assert.True(JsonNode.DeepEquals(expected, answer), $"t={t} {e["type"]}: expected {expected.ToJsonString()}, got {answer!.ToJsonString()}");
            if (expected["type"]!.GetValue<string>() is not ("started" or "stopped"))
                Assert.True(Dictations.Parse(answer) != null, $"the app doesn't know {answer.ToJsonString()}");
        }
    }
}

/// <summary>When live typing stops, the log says why (as on the Mac: LiveStopReasonTests).</summary>
public class LiveStopReasonTests
{
    [Fact]
    public void EachReadingOfTheFieldSaysWhy()
    {
        Assert.Equal("the focus moved", Dictations.Field.Moved.WhyLiveStops);
        Assert.Equal("a password field has the focus", new Dictations.Field(Dictations.Focus.Secure).WhyLiveStops);
        Assert.Equal("the field doesn't say where its caret is", new Dictations.Field(Dictations.Focus.Same).WhyLiveStops);
        Assert.Equal("the field didn't show the typed words in time", new Dictations.Field(Dictations.Focus.Same, "abc").WhyLiveStops);
    }
}
