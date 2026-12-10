using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Switcher.Core;

/// <summary>
/// What was read from a file, kept while its size and write time stay the same (storage-cache.json, the format of the
/// PowerShell app). Safe to use from several threads.
/// </summary>
public sealed class ScanCache
{
    private sealed record Entry(long Size, long MtimeTicks, JsonElement Meta);

    private sealed record Document(int Version, Dictionary<string, Entry>? Entries);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> seen = new(StringComparer.OrdinalIgnoreCase);
    private int reads;

    /// <summary>How often a file was opened for its content, which is what the cache is there to avoid.</summary>
    public int Reads => reads;

    public bool Contains(string key) => entries.ContainsKey(key);

    /// <summary>The kept value, else the reader's. A reader that throws leaves nothing behind.</summary>
    public T Get<T>(string key, long size, long ticks, Func<string, T> read)
    {
        if (entries.TryGetValue(key, out var kept) && kept.Size == size && kept.MtimeTicks == ticks)
        {
            try
            {
                if (kept.Meta.Deserialize<T>(Json) is { } value)
                {
                    seen[key] = true;
                    return value;
                }
            }
            catch (JsonException) { } // written by another version: read again
        }
        Interlocked.Increment(ref reads);
        var fresh = read(key);
        entries[key] = new Entry(size, ticks, JsonSerializer.SerializeToElement(fresh, Json));
        seen[key] = true;
        return fresh;
    }

    public void StartScan() => seen.Clear();

    /// <summary>Drops what the finished scan did not meet: those files are gone.</summary>
    public void RemoveUnseen()
    {
        foreach (var key in entries.Keys.Where(k => !seen.ContainsKey(k)).ToList()) entries.TryRemove(key, out _);
    }

    /// <summary>A missing or damaged file is an empty cache.</summary>
    public static ScanCache Load(string path)
    {
        var cache = new ScanCache();
        try
        {
            if (!File.Exists(path)) return cache;
            var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path, Encoding.UTF8), Json);
            if (document is { Version: 1, Entries: { } read })
                foreach (var (key, entry) in read)
                    if (entry is not null) cache.entries[key] = entry;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return cache;
    }

    /// <summary>Written beside the target and moved over it, so a reader never sees half a file.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(new Document(1, new Dictionary<string, Entry>(entries)), Json), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
