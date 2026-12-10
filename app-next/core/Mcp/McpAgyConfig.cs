using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>
/// Antigravity has no CLI for this: mcp_config.json is edited, with a backup beside it first and a rename over the file.
/// Other entries are kept as they are; nothing of the file is logged, as they may hold tokens. Antigravity reads it only when
/// it starts, so a running one has to be restarted.
/// </summary>
public static class McpAgyConfig
{
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string DefaultPath(string userProfile) => Path.Combine(userProfile, @".gemini\antigravity\mcp_config.json");

    private static JsonObject Read(string path)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) is JsonObject document && document["mcpServers"] is null or JsonObject)
                return document;
        }
        catch (JsonException) { }
        catch (ArgumentException) { } // the same name twice
        throw new McpException("bad-json: " + path);
    }

    private static void Save(string path, JsonObject document, DateTime now)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (File.Exists(path)) File.Copy(path, $"{path}.bak-{now:yyMMdd-HHmmss}", true);
        var temp = $"{path}.tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(temp, document.ToJsonString(Indented), new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    /// <returns>Whether a running Antigravity has to be restarted.</returns>
    public static bool Register(string path, McpServerSpec spec, DateTime now, Func<bool>? isRunning = null)
    {
        var document = File.Exists(path) ? Read(path) : [];
        if (document["mcpServers"] is not JsonObject servers) document["mcpServers"] = servers = [];
        servers[McpRegister.ServerName] = new JsonObject
        {
            ["command"] = spec.Command, ["args"] = new JsonArray(spec.Args.Select(a => (JsonNode)a).ToArray()),
        };
        Save(path, document, now);
        return isRunning?.Invoke() ?? false;
    }

    /// <returns>Whether a running Antigravity has to be restarted; false when there was nothing to remove.</returns>
    public static bool Unregister(string path, DateTime now, Func<bool>? isRunning = null)
    {
        if (!File.Exists(path)) return false;
        var document = Read(path);
        if (document["mcpServers"] is not JsonObject servers || !servers.Remove(McpRegister.ServerName)) return false;
        Save(path, document, now);
        return isRunning?.Invoke() ?? false;
    }

    /// <summary>registered, stale, missing or bad-json.</summary>
    public static string State(string path, string? serverPath)
    {
        if (!File.Exists(path)) return "missing";
        JsonObject document;
        try { document = Read(path); }
        catch (McpException) { return "bad-json"; }
        if (document["mcpServers"]?[McpRegister.ServerName] is not JsonObject entry) return "missing";
        if (string.IsNullOrWhiteSpace(serverPath)) return "stale";
        var expected = Path.GetFullPath(serverPath);
        foreach (var argument in entry["args"] as JsonArray ?? [])
        {
            var text = argument?.ToString() ?? "";
            if (text.Length > 0 && Path.GetFullPath(text).Equals(expected, StringComparison.OrdinalIgnoreCase)) return "registered";
        }
        return "stale";
    }
}
