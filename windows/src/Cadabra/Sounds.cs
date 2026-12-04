using System.Media;

namespace Cadabra.App;

/// <summary>Soft start, stop and error sounds, made here rather than shipped as files.</summary>
internal static class Sounds
{
    static readonly Lazy<SoundPlayer> start = new(() => Tone([880, 1320], 0.06));
    static readonly Lazy<SoundPlayer> stop = new(() => Tone([1320, 880], 0.06));
    static readonly Lazy<SoundPlayer> error = new(() => Tone([300, 240], 0.09));

    public static void Start() => Play(start);
    public static void Stop() => Play(stop);
    public static void Error() => Play(error);

    static void Play(Lazy<SoundPlayer> player)
    {
        try { player.Value.Play(); } catch (Exception) { }   // no sound device: carry on without
    }

    /// <summary>Notes of <paramref name="seconds"/> each, at a quiet volume with soft edges, as a WAV in memory.</summary>
    static SoundPlayer Tone(double[] notes, double seconds)
    {
        const int rate = 22050;
        int per = (int)(rate * seconds);
        var data = new short[per * notes.Length];
        for (int n = 0; n < notes.Length; n++)
            for (int i = 0; i < per; i++)
            {
                double envelope = Math.Min(1, Math.Min(i, per - i) / (rate * 0.008));
                data[n * per + i] = (short)(Math.Sin(2 * Math.PI * notes[n] * i / rate) * envelope * 0.18 * short.MaxValue);
            }
        var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8); w.Write(36 + data.Length * 2); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(data.Length * 2);
            foreach (var s in data) w.Write(s);
        }
        stream.Position = 0;
        var player = new SoundPlayer(stream);
        player.Load();
        return player;
    }
}
