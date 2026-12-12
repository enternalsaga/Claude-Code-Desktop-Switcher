using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>
/// An item kept for the next start. <paramref name="Payload"/> is what the host needs to queue it again (the request as the page
/// sent it, profiles already worked out); it holds chat titles, ids and paths, never a secret.
/// </summary>
public sealed record SavedQueueItem(string Id, string Title, IReadOnlyList<QueueProfile> Profiles, DateTime QueuedAt, JsonNode Payload);

/// <summary>
/// UI-44: the waiting actions of <see cref="RunQueue"/> in one file (queue.json, in the folder the app's own data lives in). A write
/// goes to a temp file beside it and is swapped in, so the file is whole or the old one. A file that cannot be read is moved aside.
/// </summary>
public sealed class QueueStore(string path)
{
    private const int Version = 1;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public string Path { get; } = path;

    /// <summary>Writes the items; an empty list removes the file.</summary>
    public void Save(IReadOnlyList<SavedQueueItem> items)
    {
        if (items.Count == 0)
        {
            if (File.Exists(Path)) File.Delete(Path);
            return;
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var file = new JsonObject
        {
            ["version"] = Version,
            ["items"] = new JsonArray(items.Select(i => (JsonNode?)new JsonObject
            {
                ["id"] = i.Id,
                ["title"] = i.Title,
                ["profiles"] = JsonSerializer.SerializeToNode(i.Profiles, Json),
                ["queuedAt"] = i.QueuedAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                ["payload"] = i.Payload.DeepClone(),
            }).ToArray()),
        };
        var temp = $"{Path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, file.ToJsonString(Json));
            if (File.Exists(Path)) File.Replace(temp, Path, null);
            else File.Move(temp, Path);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>
    /// What the file holds. A file of another version or that is no queue is renamed aside (.unreadable-…) and never acted on;
    /// <c>Note</c> says so.
    /// </summary>
    public (List<SavedQueueItem> Items, string? Note) Load()
    {
        if (!File.Exists(Path)) return ([], null);
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(Path)) as JsonObject;
            if (root?["version"]?.GetValue<int>() != Version) return Aside("it is from another version");
            var items = new List<SavedQueueItem>();
            foreach (var node in root["items"]!.AsArray())
            {
                var o = node!.AsObject();
                items.Add(new SavedQueueItem(o["id"]!.GetValue<string>(), o["title"]!.GetValue<string>(),
                    o["profiles"].Deserialize<List<QueueProfile>>(Json)!,
                    DateTime.Parse(o["queuedAt"]!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
                    o["payload"]!.DeepClone()));
            }
            return (items, null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException or FormatException or ArgumentException)
        {
            return Aside("it could not be read");
        }
    }

    private (List<SavedQueueItem>, string?) Aside(string why)
    {
        var aside = $"{Path}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}";
        try { File.Move(Path, aside, overwrite: true); }
        catch (IOException) { return ([], $"The saved waiting actions were not offered: {why}, and the file could not be moved aside."); }
        return ([], $"The saved waiting actions were not offered: {why}. The file was kept as {System.IO.Path.GetFileName(aside)}.");
    }
}
