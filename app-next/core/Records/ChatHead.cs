using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Switcher.Core;

/// <summary>
/// The top of a chat record (Read-ChatHead): its top-level scalars, previousTitles as strings and spawnedFrom's own scalars; every
/// other nested value is skipped. Values are string, double, bool or null. A string longer than 4 KB is cut. Names ignore case.
/// </summary>
public sealed class ChatHead
{
    private const int MaxString = 4096;
    private static readonly ConcurrentDictionary<string, (long Length, long Ticks, ChatHead Head)> Cache = new(StringComparer.OrdinalIgnoreCase);

    private ChatHead(Dictionary<string, object?> values) => Values = values;

    public IReadOnlyDictionary<string, object?> Values { get; }

    /// <summary>The first of these names that holds a text, trimmed (Get-FirstValue).</summary>
    public string? FirstValue(params string[] names) =>
        names.Select(n => Values.GetValueOrDefault(n) is string s ? s.Trim() : null).FirstOrDefault(s => !string.IsNullOrEmpty(s));

    public double? Number(string name) => Values.GetValueOrDefault(name) as double?;

    public ChatHead? SpawnedFrom => Values.GetValueOrDefault("spawnedFrom") as ChatHead;

    public IReadOnlyList<string> PreviousTitles => Values.GetValueOrDefault("previousTitles") as string[] ?? [];

    /// <summary>lastActivityAt in Unix milliseconds, else the file's write time (Get-SessionActivity).</summary>
    public static double Activity(ChatHead? head, DateTime writtenUtc) =>
        head?.Number("lastActivityAt") ?? new DateTimeOffset(writtenUtc, TimeSpan.Zero).ToUnixTimeMilliseconds();

    /// <summary>Forgets the files read so far.</summary>
    public static void Reset() => Cache.Clear();

    /// <summary>
    /// Null when the file is missing, cannot be read or is not a JSON object. Remembered per file while its length and write time
    /// stay the same; shares the file with Claude Desktop, which keeps it open for writing.
    /// </summary>
    public static ChatHead? Read(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return null;
            long length = file.Length, ticks = file.LastWriteTimeUtc.Ticks;
            if (Cache.TryGetValue(path, out var hit) && hit.Length == length && hit.Ticks == ticks) return hit.Head;

            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                bytes = memory.ToArray();
            }
            var head = Parse(bytes);
            // a record Claude rewrote while it was read is not remembered
            file.Refresh();
            if (head is not null && file.Exists && file.Length == length && file.LastWriteTimeUtc.Ticks == ticks) Cache[path] = (length, ticks, head);
            return head;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static ChatHead? Parse(byte[] bytes)
    {
        var span = bytes.AsSpan();
        if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
        try
        {
            var reader = new Utf8JsonReader(span);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            return ReadObject(ref reader, top: true);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    private static ChatHead ReadObject(ref Utf8JsonReader reader, bool top)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = Text(ref reader);
            reader.Read();
            switch (reader.TokenType)
            {
                case JsonTokenType.String: values[name] = Text(ref reader); break;
                case JsonTokenType.Number: values[name] = reader.GetDouble(); break;
                case JsonTokenType.True: values[name] = true; break;
                case JsonTokenType.False: values[name] = false; break;
                case JsonTokenType.Null: values[name] = null; break;
                case JsonTokenType.StartObject when top && name == "spawnedFrom": values[name] = ReadObject(ref reader, top: false); break;
                case JsonTokenType.StartArray when top && name == "previousTitles": values[name] = ReadStrings(ref reader); break;
                default: reader.Skip(); break;
            }
        }
        return new ChatHead(values);
    }

    private static string[] ReadStrings(ref Utf8JsonReader reader)
    {
        var list = new List<string>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.String) list.Add(Text(ref reader));
            else reader.Skip();
        }
        return [.. list];
    }

    // a long value (a prompt, a log) is kept as its first 4 KB, escapes undecoded: one head per chat stays in memory
    private static string Text(ref Utf8JsonReader reader) =>
        reader.ValueSpan.Length > MaxString ? Encoding.UTF8.GetString(reader.ValueSpan[..MaxString]) : reader.GetString()!;
}
