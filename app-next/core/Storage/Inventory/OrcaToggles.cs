using System.Text.Json;

namespace Switcher.Core;

/// <summary>
/// UI-51D: Orca's two "delete transcripts with workspace" settings; null: it cannot be told, which is never "off". The settings
/// document and the profile index hold account data too, so only the three keys' JSON types leave SQLite, and only the profile
/// ids are taken from the index.
/// </summary>
public sealed record OrcaToggles(bool? AgentTranscripts, bool? OrcaChats)
{
    private const string Sql = "select json_type(payload) as document," +
        " json_type(payload, '$.deleteAgentTranscriptsWithWorkspace') as agent," +
        " json_type(payload, '$.deleteOrcaChatsWithWorkspace') as chats," +
        " json_type(payload, '$.deleteChatHistoryWithWorkspace') as legacy" +
        " from profile_state_documents where domain = 'settings'";

    public static OrcaToggles Read(string dataDir)
    {
        var unknown = new OrcaToggles(null, null);
        try
        {
            if (Profile(dataDir) is not { } profile) return unknown;
            using var db = OrcaWorkers.Open(Path.Combine(dataDir, "profiles", profile, "profile-state.db"));
            if (db.Query(Sql) is not [var row] || row["document"] as string != "object") return unknown;
            // the old single setting: Orca turns it into both new ones the next time it loads
            var legacy = row["legacy"] as string;
            if (legacy == "true") return new(true, true);
            // absent is off, Orca's default; unless the old key holds something that says neither
            var absent = legacy is null or "false" ? false : (bool?)null;
            bool? State(string column) => (row[column] as string) switch { null => absent, "true" => true, "false" => false, _ => null };
            return new(State("agent"), State("chats"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return unknown;
        }
    }

    // the profile Orca's index names as active; without an index, the one Orca starts with. null: the index does not say
    private static string? Profile(string dataDir)
    {
        var index = Path.Combine(dataDir, "orca-profile-index.json");
        if (!File.Exists(index)) return "local-default";
        using var doc = JsonDocument.Parse(File.ReadAllBytes(index));
        var root = doc.RootElement;
        var active = root.GetProperty("activeProfileId").GetString();
        var listed = root.GetProperty("profiles").EnumerateArray().Any(p => p.GetProperty("id").GetString() == active);
        // it becomes a folder name
        return listed && active is not (null or "" or "." or "..") && Path.GetFileName(active) == active ? active : null;
    }
}
