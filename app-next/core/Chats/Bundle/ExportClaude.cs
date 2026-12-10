using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

public sealed record ExportOptions(string ProfileLabel, string MachineId, string MachineName,
    IReadOnlyDictionary<string, string> PathRoots, string HarnessVersion = "", string? PreviousBundleId = null);

/// <summary>
/// One Claude chat into a bundle (Export-ClaudeChat). Native files are copied as they are; only transcript.md and
/// transcript.jsonl are redacted. Secrets found in native files are counted, not changed.
/// </summary>
public static class ClaudeExport
{
    private static readonly string[] ArgNames = ["command", "file_path", "path", "pattern", "url", "query", "description", "prompt"];
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static BundleManifest Export(CodeSession session, string claudeHome, string outPath, ExportOptions options)
    {
        var head = ChatHead.Read(session.File);
        var cwd = head?.FirstValue("cwd", "originCwd", "workingDirectory");
        var cli = head?.FirstValue("cliSessionId");
        var native = NativeFiles(session.File, cwd, cli, claudeHome);
        var findings = native.Where(n => Regex.IsMatch(n.SourcePath!, @"\.(jsonl?|txt|md|log)$", RegexOptions.IgnoreCase))
            .Sum(n => SecretScan.Scan(ReadText(n.SourcePath!)).Count);
        var jsonl = native.FirstOrDefault(n => Regex.IsMatch(n.Path, @"^native/[^/]+\.jsonl$"));
        var entries = jsonl is null ? [] : HandoffMarkdown.Protect(Entries(jsonl.SourcePath!));
        var title = string.IsNullOrEmpty(session.Title) ? session.Id : session.Title;
        var at = cwd is null ? new CwdRef(null, null, null) : CwdRefs.From(cwd, options.PathRoots);

        var source = new JsonObject
        {
            ["harness"] = "claude", ["harnessVersion"] = options.HarnessVersion, ["profileLabel"] = options.ProfileLabel,
            ["machineId"] = options.MachineId, ["machineName"] = options.MachineName, ["chatId"] = session.Id,
            ["parentChatId"] = session.Parent, ["title"] = title,
            ["cwd"] = new JsonObject { ["absolute"] = at.Absolute, ["root"] = at.Root, ["relative"] = at.Relative },
            ["createdAt"] = head?.Number("createdAt") is { } created ? (long)created : null,
            ["lastActivityAt"] = (long)session.Activity,
            ["claude"] = new JsonObject { ["account"] = session.Account, ["org"] = session.Org, ["cliSessionId"] = cli },
        };
        var lines = string.Join("\n", entries.Select(e => Json(e).ToJsonString(Compact)));
        return HarnessBundle.Create(outPath, source,
            [.. native, new BundleInput("transcript", "transcript.md", Content: HandoffMarkdown.Create(entries, "claude", title, cwd)),
                new BundleInput("transcript", "transcript.jsonl", Content: lines)],
            new BundleRedaction(true, findings, true), options.PreviousBundleId);
    }

    // the record, the transcript and the chat's folder; links inside that folder are not followed
    private static List<BundleInput> NativeFiles(string record, string? cwd, string? cli, string claudeHome)
    {
        var files = new List<BundleInput> { new("native", "native/" + Path.GetFileName(record), record) };
        if (string.IsNullOrEmpty(cwd) || string.IsNullOrEmpty(cli) || cli.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return files;
        var project = ClaudeImport.ProjectFolder(claudeHome, cwd, cli);
        var jsonl = Path.Combine(project, cli + ".jsonl");
        if (File.Exists(jsonl)) files.Add(new BundleInput("native", $"native/{cli}.jsonl", jsonl));
        var folder = new DirectoryInfo(Path.Combine(project, cli));
        if (folder.Exists)
            files.AddRange(folder.EnumerateFiles("*", new EnumerationOptions
                {
                    RecurseSubdirectories = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
                })
                .Select(f => new BundleInput("native", $"native/{cli}/{Path.GetRelativePath(folder.FullName, f.FullName).Replace('\\', '/')}", f.FullName)));
        return files;
    }

    private static string ReadText(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Claude Code's jsonl as user, assistant and tool entries (ConvertFrom-ClaudeJsonl). Reasoning, queue and attachment
    /// lines are dropped; a tool result is attached to its call.
    /// </summary>
    public static List<TranscriptEntry> Entries(string path)
    {
        var entries = new List<TranscriptEntry>();
        var calls = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ReadText(path).Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }
            using (doc) Add(entries, calls, doc.RootElement);
        }
        return entries;
    }

    private static void Add(List<TranscriptEntry> entries, Dictionary<string, int> calls, JsonElement o)
    {
        var type = Text(o, "type");
        if (type is not ("user" or "assistant") || (Of(o, "isMeta") is { ValueKind: JsonValueKind.True }) ||
            Of(o, "message") is not { ValueKind: JsonValueKind.Object } message) return;
        var ts = Of(o, "timestamp") is { ValueKind: JsonValueKind.String } stamp ? stamp.GetString() : null;
        if (Of(message, "content") is not { } content) return;
        if (content.ValueKind == JsonValueKind.String) { entries.Add(new(type, content.GetString()!, ts)); return; }

        var text = new List<string>();
        var tools = new List<(string Id, TranscriptEntry Entry)>();
        foreach (var part in content.ValueKind == JsonValueKind.Array ? content.EnumerateArray().ToArray() : [content])
        {
            switch (Text(part, "type"))
            {
                case "text": text.Add(Text(part, "text")); break;
                case "tool_use":
                    tools.Add((Text(part, "id"), new("tool", "", ts, new TranscriptTool(Text(part, "name"), ToolArg(Of(part, "input")), ""))));
                    break;
                case "tool_result":
                    var id = Text(part, "tool_use_id");
                    var output = ResultText(Of(part, "content"));
                    var here = tools.FindIndex(t => t.Id == id);
                    if (here >= 0) tools[here] = (id, tools[here].Entry with { Tool = tools[here].Entry.Tool! with { Output = output } });
                    else if (calls.TryGetValue(id, out var at)) entries[at] = entries[at] with { Tool = entries[at].Tool! with { Output = output } };
                    break;
            }
        }
        if (text.Count > 0) entries.Add(new(type, string.Join("\n", text), ts));
        foreach (var (id, entry) in tools)
        {
            calls[id] = entries.Count;
            entries.Add(entry);
        }
    }

    private static string ToolArg(JsonElement? input)
    {
        if (input is not { ValueKind: JsonValueKind.Object } o) return "";
        foreach (var name in ArgNames)
            if (Of(o, name) is { ValueKind: JsonValueKind.String } v && v.GetString()!.Length > 0) return v.GetString()!;
        foreach (var property in o.EnumerateObject())
            if (property.Value.ValueKind == JsonValueKind.String) return property.Value.GetString()!;
        return "";
    }

    private static string ResultText(JsonElement? content) => content switch
    {
        { ValueKind: JsonValueKind.String } s => s.GetString()!,
        { ValueKind: JsonValueKind.Array } a => string.Join("\n", a.EnumerateArray().Where(p => Text(p, "type") == "text").Select(p => Text(p, "text"))),
        _ => "",
    };

    private static JsonElement? Of(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) ? v : null;

    private static string Text(JsonElement o, string name) => Of(o, name) is { ValueKind: JsonValueKind.String } v ? v.GetString()! : "";

    private static JsonObject Json(TranscriptEntry e)
    {
        var o = new JsonObject { ["role"] = e.Role, ["text"] = e.Text, ["ts"] = e.Ts };
        if (e.Tool is { } t) o["tool"] = new JsonObject { ["name"] = t.Name, ["arg"] = t.Arg, ["output"] = t.Output };
        return o;
    }
}
