namespace Cadabra;

/// <summary>
/// Reads of a long recording's pieces, kept from one recognition to the next. While talking, the recording is
/// recognized again every 0.8 s from its start (the words typed into the field are edited in place), and a long
/// one is read in pieces at most 12 s long, cut at quiet moments (core/src/pieces.rs). Each cut depends only on
/// the audio before it, so once the recording has grown past a piece, that piece (the same samples) reads the
/// same every time: it is read once. Each recognition then reads only the last piece and the window around the
/// last cut, however long the talk has gone on; the result is the same as reading everything again. (As on the
/// Mac: ReadCache.swift.)
/// </summary>
public sealed class ReadCache<T>
{
    readonly record struct Key(int Start, int End, string Context);

    Dictionary<Key, (float[] Samples, T Value)> kept = new(), used = new();

    /// <summary>Reads answered from what was kept, in the last recognition.</summary>
    public int Hits { get; private set; }

    public int Count => kept.Count;

    /// <summary>Starts a recognition: what the last one read stays available to it.</summary>
    public void Begin()
    {
        used = new();
        Hits = 0;
    }

    /// <summary>
    /// The read of <paramref name="recording"/>[start..end] (a piece, by its place in the recording), kept from the
    /// last recognition when those were the very same samples, else read now. <paramref name="context"/>: what else
    /// the read depends on (language, hotwords).
    /// </summary>
    public T Value(float[] recording, int start, int end, string context, Func<float[], T> read)
    {
        var key = new Key(start, end, context);
        var samples = recording.AsSpan(start, end - start);
        if (kept.TryGetValue(key, out var old) && samples.SequenceEqual(old.Samples))
        {
            used[key] = old;
            Hits++;
            return old.Value;
        }
        var copy = samples.ToArray();
        var value = read(copy);
        used[key] = (copy, value);
        return value;
    }

    /// <summary>Ends a recognition: only its reads are kept, so the cache holds one recording at most.</summary>
    public void End() => kept = used;
}
