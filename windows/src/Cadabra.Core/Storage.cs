using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cadabra;

/// <summary>Where Cadabra keeps its files.</summary>
public static class Paths
{
    /// <summary>
    /// Settings, history and learned fixes: %APPDATA%\Cadabra, or CADABRA_DATA_DIR (the tests use their own).
    /// </summary>
    public static string Data =>
        Environment.GetEnvironmentVariable("CADABRA_DATA_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Cadabra");

    /// <summary>Downloaded models and the log: %LOCALAPPDATA%\Cadabra (not roamed: they are big, or this machine's).</summary>
    public static string Local =>
        Environment.GetEnvironmentVariable("CADABRA_DATA_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cadabra");
}

/// <summary>
/// Reading and writing the app's own JSON files. Writes happen in order on one background worker, so a big
/// save never holds up the UI thread (and with it the keyboard hook).
/// </summary>
public static class Storage
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    static readonly object gate = new();
    static Task tail = Task.CompletedTask;

    /// <summary>
    /// Decodes a JSON file. A file that is there but can't be read is set aside as
    /// <c>name.corrupt-date</c> rather than overwritten by the next save.
    /// </summary>
    public static T? Load<T>(string path) where T : class
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        try
        {
            return JsonSerializer.Deserialize<T>(text, Json);
        }
        catch (JsonException e)
        {
            var aside = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Move(path, aside); } catch (IOException) { }
            Log.Write($"could not read {Path.GetFileName(path)}, kept it as {Path.GetFileName(aside)}: {e.Message}");
            return null;
        }
    }

    /// <summary>Encodes now and writes atomically in the background.</summary>
    public static void Save<T>(T value, string path)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        lock (gate) tail = tail.ContinueWith(_ => Write(data, path), TaskScheduler.Default);
    }

    public static void Write(byte[] data, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, data);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"could not write {Path.GetFileName(path)}: {e.Message}");
        }
    }

    /// <summary>Waits for pending writes: at quit, and in tests.</summary>
    public static void Flush()
    {
        Task t;
        lock (gate) t = tail;
        t.Wait();
    }
}

/// <summary>GUIDs the way Swift writes UUIDs: uppercase.</summary>
public sealed class UpperGuidConverter : JsonConverter<Guid>
{
    public override Guid Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        Guid.TryParse(reader.GetString(), out var g) ? g : Guid.NewGuid();

    public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("D").ToUpperInvariant());
}

/// <summary>Dates the way Swift's ISO 8601 strategy writes them: UTC, whole seconds, "Z".</summary>
public sealed class IsoDateConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        DateTime.TryParse(reader.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? d : DateTime.UtcNow;

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
}

/// <summary>A plain log file, %LOCALAPPDATA%\Cadabra\cadabra.log (or CADABRA_LOG). Never the dictated text.</summary>
public static class Log
{
    static readonly object gate = new();
    static string? path;

    public static string FilePath => path ??= Environment.GetEnvironmentVariable("CADABRA_LOG") ?? Path.Combine(Paths.Local, "cadabra.log");

    public static void Write(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}";
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 2_000_000) File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, line);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
