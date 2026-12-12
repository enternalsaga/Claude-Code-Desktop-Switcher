using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>One dispatch of Orca's, the unit a release takes.</summary>
public sealed record OrcaDispatch(string Id, string RunId);

/// <summary>
/// An Orca worker (UI-51): one conversation and every dispatch that was run in it, so that a transcript is listed once. Harness and
/// ProviderId are "" when Orca's data does not say which conversation it is. State: live, done or released.
/// </summary>
public sealed record OrcaWorker(string Id, string Name, string Role, string Project, string Workspace, string WorktreeId, string RunId,
    string State, string Harness, string ProviderId, string SessionId, IReadOnlyList<OrcaDispatch> Dispatches);

/// <summary><paramref name="Problem"/>: why the databases could not be read, "" when they were.</summary>
public sealed record OrcaListing(IReadOnlyList<OrcaWorker> Workers, string Problem);

public sealed record OrcaData(string Name, long Bytes);

/// <summary>
/// Orca's own databases, read where they are and read-only: nothing is copied and no pragma writes. The schema is Orca's own and
/// changes between releases, so the columns used are checked first and a difference is a reason, not a failure.
/// </summary>
public static partial class OrcaWorkers
{
    private static readonly (string Table, string[] Columns)[] Needed =
    [
        ("tasks", ["id", "task_title"]),
        ("dispatch_contexts", ["id", "run_id", "task_id", "assignee_orca_session_id", "status"]),
        ("worker_dispatches", ["dispatch_id", "state", "worktree_id"]),
        ("worker_terminal_resources", ["owner_dispatch_id", "release_state"]),
    ];

    private static readonly string[] Settled = ["succeeded", "failed", "stopped", "abandoned"];

    private sealed record Conversation(string Harness, string Id, string Name);

    private sealed record Row(string Dispatch, string Run, string Session, string Task, string Status, string State, string Worktree, string Release);

    public static OrcaListing Read(string dataDir, string handoffDir)
    {
        try
        {
            using var db = Open(Path.Combine(dataDir, "orchestration.db"));
            foreach (var (table, columns) in Needed) Require(db, table, columns);
            var rows = db.Query(
                    "select d.id d, d.run_id run, d.assignee_orca_session_id sid, t.task_title name, d.status status, w.state state, " +
                    "w.worktree_id worktree, r.release_state release from dispatch_contexts d left join tasks t on t.id = d.task_id " +
                    "left join worker_dispatches w on w.dispatch_id = d.id " +
                    "left join worker_terminal_resources r on r.owner_dispatch_id = d.id order by d.rowid desc")
                .Select(r => new Row(Text(r, "d"), Text(r, "run"), Text(r, "sid"), Text(r, "name"), Text(r, "status"), Text(r, "state"),
                    Text(r, "worktree"), Text(r, "release")))
                // a dispatch with several terminal rows is listed once; a released one counts
                .GroupBy(r => r.Dispatch).Select(g => g.FirstOrDefault(r => r.Release == "released") ?? g.First()).ToList();
            var conversations = Conversations(dataDir);
            var handoffs = Handoffs(handoffDir);
            return new(rows.GroupBy(r => Identity(r, conversations, handoffs)).Select(g => Worker([.. g], conversations, handoffs)).ToList(), "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new([], ex.Message); }
    }

    // read-only, and never anything more. A log left without its index (a crash) would make SQLite write one here
    internal static SqliteReader Open(string path)
    {
        if (new FileInfo(path + "-wal") is { Exists: true, Length: > 0 } && !File.Exists(path + "-shm"))
            throw new IOException($"{Path.GetFileName(path)}-wal was left without its index; open Orca once");
        return new SqliteReader(path);
    }

    private static void Require(SqliteReader db, string table, string[] columns)
    {
        var there = db.Query($"PRAGMA table_info({table})").Select(r => Text(r, "name")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (columns.FirstOrDefault(c => !there.Contains(c)) is { } missing)
            throw new IOException($"Orca's database has another schema: {table}.{missing} is missing");
    }

    private static string Text(Dictionary<string, object?> row, string column) => row.GetValueOrDefault(column)?.ToString() ?? "";

    // the provider's own id of every chat Orca knows: sessionId (Claude), threadId (Codex), nativeId (Antigravity)
    private static Dictionary<string, Conversation> Conversations(string dataDir)
    {
        var found = new Dictionary<string, Conversation>(StringComparer.Ordinal);
        using var db = Open(Path.Combine(dataDir, "agent-session-domain.db"));
        Require(db, "agent_session_records", ["session_id", "record_json"]);
        foreach (var row in db.Query("select session_id, record_json from agent_session_records"))
        {
            try
            {
                using var doc = JsonDocument.Parse(Text(row, "record_json"));
                var root = doc.RootElement;
                var harness = Json(root, "provider");
                var id = "";
                if (root.TryGetProperty("providerHandleChain", out var chain) && chain.ValueKind == JsonValueKind.Array)
                    foreach (var link in chain.EnumerateArray())
                        if (link.ValueKind == JsonValueKind.Object && link.TryGetProperty("handle", out var handle))
                            id = new[] { "sessionId", "threadId", "nativeId" }.Select(n => Json(handle, n)).FirstOrDefault(v => v.Length > 0) ?? id;
                if (id.Length > 0) found[Text(row, "session_id")] = new(harness, id, Json(root, "conversationName"));
            }
            // one record of another shape loses only its own chat
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        }
        return found;
    }

    private static string Json(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    // ~/.claude/handoffs/orca/*.json: the only trace of the conversation of a terminal worker, when the skill wrote it down
    private static Dictionary<string, Conversation> Handoffs(string folder)
    {
        var found = new Dictionary<string, Conversation>(StringComparer.Ordinal);
        if (!Directory.Exists(folder)) return found;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("panes", out var panes)
                    || panes.ValueKind != JsonValueKind.Array) continue;
                foreach (var pane in panes.EnumerateArray())
                {
                    var session = Json(pane, "sessionId");
                    var harness = Json(pane, "ai") switch { "agy" => "antigravity", var ai => ai };
                    if (session.Length == 0 || harness is not ("claude" or "codex" or "antigravity")) continue;
                    foreach (var dispatch in new[] { Json(pane, "dispatch"), Json(pane, "dispatchId") }.Where(d => d.Length > 0))
                        found[dispatch] = new(harness, session, Json(pane, "title"));
                }
            }
            // one broken file is no reason to list nothing
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    private static Conversation? Of(Row row, Dictionary<string, Conversation> byChat, Dictionary<string, Conversation> byDispatch) =>
        byChat.GetValueOrDefault(row.Session) ?? byDispatch.GetValueOrDefault(row.Dispatch);

    private static string Identity(Row row, Dictionary<string, Conversation> byChat, Dictionary<string, Conversation> byDispatch) =>
        Of(row, byChat, byDispatch) is { } c ? $"{c.Harness}:{c.Id}" : row.Session.Length > 0 ? row.Session : row.Dispatch;

    // rows come newest first
    private static OrcaWorker Worker(List<Row> rows, Dictionary<string, Conversation> byChat, Dictionary<string, Conversation> byDispatch)
    {
        var latest = rows[0];
        var conversation = rows.Select(r => Of(r, byChat, byDispatch)).FirstOrDefault(c => c is not null);
        var name = conversation is { Name.Length: > 0 } ? conversation.Name : latest.Task.Length > 0 ? latest.Task : latest.Dispatch;
        var worktree = rows.Select(r => r.Worktree).FirstOrDefault(w => w.Length > 0) ?? "";
        var workspace = worktree.Contains("::") ? worktree[(worktree.IndexOf("::", StringComparison.Ordinal) + 2)..].Replace('/', '\\') : "";
        var state = rows.Any(IsLive) ? "live" : rows.All(r => r.Release == "released") ? "released" : "done";
        return new(conversation is null ? Identity(latest, byChat, byDispatch) : $"{conversation.Harness}:{conversation.Id}", name, Role(name),
            Project(workspace), workspace, worktree, latest.Run, state, conversation?.Harness ?? "", conversation?.Id ?? "",
            latest.Session, rows.Select(r => new OrcaDispatch(r.Dispatch, r.Run)).ToList());
    }

    private static bool IsLive(Row row) => row.Release != "released" && (row.Status == "dispatched" || row.State.Length > 0 && !Settled.Contains(row.State));

    [GeneratedRegex(@"-orchestra\z", RegexOptions.IgnoreCase)] private static partial Regex Orchestra();
    [GeneratedRegex(@"-think(-|\z)", RegexOptions.IgnoreCase)] private static partial Regex Think();
    [GeneratedRegex(@"-work-\d+\z", RegexOptions.IgnoreCase)] private static partial Regex Work();

    public static string Role(string name) => Orchestra().IsMatch(name) ? "orchestra" : Think().IsMatch(name) ? "think"
        : Work().IsMatch(name) ? "work" : name.Contains("review", StringComparison.OrdinalIgnoreCase) ? "reviewer" : "agent";

    /// <summary>The repo of a workspace: a worktree of Orca's or of .worktrees belongs to the folder above it.</summary>
    public static string Project(string workspace)
    {
        var parts = workspace.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var at = Array.FindIndex(parts, p => p.Equals(".worktrees", StringComparison.OrdinalIgnoreCase));
        if (at > 0) return parts[at - 1];
        var orca = Array.FindIndex(parts, p => p.Equals("workspaces", StringComparison.OrdinalIgnoreCase));
        if (orca > 0 && parts[orca - 1].Equals("orca", StringComparison.OrdinalIgnoreCase) && orca + 1 < parts.Length) return parts[orca + 1];
        return parts.Length > 0 ? parts[^1] : "";
    }

    private static readonly string[] Folders = ["ai-vault", "codex-runtime-home", "agy-sessions", "terminal-history", "logs"];
    private static readonly string[] Databases = ["agent-session-domain.db", "orchestration.db"];

    /// <summary>What Orca's folder takes, by a walk of names and sizes only: nothing is opened.</summary>
    public static IReadOnlyList<OrcaData> DataSizes(string dataDir, CancellationToken cancel = default)
    {
        var sizes = Folders.Select(name =>
        {
            cancel.ThrowIfCancellationRequested();
            return new OrcaData(name, StorageGuard.Files(Path.Combine(dataDir, name)).Sum(Length));
        }).ToList();
        sizes.AddRange(Databases.Select(name => new OrcaData(name,
            new[] { "", "-wal" }.Select(s => new FileInfo(Path.Combine(dataDir, name + s))).Where(f => f.Exists).Sum(Length))));
        return sizes;
    }

    // a file of a running app may be gone between the listing and the look
    internal static long Length(FileInfo file)
    {
        try { return file.Length; }
        catch (IOException) { return 0; }
    }
}
