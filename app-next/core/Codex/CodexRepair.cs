using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// The Codex part of Find-MissingChats and Repair-MissingChats: a rollout without a thread row is registered through the
/// app-server (never by writing SQLite), and a missing session_index.jsonl line is appended without changing a byte that is
/// there. Nothing is written while the profile runs.
/// </summary>
public sealed class CodexRepair(Func<IReadOnlyList<CodexProfile>> profiles, SafeWriter writer, ProfileGuard guard,
    Func<CodexProfile, string, bool> register, Action<string>? log = null)
{
    private const string Register = "register-thread", Index = "add-index-line", WouldDo = "would-do", Done = "done",
        Skipped = "skipped", Failed = "failed";
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    private sealed record Facts(string Id, string Provider, string FirstUserText, bool Subagent);

    // ---- find -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Rollouts Codex does not list properly. Reason: no-thread-row, compressed-rollout, archived, provider-mismatch or
    /// not-in-session-index. The last is listed only with <paramref name="includeIndexOnly"/>: current Codex no longer writes
    /// session_index.jsonl, so a missing line there is normal. Reads only, never throws: an error gives an empty list and one
    /// log line.
    /// </summary>
    public List<MissingChat> Find(CodexProfile profile, bool includeIndexOnly = false, CancellationToken ct = default)
    {
        try
        {
            var rows = ThreadRows(profile.CodexHome);
            var indexed = IndexedIds(profile.CodexHome);
            var items = new List<MissingChat>();
            foreach (var (id, (file, facts)) in Rollouts(profile.CodexHome, ct))
            {
                string? reason = null;
                if (!rows.TryGetValue(id, out var row)) reason = facts is null ? "compressed-rollout" : "no-thread-row";
                else if (row.Archived) reason = "archived";
                else if (!CodexChats.ProviderSupported(profile.CodexHome, row.Provider)) reason = "provider-mismatch";
                else if (!indexed.Contains(id)) reason = "not-in-session-index";
                if (reason == "not-in-session-index" && !includeIndexOnly) continue;
                if (reason is null) continue;
                items.Add(new MissingChat("codex", profile.Id, id, file.FullName, reason, reason is "no-thread-row" or "not-in-session-index",
                    facts is null ? "" : Transcript.Sentence(facts.FirstUserText),
                    file.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));
            }
            return [.. items.OrderByDescending(i => i.LastActivity, StringComparer.Ordinal)];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.Invoke($"Find-MissingChats (codex) failed: {ex.Message}");
            return [];
        }
    }

    // a database that cannot be read throws: better nothing than every rollout called unlisted
    private Dictionary<string, (bool Archived, string Provider)> ThreadRows(string codexHome)
    {
        var map = new Dictionary<string, (bool, string)>(Same);
        var database = Path.Combine(codexHome, "state_5.sqlite");
        if (!File.Exists(database)) return map;
        var snapshot = SqliteReader.Snapshot(database, log);
        try
        {
            using var reader = new SqliteReader(snapshot);
            foreach (var row in reader.Query("select id, archived, model_provider from threads"))
                map[CodexChats.Text(row, "id") ?? ""] = (CodexChats.Text(row, "archived") is not ("0" or null), CodexChats.Text(row, "model_provider") ?? "");
        }
        finally { SqliteReader.Remove(snapshot); }
        return map;
    }

    // the newest file per thread id; a .zst one gets its id from its name and has no facts
    private static Dictionary<string, (FileInfo File, Facts? Facts)> Rollouts(string codexHome, CancellationToken ct)
    {
        var byId = new Dictionary<string, (FileInfo File, Facts? Facts)>(Same);
        var sessions = new DirectoryInfo(Path.Combine(codexHome, "sessions"));
        if (!sessions.Exists) return byId;
        // a junction that leads nowhere would otherwise throw and hide every rollout
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in sessions.EnumerateFiles("rollout-*", options))
        {
            ct.ThrowIfCancellationRequested();
            if (!Regex.IsMatch(file.Name, @"\.jsonl(\.zst)?\z", RegexOptions.IgnoreCase)) continue;
            Facts? facts = null;
            var id = "";
            if (file.Name.EndsWith(".zst", StringComparison.OrdinalIgnoreCase))
                id = Regex.Match(file.Name, @"([0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})\.jsonl\.zst\z").Groups[1].Value;
            else if (ReadFacts(file.FullName) is { } read) (facts, id) = (read, read.Id);
            if (id.Length == 0 || facts?.Subagent == true) continue;
            if (!byId.TryGetValue(id, out var other) || other.File.LastWriteTimeUtc < file.LastWriteTimeUtc) byId[id] = (file, facts);
        }
        return byId;
    }

    // the session_meta line and the first user message that is not injected context; null without a session_meta line
    private static Facts? ReadFacts(string path)
    {
        JsonObject? meta = null;
        var first = "";
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while ((meta is null || first.Length == 0) && reader.ReadLine() is { } line)
        {
            if (!line.StartsWith('{')) continue;
            var isMeta = meta is null && line.Contains("\"session_meta\"");
            var isUser = first.Length == 0 && line.Contains("\"role\":\"user\"");
            if (!isMeta && !isUser) continue;
            if (Object(line) is not { } o) continue;
            var type = o["type"]?.ToString();
            if (isMeta && type == "session_meta") meta = o["payload"] as JsonObject;
            else if (isUser && type == "response_item" && o["payload"] is JsonObject p && p["type"]?.ToString() == "message" &&
                     p["role"]?.ToString() == "user")
            {
                var text = string.Join("\n", (p["content"] as JsonArray ?? []).Select(c => (c as JsonObject)?["text"]?.ToString() ?? "").Where(t => t.Length > 0));
                if (!CodexRollout.IsSystemMessage(text)) first = text.Trim();
            }
        }
        if (meta is null) return null;
        var subagent = meta["source"] is JsonObject source && source.ContainsKey("subagent");
        return new Facts(meta["id"]?.ToString() ?? "", meta["model_provider"]?.ToString() ?? "", first, subagent);
    }

    private static JsonObject? Object(string line)
    {
        try
        {
            var o = JsonNode.Parse(line) as JsonObject;
            _ = o?.Count; // a duplicated name only shows when the object is first used
            return o;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return null; }
    }

    // ---- session_index.jsonl ----------------------------------------------------------------------------------------------

    public static HashSet<string> IndexedIds(string codexHome)
    {
        var ids = new HashSet<string>(Same);
        var file = Path.Combine(codexHome, "session_index.jsonl");
        if (!File.Exists(file)) return ids;
        foreach (var line in Encoding.UTF8.GetString(ChatReader.ReadShared(file)).Split('\n'))
            if (Object(line.Trim().TrimStart((char)0xFEFF))?["id"]?.ToString() is { Length: > 0 } id) ids.Add(id);
        return ids;
    }

    private void Append(string codexHome, IReadOnlyList<(string Id, string Name, DateTime Updated)> entries)
    {
        var file = Path.Combine(codexHome, "session_index.jsonl");
        var have = IndexedIds(codexHome);
        var lines = entries.Where(e => have.Add(e.Id)).Select(e => new JsonObject
        {
            ["id"] = e.Id, ["thread_name"] = e.Name,
            ["updated_at"] = e.Updated.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture),
        }.ToJsonString(Compact)).ToList();
        if (lines.Count == 0) return;
        var old = File.Exists(file) ? ChatReader.ReadShared(file) : [];
        var lead = old.Length > 0 && old[^1] != '\n' ? "\n" : "";
        writer.WriteBytes(file, [.. old, .. new UTF8Encoding(false).GetBytes(lead + string.Join('\n', lines) + "\n")], op: "chat-rebuild");
    }

    // ---- repair -----------------------------------------------------------------------------------------------------------

    public RepairPlan Plan(string profileId, IReadOnlyList<MissingChat> items)
    {
        var (rows, refused) = Run(profileId, items, null);
        return new RepairPlan(profileId, items, rows, refused);
    }

    /// <summary>
    /// Checks again against what is on disk now; only what the plan offered is done. A registered thread is correct state, so
    /// a later failure to add its index line does not undo it.
    /// </summary>
    public RepairResult Apply(RepairPlan plan)
    {
        var (rows, refused) = Run(plan.ProfileId, plan.Items, plan);
        return new RepairResult(rows, refused);
    }

    // approved null: nothing is written, the rows say what would be done
    private (List<RepairRow> Rows, string Refused) Run(string profileId, IReadOnlyList<MissingChat> items, RepairPlan? approved)
    {
        RepairRow Row(MissingChat item, string status, string reason, string action = "none") => new(item.Id, item.Path, action, status, reason);
        var profile = profiles().FirstOrDefault(p => Same.Equals(p.Id, profileId));
        if (profile is null) return (items.Select(i => Row(i, Skipped, "no-profile")).ToList(), "");
        if (!guard.TestCodex(profile.IsDefault, profile.UserDataDir).Idle)
            return (items.Select(i => Row(i, Skipped, "profile-running")).ToList(), "profile-running");

        var indexed = IndexedIds(profile.CodexHome);
        var sessions = Path.GetFullPath(Path.Combine(profile.CodexHome, "sessions")).TrimEnd('\\') + "\\";
        var rows = new List<RepairRow>();
        var lines = new List<(int At, (string Id, string Name, DateTime Updated) Entry)>();
        for (var n = 0; n < items.Count; n++)
        {
            var item = items[n];
            if (approved is not null && approved.Rows[n].Status != WouldDo) { rows.Add(approved.Rows[n]); continue; }
            rows.Add(One(item));
        }
        if (lines.Count == 0) return (rows, "");
        try
        {
            Append(profile.CodexHome, lines.Select(l => l.Entry).ToList());
            foreach (var (at, _) in lines)
                if (rows[at].Action == Index) rows[at] = rows[at] with { Status = Done };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var message = "index-not-updated: " + ex.Message;
            foreach (var (at, _) in lines)
                rows[at] = rows[at] with { Status = rows[at].Action == Index ? Failed : Done, Reason = message };
        }
        return (rows, "");

        RepairRow One(MissingChat item)
        {
            if (item.Harness != "codex") return Row(item, Skipped, "unsupported-harness");
            if (!item.Fixable) return Row(item, Skipped, item.Reason);
            if (!File.Exists(item.Path)) return Row(item, Skipped, "rollout-missing");
            if (!Path.GetFullPath(item.Path).StartsWith(sessions, StringComparison.OrdinalIgnoreCase)) return Row(item, Skipped, "id-mismatch");
            var packed = item.Path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase);
            var facts = packed ? null : ReadFacts(item.Path);
            if (packed && item.Reason == "no-thread-row") return Row(item, Skipped, "compressed-rollout");
            if (!packed && facts is null) return Row(item, Skipped, "unreadable-rollout");
            if (facts is not null ? !Same.Equals(facts.Id, item.Id) : !Regex.IsMatch(item.Id, CodexImport.Uuid)) return Row(item, Skipped, "id-mismatch");
            // the name and time the index line gets; at = this item's row
            (int, (string, string, DateTime)) Line() => (rows.Count, (item.Id, Name(profile, item.Id, facts), File.GetLastWriteTimeUtc(item.Path)));

            if (item.Reason == "not-in-session-index")
            {
                if (!indexed.Add(item.Id)) return Row(item, Skipped, "already-in-index");
                if (approved is not null) lines.Add(Line());
                return Row(item, WouldDo, "", Index);
            }
            if (item.Reason != "no-thread-row") return Row(item, Skipped, item.Reason);
            if (!CodexChats.ProviderSupported(profile.CodexHome, facts!.Provider)) return Row(item, Skipped, "provider-mismatch");
            if (approved is null) return Row(item, WouldDo, "", Register);
            try
            {
                if (!register(profile, item.Id)) return Row(item, Failed, "not-registered", Register);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                return Row(item, Failed, "not-registered: " + ex.Message, Register);
            }
            if (indexed.Add(item.Id)) lines.Add(Line());
            return Row(item, Done, "", Register);
        }
    }

    // the title of the threads row, else the first sentence of the first user message
    private string Name(CodexProfile profile, string id, Facts? facts)
    {
        string? title = null;
        try { title = CodexChats.ThreadRow(profile, id, log) is { } row ? CodexChats.Text(row, "title") : null; }
        catch (IOException) { }
        if (!string.IsNullOrEmpty(title)) return title;
        var name = Transcript.Sentence(facts?.FirstUserText);
        return name.Length > 0 ? name : "Recovered chat " + id[..Math.Min(8, id.Length)];
    }
}
