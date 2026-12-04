namespace Cadabra;

/// <summary>Reading 16-bit PCM WAV files (what the tests and the command line feed in).</summary>
public static class AudioFile
{
    /// <summary>The samples of a PCM WAV file, as mono 16 kHz in −1…1.</summary>
    public static float[] Load16kMono(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (new string(reader.ReadChars(4)) != "RIFF") throw new InvalidDataException("not a WAV file");
        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE") throw new InvalidDataException("not a WAV file");
        int channels = 1, rate = 16000, bits = 16;
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            var id = new string(reader.ReadChars(4));
            int size = reader.ReadInt32();
            if (id == "fmt ")
            {
                var format = reader.ReadInt16();
                channels = reader.ReadInt16();
                rate = reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadInt16();
                bits = reader.ReadInt16();
                if (format != 1 && format != -2 || bits != 16) throw new InvalidDataException("only 16-bit PCM WAV is supported");
                reader.BaseStream.Seek(size - 16, SeekOrigin.Current);
            }
            else if (id == "data")
            {
                int count = size / 2 / channels;
                var mono = new float[count];
                for (int i = 0; i < count; i++)
                {
                    float sum = 0;
                    for (int c = 0; c < channels; c++) sum += reader.ReadInt16() / 32768f;
                    mono[i] = sum / channels;
                }
                return rate == 16000 ? mono : Resample(mono, rate, 16000);
            }
            else
            {
                reader.BaseStream.Seek(size + (size & 1), SeekOrigin.Current);
            }
        }
        throw new InvalidDataException("no audio in the WAV file");
    }

    /// <summary>Linear resampling: good enough for test files at other rates.</summary>
    public static float[] Resample(float[] input, int from, int to)
    {
        var output = new float[(int)((long)input.Length * to / from)];
        for (int i = 0; i < output.Length; i++)
        {
            double at = (double)i * from / to;
            int a = (int)at;
            int b = Math.Min(a + 1, input.Length - 1);
            float f = (float)(at - a);
            output[i] = input[a] * (1 - f) + input[b] * f;
        }
        return output;
    }
}
