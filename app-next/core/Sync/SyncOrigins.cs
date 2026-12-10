using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>The machine and profile a pulled chat was pushed from.</summary>
public sealed record SyncOrigin(string MachineId, string MachineName, string ProfileLabel, string BundleId, string PulledAt);

/// <summary>sync-origin.json beside the sync state: where pulled chats came from, never kept in Claude's own files.</summary>
public sealed class SyncOrigins(string switcherHome)
{
    private static readonly JsonSerializerOptions Indented = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };
    private readonly SyncFiles files = new(200);

    private string File_ => Path.Combine(switcherHome, "sync-origin.json");

    private JsonObject Load()
    {
        try
        {
            if (!File.Exists(File_)) return [];
            var map = JsonNode.Parse(files.ReadText(File_)) as JsonObject ?? [];
            _ = map.Count;
            return map;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or IOException or UnauthorizedAccessException) { return []; }
    }

    public SyncOrigin? Get(string chatKey)
    {
        var entry = Load().FirstOrDefault(p => p.Key.Equals(chatKey, StringComparison.OrdinalIgnoreCase)).Value as JsonObject;
        string Text(string name) => entry![name]?.ToString() ?? "";
        return entry is null ? null : new SyncOrigin(Text("MachineId"), Text("MachineName"), Text("ProfileLabel"), Text("BundleId"), Text("PulledAt"));
    }

    public void Set(string chatKey, SyncOrigin origin)
    {
        var map = Load();
        var existing = map.Select(p => p.Key).FirstOrDefault(k => k.Equals(chatKey, StringComparison.OrdinalIgnoreCase));
        map[existing ?? chatKey] = new JsonObject
        {
            ["MachineId"] = origin.MachineId, ["MachineName"] = origin.MachineName, ["ProfileLabel"] = origin.ProfileLabel,
            ["BundleId"] = origin.BundleId, ["PulledAt"] = origin.PulledAt,
        };
        files.WriteText(File_, map.ToJsonString(Indented));
    }
}
