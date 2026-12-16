using Microsoft.ML.OnnxRuntime;

namespace Cadabra;

/// <summary>
/// SenseVoice-Small run through onnxruntime, to get the model's score for every token at every frame (the
/// hotword decoder needs them). The features and the greedy text are the same as the Mac version's
/// (checked against its output on the same recordings: tests/golden.json).
/// </summary>
public sealed class SenseVoiceNet : IDisposable
{
    /// <summary>Per-frame log-probabilities, frames × vocabulary, without the four query frames in front.</summary>
    public sealed record Scores(float[] Logp, int Frames, int Vocabulary)
    {
        public ReadOnlySpan<float> Row(int t) => Logp.AsSpan(t * Vocabulary, Vocabulary);
    }

    public const int Blank = 0;
    public IReadOnlyList<string> Pieces { get; }

    readonly InferenceSession session;
    readonly float[] negMean;
    readonly float[] invStd;
    readonly Dictionary<string, int> languages = [];
    readonly int withItn;
    readonly Fbank fbank = new();

    public SenseVoiceNet(string modelDirectory)
    {
        Pieces = File.ReadAllLines(Path.Combine(modelDirectory, "tokens.txt"))
            .Where(line => line.Length > 0)
            .Select(line => { int i = line.LastIndexOf(' '); return i >= 0 ? line[..i] : line; }).ToList();
        var options = new SessionOptions
        {
            IntraOpNumThreads = 4,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        session = new InferenceSession(Path.Combine(modelDirectory, "model.int8.onnx"), options);
        // Normalization and the query tokens are in the model's metadata.
        var meta = session.ModelMetadata.CustomMetadataMap;
        string Value(string key) => meta.TryGetValue(key, out var v) ? v : throw new InvalidDataException($"model metadata has no {key}");
        negMean = Value("neg_mean").Split(',').Select(s => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        invStd = Value("inv_stddev").Split(',').Select(s => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        foreach (var name in new[] { "auto", "zh", "en", "yue", "ja", "ko" }) languages[name] = int.Parse(Value($"lang_{name}"));
        withItn = int.TryParse(Value("with_itn"), out var itn) ? itn : 14;
        if (negMean.Length != 560 || invStd.Length != 560) throw new InvalidDataException("unexpected normalization in the model");
    }

    public void Dispose() => session.Dispose();

    /// <summary>16 kHz mono samples in −1…1.</summary>
    public Scores Run(float[] samples, string language)
    {
        var (x, frames) = Lfr(fbank.Compute(samples));
        if (frames == 0) return new Scores([], 0, Pieces.Count);
        using var xValue = OrtValue.CreateTensorValueFromMemory(x, [1, frames, 560]);
        using var lengthValue = OrtValue.CreateTensorValueFromMemory(new[] { frames }, [1]);
        using var languageValue = OrtValue.CreateTensorValueFromMemory(new[] { languages.GetValueOrDefault(language, 0) }, [1]);
        using var normValue = OrtValue.CreateTensorValueFromMemory(new[] { withItn }, [1]);
        using var runOptions = new RunOptions();
        using var results = session.Run(runOptions, ["x", "x_length", "language", "text_norm"],
                                        [xValue, lengthValue, languageValue, normValue], ["logits"]);
        var output = results.First();
        var shape = output.GetTensorTypeAndShape().Shape;
        int total = (int)shape[1], vocabulary = (int)shape[2], skip = 4;
        int outFrames = Math.Max(0, total - skip);
        var flat = output.GetTensorDataAsSpan<float>();
        var logp = new float[outFrames * vocabulary];
        // Log-softmax per frame.
        for (int t = 0; t < outFrames; t++)
        {
            var row = flat.Slice((t + skip) * vocabulary, vocabulary);
            float top = float.NegativeInfinity;
            foreach (var v in row) if (v > top) top = v;
            double sum = 0;
            foreach (var v in row) sum += MathF.Exp(v - top);
            float norm = (float)Math.Log(sum) + top;
            var dest = logp.AsSpan(t * vocabulary, vocabulary);
            for (int k = 0; k < vocabulary; k++) dest[k] = row[k] - norm;
        }
        return new Scores(logp, outFrames, vocabulary);
    }

    /// <summary>Low frame rate: 7 frames stacked every 6 (the first repeated to fill the window), then normalized.</summary>
    (float[], int) Lfr((float[] Data, int Frames) fb)
    {
        var (data, count) = fb;
        if (count == 0) return ([], 0);
        const int bins = Fbank.Bins, window = 7, step = 6, pad = (window - 1) / 2, width = window * bins;
        int n = (count + step - 1) / step;
        var output = new float[n * width];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < window; j++)
            {
                // Rows of the padded matrix: copies of the first frame, then the frames; past the end, the last.
                int source = Math.Min(Math.Max(i * step + j - pad, 0), count - 1);
                Array.Copy(data, source * bins, output, i * width + j * bins, bins);
            }
            for (int k = 0; k < width; k++) output[i * width + k] = (output[i * width + k] + negMean[k]) * invStd[k];
        }
        return (output, n);
    }

    /// <summary>The best token of every frame, repeats merged and blanks dropped.</summary>
    public static List<int> Greedy(Scores scores)
    {
        var tokens = new List<int>();
        int previous = -1;
        for (int t = 0; t < scores.Frames; t++)
        {
            var row = scores.Row(t);
            int best = 0;
            for (int k = 1; k < row.Length; k++) if (row[k] > row[best]) best = k;
            if (best != previous && best != Blank) tokens.Add(best);
            previous = best;
        }
        return tokens;
    }

    /// <summary>How likely the model found each token it would write greedily (at the token's first frame).</summary>
    public static List<float> Sureness(Scores scores)
    {
        var sure = new List<float>();
        int previous = -1;
        for (int t = 0; t < scores.Frames; t++)
        {
            var row = scores.Row(t);
            int best = 0;
            for (int k = 1; k < row.Length; k++) if (row[k] > row[best]) best = k;
            if (best != previous && best != Blank) sure.Add(MathF.Exp(row[best]));
            previous = best;
        }
        return sure;
    }

    /// <summary>The model's average sureness of what it would write; 0 when it would write nothing.</summary>
    public static float Confidence(Scores scores) => Sureness(scores) is { Count: > 0 } s ? s.Average() : 0;

    public string TextOf(IEnumerable<int> tokens) =>
        string.Concat(tokens.Select(t => Pieces[t])).Replace('▁', ' ').Trim(' ');
}

/// <summary>
/// Kaldi-style log mel filterbank, as sherpa-onnx computes it for SenseVoice: 25 ms Hamming windows every
/// 10 ms (whole windows only), DC removed, pre-emphasis 0.97, power spectrum, 80 mel bins from 20 Hz to
/// Nyquist; samples scaled to the 16-bit range first.
/// </summary>
public sealed class Fbank
{
    public const int Bins = 80;
    const int Length = 400, Shift = 160, FftSize = 512;
    const float FloatEpsilon = 1.1920929e-07f;   // Float.ulpOfOne

    readonly float[] window;
    readonly (int Start, float[] Weights)[] filters;
    readonly double[] cos, sin;
    readonly int[] reversed;

    public Fbank()
    {
        window = new float[Length];
        for (int i = 0; i < Length; i++) window[i] = 0.54f - 0.46f * MathF.Cos(2 * MathF.PI * i / (Length - 1));
        static float Mel(float f) => 1127 * MathF.Log(1 + f / 700);
        float low = Mel(20), high = Mel(8000), delta = (high - low) / (Bins + 1);
        float binWidth = 16000f / FftSize;
        filters = new (int, float[])[Bins];
        for (int b = 0; b < Bins; b++)
        {
            float left = low + b * delta, center = left + delta, right = center + delta;
            int start = -1;
            var weights = new List<float>();
            for (int i = 0; i < FftSize / 2; i++)
            {
                float m = Mel(binWidth * i);
                if (!(m > left && m < right)) continue;
                if (start < 0) start = i;
                weights.Add(m <= center ? (m - left) / (center - left) : (right - m) / (right - center));
            }
            filters[b] = (Math.Max(start, 0), weights.ToArray());
        }
        cos = new double[FftSize / 2];
        sin = new double[FftSize / 2];
        for (int k = 0; k < FftSize / 2; k++) { cos[k] = Math.Cos(-2 * Math.PI * k / FftSize); sin[k] = Math.Sin(-2 * Math.PI * k / FftSize); }
        reversed = new int[FftSize];
        int bits = (int)Math.Log2(FftSize);
        for (int i = 0; i < FftSize; i++)
        {
            int r = 0;
            for (int j = 0; j < bits; j++) if ((i & (1 << j)) != 0) r |= 1 << (bits - 1 - j);
            reversed[i] = r;
        }
    }

    public (float[] Data, int Frames) Compute(float[] samples)
    {
        if (samples.Length < Length) return ([], 0);
        int frames = 1 + (samples.Length - Length) / Shift;
        var output = new float[frames * Bins];
        var frame = new float[FftSize];
        var re = new double[FftSize];
        var im = new double[FftSize];
        var power = new float[FftSize / 2];
        for (int f = 0; f < frames; f++)
        {
            int start = f * Shift;
            for (int i = 0; i < Length; i++) frame[i] = samples[start + i] * 32768;
            float mean = 0;
            for (int i = 0; i < Length; i++) mean += frame[i];
            mean /= Length;
            for (int i = 0; i < Length; i++) frame[i] -= mean;
            for (int i = Length - 1; i > 0; i--) frame[i] -= 0.97f * frame[i - 1];
            frame[0] -= 0.97f * frame[0];
            for (int i = 0; i < Length; i++) frame[i] *= window[i];
            for (int i = Length; i < FftSize; i++) frame[i] = 0;
            Fft(frame, re, im);
            for (int i = 0; i < FftSize / 2; i++) power[i] = (float)(re[i] * re[i] + im[i] * im[i]);
            for (int b = 0; b < Bins; b++)
            {
                var (s, weights) = filters[b];
                float energy = 0;
                for (int k = 0; k < weights.Length; k++) energy += weights[k] * power[s + k];
                output[f * Bins + b] = MathF.Log(MathF.Max(energy, FloatEpsilon));
            }
        }
        return (output, frames);
    }

    /// <summary>Unscaled forward DFT of a real frame (radix-2).</summary>
    void Fft(float[] input, double[] re, double[] im)
    {
        for (int i = 0; i < FftSize; i++) { re[reversed[i]] = input[i]; im[reversed[i]] = 0; }
        for (int size = 2; size <= FftSize; size <<= 1)
        {
            int half = size >> 1, step = FftSize / size;
            for (int i = 0; i < FftSize; i += size)
            {
                for (int k = 0; k < half; k++)
                {
                    double wr = cos[k * step], wi = sin[k * step];
                    int a = i + k, b = a + half;
                    double tr = re[b] * wr - im[b] * wi, ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                }
            }
        }
    }
}
