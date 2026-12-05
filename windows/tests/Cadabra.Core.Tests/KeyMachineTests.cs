using System.Text.Json;
using Xunit;

namespace Cadabra.Tests;

/// <summary>Every case in Tests/key-sequences.json, the same file the Mac tests run.</summary>
public class KeyMachineTests
{
    static JsonElement Table()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "key-sequences.json")));
        return doc.RootElement.GetProperty("cases").Clone();
    }

    public static IEnumerable<object[]> Cases() => Table().EnumerateArray().Select(c => new object[] { c.GetProperty("name").GetString()! });

    [Fact]
    public void TheTableIsThere() => Assert.True(Table().GetArrayLength() >= 20);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Sequence(string name)
    {
        var c = Table().EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);
        var trigger = c.GetProperty("trigger").GetString() switch
        {
            "auto" => TriggerMode.Auto,
            "pushToTalk" => TriggerMode.PushToTalk,
            "toggle" => TriggerMode.Toggle,
            var other => throw new InvalidDataException($"unknown trigger {other}"),
        };
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var keys = new KeyMachine();
        foreach (var step in c.GetProperty("steps").EnumerateArray())
        {
            double t = step.GetProperty("t").GetDouble();
            string e = step.GetProperty("event").GetString()!;
            var action = keys.Handle(Event(e), trigger, start.AddSeconds(t));
            Assert.Equal($"t={t} {e}: {step.GetProperty("action").GetString()}", $"t={t} {e}: {Describe(action)}");
            Assert.Equal($"t={t} {e}: {step.GetProperty("phase").GetString()}", $"t={t} {e}: {Describe(keys.State)}");
        }
    }

    static KeyMachine.Event Event(string text)
    {
        var words = text.Split(' ');
        var mode = words.Length > 1 && words[1] == "rewrite" ? DictationMode.Rewrite : DictationMode.Dictate;
        if (words.Length > 1 && words[1] is not ("rewrite" or "dictate") && words[0] is "down" or "up")
            throw new InvalidDataException($"unknown mode in {text}");
        return text switch
        {
            _ when words[0] == "down" => KeyMachine.Event.Down(mode),
            _ when words[0] == "up" => KeyMachine.Event.Up(mode),
            "chord" => KeyMachine.EventKind.Chord,
            "armed" => KeyMachine.EventKind.Armed,
            "toggle" => KeyMachine.EventKind.Toggle,
            "finish" => KeyMachine.EventKind.Finish,
            "cancel" => KeyMachine.EventKind.Cancel,
            "cancel silently" => KeyMachine.EventKind.CancelSilently,
            "start failed" => KeyMachine.EventKind.StartFailed,
            "mic live" => KeyMachine.EventKind.MicLive,
            _ => throw new InvalidDataException($"unknown event {text}"),
        };
    }

    static string Name(DictationMode mode) => mode == DictationMode.Rewrite ? "rewrite" : "dictate";

    static string Describe(KeyMachine.Action a) => a.Kind switch
    {
        KeyMachine.ActionKind.None => "none",
        KeyMachine.ActionKind.Arm => "arm",
        KeyMachine.ActionKind.Disarm => "disarm",
        KeyMachine.ActionKind.Start => $"start {Name(a.Mode)}" + (a.Latched ? " latched" : ""),
        KeyMachine.ActionKind.Stop => a.MissedRelease ? "stop missed release" : "stop",
        KeyMachine.ActionKind.Cancel => a.Silently ? "cancel silently" : "cancel",
        KeyMachine.ActionKind.Latch => "latch",
        KeyMachine.ActionKind.Live => "live",
        _ => a.Kind.ToString(),
    };

    static string Describe(KeyMachine.Phase p) => p.Kind switch
    {
        KeyMachine.PhaseKind.Idle => "idle",
        KeyMachine.PhaseKind.Arming => $"arming {Name(p.Mode)}",
        _ => $"recording {Name(p.Mode)}" + (p.Held ? " held" : "") + (p.Latched ? " latched" : "") + (p.Live ? " live" : ""),
    };
}
