using System.Text;

namespace Cadabra;

/// <summary>What Cadabra needs to know about a GGUF model before loading it: read from the file's header only.</summary>
public sealed record GgufInfo(string Architecture, int Blocks, int Experts, long Bytes)
{
    public bool IsMixtureOfExperts => Experts > 1;

    /// <summary>
    /// The header of <paramref name="path"/> (the first file of a split model); <see cref="Bytes"/> counts
    /// every file of a split model. Null when it isn't a GGUF file this can read.
    /// </summary>
    public static GgufInfo? Read(string path)
    {
        try
        {
            using var stream = new BufferedStream(File.OpenRead(path), 1 << 20);
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            if (reader.ReadUInt32() != 0x46554747) return null;   // "GGUF"
            uint version = reader.ReadUInt32();
            if (version < 2) return null;
            reader.ReadUInt64();   // tensor count
            ulong count = reader.ReadUInt64();
            var numbers = new Dictionary<string, long>();
            string architecture = "";
            for (ulong i = 0; i < count; i++)
            {
                string key = ReadString(reader);
                uint type = reader.ReadUInt32();
                if (type == 8)
                {
                    var value = ReadString(reader);
                    if (key == "general.architecture") architecture = value;
                }
                else if (Integer(reader, type) is { } number) numbers[key] = number;
                else Skip(reader, type);
            }
            int Get(string key) => numbers.TryGetValue(key, out var v) ? (int)v : 0;
            int splits = Get("split.count");
            return new GgufInfo(architecture, Get($"{architecture}.block_count"), Get($"{architecture}.expert_count"), SplitBytes(path, splits));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>The size of a model in <paramref name="splits"/> files named like llama.cpp's own (…-00001-of-00002.gguf).</summary>
    public static long SplitBytes(string first, int splits)
    {
        if (splits <= 1) return new FileInfo(first).Length;
        long total = 0;
        for (int i = 1; i <= splits; i++)
        {
            var part = SplitPath(first, i, splits);
            if (part == null || !File.Exists(part)) return new FileInfo(first).Length;
            total += new FileInfo(part).Length;
        }
        return total;
    }

    public static string? SplitPath(string first, int index, int count)
    {
        var suffix = $"-00001-of-{count:D5}.gguf";
        return first.EndsWith(suffix, StringComparison.Ordinal) ? first[..^suffix.Length] + $"-{index:D5}-of-{count:D5}.gguf" : null;
    }

    static string ReadString(BinaryReader reader)
    {
        ulong n = reader.ReadUInt64();
        if (n > 1 << 24) throw new OverflowException();
        return Encoding.UTF8.GetString(reader.ReadBytes((int)n));
    }

    static long? Integer(BinaryReader reader, uint type) => type switch
    {
        0 => reader.ReadByte(),
        1 => reader.ReadSByte(),
        2 => reader.ReadUInt16(),
        3 => reader.ReadInt16(),
        4 => reader.ReadUInt32(),
        5 => reader.ReadInt32(),
        10 => (long)reader.ReadUInt64(),
        11 => reader.ReadInt64(),
        _ => null,
    };

    static readonly int[] Sizes = [1, 1, 2, 2, 4, 4, 4, 1, 0, 0, 8, 8, 8];

    static void Skip(BinaryReader reader, uint type)
    {
        if (type == 9)
        {
            uint element = reader.ReadUInt32();
            ulong n = reader.ReadUInt64();
            if (element == 8) { for (ulong i = 0; i < n; i++) ReadString(reader); }
            else if (element < Sizes.Length && Sizes[element] > 0) reader.BaseStream.Seek((long)n * Sizes[element], SeekOrigin.Current);
            else throw new OverflowException();
            return;
        }
        if (type >= Sizes.Length || Sizes[type] == 0) throw new OverflowException();
        reader.BaseStream.Seek(Sizes[type], SeekOrigin.Current);
    }
}

/// <summary>
/// One way to load a model: how many layers go on the GPU (-1: all), and whether a mixture-of-experts
/// model keeps its experts in system memory (the rest, which every token uses, still goes on the GPU).
/// </summary>
public sealed record LoadPlan(int GpuLayers, bool ExpertsOnCpu)
{
    /// <summary>Left free on the GPU for the context and the work buffers.</summary>
    public const long Reserve = 1536L << 20;

    /// <summary>
    /// The ways to try, best first, for a model of <paramref name="info"/> with <paramref name="gpuFree"/>
    /// bytes free on the GPU(s): everything on the GPU when it fits; else, for a mixture of experts, the
    /// experts in system memory; else as many layers as fit; and last, the CPU alone.
    /// </summary>
    public static List<LoadPlan> For(GgufInfo? info, long gpuFree)
    {
        var plans = new List<LoadPlan>();
        long room = gpuFree - Reserve;
        if (room > 0)
        {
            if (info == null || info.Bytes <= room) plans.Add(new(-1, false));
            if (info != null)
            {
                if (info.IsMixtureOfExperts) plans.Add(new(-1, true));
                if (info.Blocks > 0)
                {
                    int layers = (int)Math.Min(info.Blocks - 1, (long)info.Blocks * room / Math.Max(info.Bytes, 1));
                    if (layers > 0) plans.Add(new(layers, false));
                }
            }
        }
        plans.Add(new(0, false));
        return plans;
    }

    public override string ToString() => GpuLayers switch
    {
        0 => "on the CPU",
        < 0 when ExpertsOnCpu => "on the GPU with the experts in system memory",
        < 0 => "all on the GPU",
        _ => $"{GpuLayers} layers on the GPU",
    };
}
