using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cadabra;

/// <param name="Confidence">How sure the model was of the words, on average (1 where it doesn't say). Over silence
/// or breath it still writes "Yeah." or "嗯。", but unsurely: the recording bar waits for a surer reading (<see cref="PreviewGate"/>).</param>
public sealed record Transcript(string Text, double Duration, double Latency, float Confidence = 1);

/// <summary>Which preview readings the recording bar shows (or types), as on the Mac (AppModel.showsPreview).</summary>
public static class PreviewGate
{
    /// <summary>
    /// How sure the model must be of its words before the first of them are shown or typed, by how much has been
    /// recorded. Over the moment of silence or breath after the key it wrote "Yeah." (on 30% of 2,223 saved
    /// recordings), "Okay.", "嗯。", at about 0.55 sure; real first words came at 0.87 mostly. Less is asked as the
    /// recording goes on, so speech the model is never very sure of still shows.
    /// </summary>
    public static float FirstSureness(double seconds) => seconds < 1.2 ? 0.8f : seconds < 2 ? 0.7f : 0.6f;

    /// <summary>Once something is shown, every later reading; before that, only one with words the model is sure enough of.</summary>
    public static bool Shows(Transcript transcript, bool started) =>
        started || (transcript.Text.Any(c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c))
                    && transcript.Confidence >= FirstSureness(transcript.Duration));
}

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
    /// <summary>One piece's read: how sure, the tokens, when they're said.</summary>
    sealed record PieceRead(List<float> Sure, List<int> Tokens, List<double>? Times);
    ReadCache<PieceRead> pieceReads = new();

    /// <summary>How many piece reads the last recognition took from the one before (see <see cref="ReadCache{T}"/>).</summary>
    public int ReusedReads => pieceReads.Hits;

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
            pieceReads = new();
            decoder?.Decoder.Dispose();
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
    /// stretches. So longer audio is cut at its quietest moments into pieces of at most 12 seconds, and each
    /// cut is read once more on its own, so the words across it are heard whole; the shared core puts the
    /// reads together where they agree (core/src/pieces.rs).
    /// </summary>
    Transcript Decode(float[] samples, IReadOnlyCollection<string> hotwords)
    {
        var pieces = Pieces(samples);
        if (pieces.Count <= 1) return DecodePiece(samples, hotwords);
        var clock = Stopwatch.StartNew();
        var reads = new JsonArray();
        var sure = new List<float>();
        var context = string.Join("\n", hotwords.Prepend(language.Code()));
        pieceReads.Begin();
        try
        {
            foreach (var piece in pieces)
            {
                var done = pieceReads.Value(samples, piece.Start, piece.End, context, audio =>
                {
                    var (scores, tokens) = Tokens(audio, hotwords);
                    return new PieceRead(SenseVoiceNet.Sureness(scores).ToList(), tokens, Times(tokens, scores));
                });
                sure.AddRange(done.Sure);
                var read = new JsonObject
                {
                    ["start"] = piece.Start,
                    ["keepFrom"] = piece.KeepFrom,
                    ["tokens"] = new JsonArray(done.Tokens.Select(t => (JsonNode?)t).ToArray()),
                };
                if (piece.KeepTo is double to) read["keepTo"] = to;
                if (done.Times is { } times) read["times"] = new JsonArray(times.Select(t => (JsonNode?)t).ToArray());
                reads.Add(read);
            }
        }
        finally { pieceReads.End(); }
        var stitched = CoreLib.Text(new JsonObject { ["op"] = "stitch", ["reads"] = reads }) as JsonArray;
        var all = stitched?.Select(t => t!.GetValue<int>()).ToList()
            ?? WholePieces(pieces).SelectMany(i => reads[i]!["tokens"]!.AsArray().Select(t => t!.GetValue<int>())).ToList();
        return new Transcript(Clean(net!.TextOf(all)), (double)samples.Length / SampleRate, clock.Elapsed.TotalSeconds,
                              sure.Count == 0 ? 1 : sure.Average());
    }

    /// <summary>
    /// One read of a long recording: samples Start..End, whose own words are from KeepFrom to KeepTo seconds
    /// into them (null: to the end).
    /// </summary>
    public sealed record Piece(int Start, int End, double KeepFrom, double? KeepTo);

    /// <summary>
    /// What the core reads of <paramref name="samples"/>: the pieces it cuts them into (at quiet moments, at
    /// most 12 s each) and, between each two, the window around their cut.
    /// </summary>
    public static unsafe List<Piece> Pieces(float[] samples)
    {
        JsonNode? answer;
        fixed (float* p = samples) answer = CoreLib.Answer(CoreLib.cadabra_pieces(p, (nuint)samples.Length));
        var list = (answer as JsonArray)?.Select(x => new Piece(
            x!["start"]!.GetValue<int>(), x["end"]!.GetValue<int>(),
            x["keepFrom"]!.GetValue<double>(), x["keepTo"]?.GetValue<double>())).ToList();
        return list is { Count: > 0 } ? list : [new Piece(0, samples.Length, 0, null)];
    }

    /// <summary>Which of <paramref name="pieces"/> are the recording's pieces, not the windows between them.</summary>
    public static IEnumerable<int> WholePieces(IReadOnlyList<Piece> pieces) =>
        Enumerable.Range(0, (pieces.Count + 1) / 2).Select(i => 2 * i);

    /// <summary>When each of <paramref name="tokens"/> decoded from <paramref name="scores"/> is said, in seconds into the piece.</summary>
    public static unsafe List<double>? Times(IReadOnlyList<int> tokens, SenseVoiceNet.Scores scores)
    {
        if (scores.Logp.Length < scores.Frames * scores.Vocabulary) return null;
        var ids = tokens.Select(t => (nuint)t).ToArray();
        JsonNode? answer;
        fixed (float* logp = scores.Logp)
        fixed (nuint* p = ids)
            answer = CoreLib.Answer(CoreLib.cadabra_ctc_times(logp, (nuint)scores.Frames, (nuint)scores.Vocabulary,
                (nuint)SenseVoiceNet.Blank, p, (nuint)ids.Length));
        return (answer as JsonArray)?.Select(t => t!.GetValue<double>()).ToList();
    }

    Transcript DecodePiece(float[] samples, IReadOnlyCollection<string> hotwords)
    {
        var clock = Stopwatch.StartNew();
        var (scores, tokens) = Tokens(samples, hotwords);
        return new Transcript(Clean(net!.TextOf(tokens)), (double)samples.Length / SampleRate, clock.Elapsed.TotalSeconds,
                              SenseVoiceNet.Confidence(scores));
    }

    (SenseVoiceNet.Scores, List<int>) Tokens(float[] samples, IReadOnlyCollection<string> hotwords)
    {
        if (net == null) throw new InvalidOperationException(S.T("SenseVoice 模型加载失败", "Could not load the SenseVoice model"));
        var scores = net.Run(samples, language.Code());
        var words = hotwords.Where(HotwordDecoder.Usable).ToList();
        if (decoder == null || !decoder.Value.Words.SequenceEqual(words))
        {
            decoder?.Decoder.Dispose();
            decoder = (words, new HotwordDecoder(words, net.Pieces));
        }
        return (scores, decoder.Value.Decoder.Decode(scores) ?? SenseVoiceNet.Greedy(scores));
    }

    static readonly Regex Tags = new(@"<\|[^|]*\|>", RegexOptions.CultureInvariant);

    /// <summary>SenseVoice can leave tags such as &lt;|zh|&gt;&lt;|NEUTRAL|&gt; in the text.</summary>
    public static string Clean(string text) => Tags.Replace(text, "").Trim();
}

/// <summary>
/// SenseVoice sometimes writes the end of an English word twice ("pendingending"); the shared core
/// (core/src/text.rs) drops the repeat where that turns a misspelled word into a real one.
/// </summary>
public static class RepeatedEnding
{
    public static string Fix(string text) =>
        CoreLib.Text(new System.Text.Json.Nodes.JsonObject { ["op"] = "repeatedEnding", ["text"] = text })?.GetValue<string>() ?? text;
}
