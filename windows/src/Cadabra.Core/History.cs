using System.Text.Json.Serialization;

namespace Cadabra;

public sealed class HistoryEntry
{
    [JsonConverter(typeof(UpperGuidConverter))]
    public Guid Id { get; set; } = Guid.NewGuid();
    [JsonConverter(typeof(IsoDateConverter))]
    public DateTime Date { get; set; } = DateTime.UtcNow;
    public string Text { get; set; } = "";
    public double Duration { get; set; }
    public double Latency { get; set; }
}

/// <summary>Dictation history in %APPDATA%\Cadabra\history.json.</summary>
public sealed class HistoryStore
{
    public const int Limit = 500;

    readonly object gate = new();
    readonly List<HistoryEntry> entries;
    readonly string? path;

    /// <summary>Off: this session's dictations stay in memory only and nothing is written to disk.</summary>
    public bool Persist { get; set; } = true;

    public event Action? Changed;

    public HistoryStore(string? path)
    {
        this.path = path;
        entries = path == null ? [] : Storage.Load<List<HistoryEntry>>(path) ?? [];
    }

    public static string DefaultPath => Path.Combine(Paths.Data, "history.json");

    public IReadOnlyList<HistoryEntry> Entries { get { lock (gate) return [.. entries]; } }

    public Guid Add(Transcript transcript, string text)
    {
        var entry = new HistoryEntry { Text = text, Duration = transcript.Duration, Latency = transcript.Latency };
        lock (gate)
        {
            entries.Insert(0, entry);
            if (entries.Count > Limit) entries.RemoveRange(Limit, entries.Count - Limit);
        }
        Save();
        return entry.Id;
    }

    public void Update(Guid id, string text)
    {
        lock (gate)
        {
            var entry = entries.FirstOrDefault(e => e.Id == id);
            if (entry == null || entry.Text == text) return;
            entry.Text = text;
        }
        Save();
    }

    public void Delete(Guid id)
    {
        lock (gate) entries.RemoveAll(e => e.Id == id);
        Save();
    }

    /// <summary>Empties the list and the file, even when saving is off.</summary>
    public void Clear()
    {
        lock (gate) entries.Clear();
        Changed?.Invoke();
        if (path != null) Storage.Save(Entries, path);
    }

    void Save()
    {
        Changed?.Invoke();
        if (Persist && path != null) Storage.Save(Entries, path);
    }
}
