using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cadabra;

/// <summary>
/// Decodes SenseVoice's per-frame scores with a bias toward the user's own words (core/src/hotwords.rs): a CTC
/// prefix beam search in which a prefix that spells one of the hotwords gets a bonus. A word the model barely
/// heard can't win this way; one it was torn about (不许 or push?) can. When the best answer spells no hotword
/// at all, <see cref="Decode"/> answers null and the plain greedy answer is used, so the search by itself never
/// changes anything. Built once per word list; decoding doesn't change it.
/// </summary>
public sealed class HotwordDecoder : IDisposable
{
    IntPtr core;

    /// <summary><paramref name="pieces"/>: the model's tokens.</summary>
    public HotwordDecoder(IEnumerable<string> words, IReadOnlyList<string> pieces)
    {
        var request = new JsonObject
        {
            ["words"] = new JsonArray([.. words.Select(w => (JsonNode)w)]),
            ["pieces"] = new JsonArray([.. pieces.Select(p => (JsonNode)p)]),
        };
        core = CoreLib.cadabra_hotwords_new(System.Text.Encoding.UTF8.GetBytes(request.ToJsonString() + "\0"));
    }

    ~HotwordDecoder() => Free();

    public void Dispose()
    {
        Free();
        GC.SuppressFinalize(this);
    }

    void Free()
    {
        var handle = Interlocked.Exchange(ref core, IntPtr.Zero);
        if (handle != IntPtr.Zero) CoreLib.cadabra_hotwords_free(handle);
    }

    public bool IsEmpty => CoreLib.cadabra_hotwords_is_empty(core);

    /// <summary>Hotwords worth a bonus: long enough not to match everywhere.</summary>
    public static bool Usable(string word) =>
        CoreLib.Text(new JsonObject { ["op"] = "hotwordUsable", ["word"] = word })?.GetValue<bool>() ?? false;

    /// <summary>The tokens of the best answer, or null when it spells no hotword (use greedy decoding then).</summary>
    public unsafe List<int>? Decode(SenseVoiceNet.Scores scores)
    {
        if (core == IntPtr.Zero || scores.Logp.Length < scores.Frames * scores.Vocabulary) return null;
        IntPtr answer;
        fixed (float* logp = scores.Logp)
            answer = CoreLib.cadabra_hotwords_decode(core, logp, (nuint)scores.Frames, (nuint)scores.Vocabulary, SenseVoiceNet.Blank);
        if (answer == IntPtr.Zero) return null;
        try
        {
            return JsonSerializer.Deserialize<List<int>?>(Marshal.PtrToStringUTF8(answer) ?? "null");
        }
        catch (JsonException) { return null; }
        finally
        {
            GC.KeepAlive(this);
            CoreLib.FreeString(answer);
        }
    }
}
