using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>One pinned chat of the live mirror, as pins.json holds it.</summary>
public sealed class MirrorPin
{
    public string Harness { get; set; } = "";
    public string Id { get; set; } = "";
    public string McpId { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Cwd { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string MirrorPath { get; set; } = "";
    public bool CodexSync { get; set; }
    public string? CodexProfileId { get; set; }
    public string CodexSyncStatus { get; set; } = "";
    public string? CodexSyncAt { get; set; }
    public string CodexSyncError { get; set; } = "";
    public long LastSize { get; set; }
    public long LastTicks { get; set; }
    public string State { get; set; } = "ok";

    public string Key => MirrorPins.Key(Harness, Id);
}

/// <summary>What a chat list knows about a chat to be pinned; each harness uses its own fields.</summary>
public sealed record MirrorChat(string Harness, string Id, string Title = "", string Cwd = "", string ProfileId = "", string CliSessionId = "",
    string ClaudeHome = "", string RolloutPath = "", string DataDir = "");

/// <summary>pins.json of the live mirror (Harness.Mirror.ps1). A damaged file is not overwritten: reading it throws.</summary>
public static class MirrorPins
{
    public const int Limit = 5;

    private static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Key(string harness, string id) => $"{harness}:{id}".ToLowerInvariant();

    public static List<MirrorPin> Read(string folder)
    {
        var path = Path.Combine(folder, "pins.json");
        if (!File.Exists(path)) return [];
        var text = File.ReadAllText(path, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(text)) return [];
        var parsed = JsonNode.Parse(text);
        var pins = (parsed is JsonArray many ? many.OfType<JsonObject>() : parsed is JsonObject one ? [one] : [])
            .Select(o => o.Deserialize<MirrorPin>(Format)!).ToList();
        foreach (var pin in pins)
        {
            if (string.IsNullOrEmpty(pin.State)) pin.State = "ok";
            if (string.IsNullOrEmpty(pin.McpId)) pin.McpId = McpId(pin.Harness, pin.SourcePath, pin.Id);
        }
        return pins;
    }

    public static void Write(string folder, IReadOnlyList<MirrorPin> pins) =>
        WriteText(Path.Combine(folder, "pins.json"), JsonSerializer.Serialize(pins.Select(p => new
        {
            p.Harness, p.Id, p.McpId, p.ProfileId, p.Title, p.Cwd, p.SourcePath, p.MirrorPath, p.CodexSync, p.CodexProfileId,
            p.CodexSyncStatus, p.CodexSyncAt, p.CodexSyncError, p.LastSize, p.LastTicks, p.State,
        }), Format) + "\n");

    /// <summary>Whole file or nothing.</summary>
    internal static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = $"{path}.tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    /// <summary>The id read_session_tail of the harness-transcripts server takes: it comes from the source file.</summary>
    public static string McpId(string harness, string sourcePath, string fallback = "")
    {
        if (sourcePath.Length == 0) return fallback;
        switch (harness.ToLowerInvariant())
        {
            case "claude":
                return Path.GetFileNameWithoutExtension(sourcePath) is { Length: > 0 } stem ? stem : fallback;
            case "codex":
                if (SessionMetaId(sourcePath) is { } id) return id;
                var leaf = Path.GetFileName(sourcePath);
                var guid = Regex.Match(leaf, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                if (guid.Success) return guid.Value;
                return Regex.Replace(leaf, @"\.jsonl(\.zst)?$", "", RegexOptions.IgnoreCase) is { Length: > 0 } name ? name : fallback;
            case "antigravity":
                // ...\brain\<id>\.system_generated\logs\transcript.jsonl
                var logs = Path.GetDirectoryName(sourcePath);
                var system = Path.GetDirectoryName(logs);
                return Path.GetFileName(logs) is { } l && l.Equals("logs", StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(system) is { } s && s.Equals(".system_generated", StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(Path.GetDirectoryName(system)) is { Length: > 0 } brain ? brain : fallback;
            default: return fallback;
        }
    }

    private static string? SessionMetaId(string path)
    {
        if (path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
            for (var i = 0; i < 20 && reader.ReadLine() is { } line; i++)
            {
                JsonObject? o;
                try { o = JsonNode.Parse(line) as JsonObject; }
                catch (JsonException) { continue; }
                if (o?["type"]?.ToString() == "session_meta" && o["payload"] is JsonObject payload && payload["id"]?.ToString() is { Length: > 0 } id) return id;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    // an id becomes part of a path: no separators, no climbing
    private static bool Plain(string id) => id.Length > 0 && id.IndexOfAny(['/', '\\', ':']) < 0 && !id.Contains("..");

    /// <summary>The transcript file of a chat, or null when there is none.</summary>
    public static string? Source(MirrorChat chat)
    {
        var path = chat.Harness.ToLowerInvariant() switch
        {
            "claude" when Plain(chat.CliSessionId) => Path.Combine(
                ClaudeImport.ProjectFolder(chat.ClaudeHome, chat.Cwd.Length > 0 ? chat.Cwd : "_", chat.CliSessionId), chat.CliSessionId + ".jsonl"),
            "codex" when chat.RolloutPath.Length > 0 =>
                !File.Exists(chat.RolloutPath) && File.Exists(chat.RolloutPath + ".zst") ? chat.RolloutPath + ".zst" : chat.RolloutPath,
            "antigravity" when Plain(chat.Id) && chat.DataDir.Length > 0 =>
                Path.Combine(chat.DataDir, "brain", chat.Id, ".system_generated", "logs", "transcript.jsonl"),
            _ => null,
        };
        return path is not null && File.Exists(path) ? Path.GetFullPath(path) : null;
    }

    public static MirrorPin Add(string folder, MirrorChat chat)
    {
        var harness = chat.Harness.ToLowerInvariant();
        if (chat.Id.Length == 0) throw new InvalidOperationException("no-source");
        var pins = Read(folder);
        if (pins.Any(p => p.Harness == harness && p.Id == chat.Id)) throw new InvalidOperationException("already-pinned");
        if (pins.Count >= Limit) throw new InvalidOperationException("pin-limit");
        var source = Source(chat) ?? throw new InvalidOperationException("no-source");
        var pin = new MirrorPin
        {
            Harness = harness, Id = chat.Id, McpId = McpId(harness, source, chat.Id), ProfileId = chat.ProfileId,
            Title = chat.Title.Length > 0 ? chat.Title : chat.Id, Cwd = chat.Cwd, SourcePath = source,
            MirrorPath = Path.Combine(folder, $"{harness}-{Regex.Replace(chat.Id, "[^A-Za-z0-9._-]", "_")}.md"),
        };
        Write(folder, [.. pins, pin]);
        return pin;
    }

    public static void Remove(string folder, string harness, string id)
    {
        var h = harness.ToLowerInvariant();
        Write(folder, Read(folder).Where(p => !(p.Harness == h && p.Id == id)).ToList());
    }

    /// <summary>What is pasted into another app so that it reads the mirrored chat.</summary>
    public static string HandoffPrompt(MirrorPin pin)
    {
        var title = SecretScan.Protect(pin.Title.Length > 0 ? pin.Title : pin.Id);
        var id = pin.McpId.Length > 0 ? pin.McpId : McpId(pin.Harness, pin.SourcePath, pin.Id);
        return $"If the harness-transcripts tool is available, call read_session_tail with harness={pin.Harness} id={id}. Otherwise read {pin.MirrorPath}. "
            + $"It updates itself after every turn of the {pin.Harness} chat \"{title}\"; read it again when you need newer context.";
    }
}
