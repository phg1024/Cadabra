using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Cadabra;

public sealed record Transcript(string Text, double Duration, double Latency);

/// <summary>
/// SenseVoice-Small, run through onnxruntime and decoded here (with a bias toward the user's words, see
/// <see cref="HotwordDecoder"/>). Loading and decoding take turns on one lock, so a transcription
/// requested while the model (re)loads simply waits for it.
/// </summary>
public sealed class AsrEngine : IDisposable
{
    public const int SampleRate = 16000;

    readonly SemaphoreSlim gate = new(1, 1);
    SenseVoiceNet? net;
    Language language = Language.Auto;
    (List<string> Words, HotwordDecoder Decoder)? decoder;

    /// <summary>CADABRA_MODEL_DIR, or the model folder next to the app, or models\ under the current directory.</summary>
    public static string? DefaultModelDirectory()
    {
        var candidates = new List<string>();
        if (Environment.GetEnvironmentVariable("CADABRA_MODEL_DIR") is { } env) candidates.Add(env);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "model"));
        candidates.Add(Path.Combine(Environment.CurrentDirectory, "models", "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17"));
        return candidates.FirstOrDefault(dir => File.Exists(Path.Combine(dir, "model.int8.onnx")));
    }

    public async Task LoadAsync(string? modelDirectory, Language language)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            net?.Dispose();
            net = null;
            decoder = null;
            this.language = language;
            if (modelDirectory == null) throw new FileNotFoundException(S.T("找不到模型文件：model.int8.onnx", "Model file not found: model.int8.onnx"));
            net = await Task.Run(() => new SenseVoiceNet(modelDirectory)).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public void Dispose() => net?.Dispose();

    /// <summary><paramref name="hotwords"/>: the user's own words, favoured where the model was unsure.</summary>
    public async Task<Transcript> TranscribeAsync(float[] samples, IReadOnlyCollection<string>? hotwords = null, CancellationToken cancel = default)
    {
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Decode(samples, hotwords ?? []), cancel).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// SenseVoice reads a sentence or two at a time: given a long recording in one go it drops whole
    /// stretches. So longer audio is cut at its quietest moments into pieces of at most <see cref="MaxPiece"/>
    /// seconds, read one by one and joined.
    /// </summary>
    public const double MaxPiece = 12;
    public const double MinPiece = 6;

    Transcript Decode(float[] samples, IReadOnlyCollection<string> hotwords)
    {
        var pieces = Pieces(samples.Length, i => samples[i]);
        if (pieces.Count <= 1) return DecodePiece(samples, hotwords);
        var clock = Stopwatch.StartNew();
        var text = "";
        foreach (var (start, end) in pieces)
            text = Join(text, DecodePiece(samples[start..end], hotwords).Text);
        return new Transcript(text, (double)samples.Length / SampleRate, clock.Elapsed.TotalSeconds);
    }

    /// <summary>
    /// Where to cut <paramref name="count"/> samples: at the quietest 20 ms (smoothed over 100 ms) between
    /// MinPiece and MaxPiece seconds into what is left, again and again.
    /// </summary>
    public static List<(int Start, int End)> Pieces(int count, Func<int, float> sample)
    {
        int frame = SampleRate / 50;
        int maxLength = (int)(MaxPiece * SampleRate), minLength = (int)(MinPiece * SampleRate);
        var ranges = new List<(int, int)>();
        int start = 0;
        while (count - start > maxLength)
        {
            int best = start + maxLength;
            float bestEnergy = float.PositiveInfinity;
            int at = start + minLength;
            while (at + frame * 5 <= start + maxLength)
            {
                float energy = 0;
                for (int i = at; i < at + frame * 5; i += 4) { float v = sample(i); energy += v * v; }
                if (energy < bestEnergy) { bestEnergy = energy; best = at + frame * 5 / 2; }
                at += frame;
            }
            ranges.Add((start, best));
            start = best;
        }
        ranges.Add((start, count));
        return ranges;
    }

    /// <summary>
    /// Two pieces' text: a space between them only where English goes on (a Latin letter or digit after a
    /// Latin letter, digit or ASCII punctuation); Chinese and the like join directly.
    /// </summary>
    public static string Join(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return a + b;
        char last = a[^1], first = b[0];
        static bool Latin(char c) => c < 128 && char.IsAsciiLetterOrDigit(c);
        return Latin(first) && (Latin(last) || ".,!?;:".Contains(last)) ? a + " " + b : a + b;
    }

    Transcript DecodePiece(float[] samples, IReadOnlyCollection<string> hotwords)
    {
        if (net == null) throw new InvalidOperationException(S.T("SenseVoice 模型加载失败", "Could not load the SenseVoice model"));
        var clock = Stopwatch.StartNew();
        var scores = net.Run(samples, language.Code());
        var words = hotwords.Where(HotwordDecoder.Usable).ToList();
        if (decoder == null || !decoder.Value.Words.SequenceEqual(words)) decoder = (words, new HotwordDecoder(words, net.Pieces));
        var tokens = decoder.Value.Decoder.Decode(scores) ?? SenseVoiceNet.Greedy(scores);
        return new Transcript(Clean(net.TextOf(tokens)), (double)samples.Length / SampleRate, clock.Elapsed.TotalSeconds);
    }

    static readonly Regex Tags = new(@"<\|[^|]*\|>", RegexOptions.CultureInvariant);

    /// <summary>SenseVoice can leave tags such as &lt;|zh|&gt;&lt;|NEUTRAL|&gt; in the text.</summary>
    public static string Clean(string text) => Tags.Replace(text, "").Trim();
}

/// <summary>
/// SenseVoice sometimes emits the end of an English word twice: a whole-word token followed by a
/// piece that repeats its ending ("pending" + "ending", "mus" + "use"). Such a word is fixed only when
/// the word as given is misspelled and the word without the repeat is spelled right, so real words
/// ("singing", "papa") and names stay as they are.
/// </summary>
public static class RepeatedEnding
{
    static readonly Regex Word = new("[A-Za-z]{5,}", RegexOptions.CultureInvariant);

    public static string Fix(string text) => Word.Replace(text, m => Repaired(m.Value) ?? m.Value);

    static string? Repaired(string word)
    {
        if (Phonetic.IsSpelledRight(word)) return null;
        // Longest repeat first: "visualualization" drops "ual", not a shorter accident.
        for (int length = word.Length / 2; length >= 2; length--)
        {
            for (int start = 0; start <= word.Length - 2 * length; start++)
            {
                if (string.CompareOrdinal(word, start, word, start + length, length) != 0) continue;
                var fixedWord = word.Remove(start + length, length);
                if (Phonetic.IsSpelledRight(fixedWord)) return fixedWord;
            }
        }
        return null;
    }
}
