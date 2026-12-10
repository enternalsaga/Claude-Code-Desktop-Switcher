using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// One Codex chat into a bundle (Export-CodexChat): the rollout unchanged, the threads row without first_user_message and
/// preview, and a redacted transcript. Secrets inside the rollout are counted, not edited.
/// </summary>
public static class CodexExport
{
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static BundleManifest Export(CodexChat chat, string outPath, ExportOptions options, Action<string>? log = null)
    {
        if (!File.Exists(chat.RolloutPath)) throw new CodexException($"Rollout file not found for chat {chat.ChatId}");
        var leaf = Path.GetFileName(chat.RolloutPath);
        var relative = RolloutRelativePath(leaf);
        var row = CodexChats.ThreadRow(chat.Profile, chat.ChatId, log);
        var kept = new JsonObject();
        foreach (var (name, value) in row ?? [])
            if (name is not ("first_user_message" or "preview")) kept[name] = JsonSerializer.SerializeToNode(value);

        var text = CodexRollout.ReadText(chat.RolloutPath);
        var entries = CodexRollout.Parse(text);
        var findings = SecretScan.Scan(text).Count;
        var at = chat.Cwd.Length > 0 ? CwdRefs.From(chat.Cwd, options.PathRoots) : new CwdRef(null, null, null);
        var created = CodexChats.Text(row ?? [], "created_at") is { } seconds && double.TryParse(seconds, out var s) && s > 0 ? s * 1000 : (double?)null;

        var source = new JsonObject
        {
            ["harness"] = "codex", ["harnessVersion"] = options.HarnessVersion, ["profileLabel"] = options.ProfileLabel,
            ["machineId"] = options.MachineId, ["machineName"] = options.MachineName, ["chatId"] = chat.ChatId,
            ["parentChatId"] = chat.Parent, ["title"] = chat.Title,
            ["cwd"] = new JsonObject { ["absolute"] = at.Absolute, ["root"] = at.Root, ["relative"] = at.Relative },
            ["createdAt"] = created, ["lastActivityAt"] = chat.Activity,
            ["codex"] = new JsonObject
            {
                ["modelProvider"] = chat.ModelProvider, ["source"] = chat.Source, ["rolloutRelPath"] = relative,
                ["cliVersion"] = CodexChats.Text(row ?? [], "cli_version") ?? "",
            },
        };
        var redacted = HandoffMarkdown.Protect(entries);
        return HarnessBundle.Create(outPath, source,
        [
            new BundleInput("native", $"native/{leaf}", chat.RolloutPath),
            new BundleInput("native", "native/threads-row.json", Content: kept.ToJsonString(Compact)),
            new BundleInput("transcript", "transcript.md", Content: HandoffMarkdown.Create(redacted, "codex", chat.Title, chat.Cwd)),
            new BundleInput("transcript", "transcript.jsonl", Content: string.Join("\n", redacted.Select(e => Json(e).ToJsonString(Compact)))),
        ], new BundleRedaction(true, findings, true), options.PreviousBundleId);
    }

    /// <summary>sessions/YYYY/MM/DD/&lt;name&gt;, the date being part of the rollout's file name.</summary>
    public static string RolloutRelativePath(string fileName)
    {
        var m = Regex.Match(fileName, @"^rollout-(\d{4})-(\d{2})-(\d{2})T");
        return m.Success ? $"sessions/{m.Groups[1].Value}/{m.Groups[2].Value}/{m.Groups[3].Value}/{fileName}"
            : throw new CodexException($"Not a Codex rollout file name: {fileName}");
    }

    private static JsonObject Json(TranscriptEntry e)
    {
        var o = new JsonObject { ["role"] = e.Role, ["text"] = e.Text, ["ts"] = e.Ts };
        if (e.Tool is { } t) o["tool"] = new JsonObject { ["name"] = t.Name, ["arg"] = t.Arg, ["output"] = t.Output };
        return o;
    }
}
