using System.Text.Json;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>A temp "Orca": the two databases with the columns that are read, and a CLI that answers from here and records its calls.</summary>
internal sealed class OrcaFixture : IDisposable
{
    public readonly TempFolder Temp = new();
    public readonly List<string> Calls = [];
    /// <summary>Verdict and terminal state per dispatch, as worker-list would say them.</summary>
    public readonly Dictionary<string, (string Verdict, string Terminal, string Worktree)> Live = new();
    public readonly Dictionary<string, (string State, string Worktree)> AgentStates = new();
    public readonly Dictionary<string, OrcaReply?> Releases = new();
    public bool Reachable = true;
    public OrcaReply? Report = new(0, """{"ok":true,"result":{"runs":[],"running":false,"nextRunAt":null}}""");
    public OrcaReply? Preview = new(0, """{"ok":true,"result":{"evaluatedAt":1,"rows":[]}}""");
    public string GitStatus = "", GitAhead = "";
    public bool NoUpstream;

    public string Data => Path.Combine(Temp.Path, "orca");
    public string Handoffs => Path.Combine(Temp.Path, "handoffs");
    public string Workspaces => Path.Combine(Temp.Path, "orca-workspaces");

    public OrcaFixture()
    {
        Database("orchestration.db",
            "create table tasks(id text, task_title text)",
            "create table dispatch_contexts(id text, run_id text, task_id text, assignee_orca_session_id text, status text)",
            "create table worker_dispatches(dispatch_id text, state text, worktree_id text)",
            "create table worker_terminal_resources(owner_dispatch_id text, release_state text)");
        Database("agent-session-domain.db", "create table agent_session_records(session_id text, record_json text)");
    }

    public void Dispose() => Temp.Dispose();

    /// <summary>A profile's state database, made anew by these statements.</summary>
    public string Profile(string id, params string[] statements)
    {
        var path = Temp.Write($@"orca\profiles\{id}\profile-state.db", "");
        using var db = new SqliteWriter(path);
        foreach (var sql in statements) db.Query(sql);
        return path;
    }

    /// <summary>A profile whose settings document is this text; null: it has none.</summary>
    public string Settings(string? payload, string profile = "local-default")
    {
        var path = Profile(profile, "create table profile_state_documents(domain text, payload text)");
        if (payload is null) return path;
        using var db = new SqliteWriter(path);
        db.Query("insert into profile_state_documents values('settings', ?)", [payload]);
        return path;
    }

    public void Index(string json) => Temp.Write(@"orca\orca-profile-index.json", json);

    private void Database(string name, params string[] statements)
    {
        var path = Temp.Write(@"orca\" + name, "");
        using var db = new SqliteWriter(path);
        foreach (var sql in statements) db.Query(sql);
    }

    private void Run(string name, string sql, params string[] values)
    {
        using var db = new SqliteWriter(Path.Combine(Data, name));
        db.Query(sql, values);
    }

    public void Dispatch(string id, string session, string title, string state = "succeeded", string release = "released",
        string worktree = "", string run = "run_1", string status = "completed")
    {
        Run("orchestration.db", "insert into tasks values(?, ?)", "task_" + id, title);
        Run("orchestration.db", "insert into dispatch_contexts values(?, ?, ?, ?, ?)", id, run, "task_" + id, session, status);
        Run("orchestration.db", "insert into worker_dispatches values(?, ?, ?)", id, state, worktree);
        Run("orchestration.db", "insert into worker_terminal_resources values(?, ?)", id, release);
        Live[id] = ("exited", release, worktree);
    }

    public void Chat(string session, string provider, string providerId, string name)
    {
        var field = provider switch { "codex" => "threadId", "antigravity" => "nativeId", _ => "sessionId" };
        Run("agent-session-domain.db", "insert into agent_session_records values(?, ?)", session, JsonSerializer.Serialize(new
        {
            provider, conversationName = name,
            providerHandleChain = new[] { new { handle = new Dictionary<string, string> { [field] = providerId } } },
        }));
    }

    private static OrcaReply Ok(object result) => new(0, JsonSerializer.Serialize(new { ok = true, result }));

    public OrcaReply? Cli(IReadOnlyList<string> args)
    {
        Calls.Add(string.Join(' ', args));
        return args switch
        {
            ["status", ..] => Ok(new { runtime = new { reachable = Reachable } }),
            ["orchestration", "worker-list", ..] => Ok(new
            {
                workers = Live.Select(w => new
                {
                    dispatchId = w.Key, terminalState = w.Value.Terminal,
                    projection = new { liveness = new { verdict = w.Value.Verdict }, workspace = new { id = w.Value.Worktree } },
                }),
                page = new { nextCursor = (string?)null },
            }),
            ["agent", "list", ..] => Ok(new { agents = AgentStates.Select(a => new { orcaSessionId = a.Key, state = a.Value.State, worktreeId = a.Value.Worktree }) }),
            ["orchestration", "worker-release", "--dispatch", var id, ..] => Releases.TryGetValue(id, out var reply) ? reply : Ok(new { dispatchId = id, state = "already_released", processAction = "none", archive = "transcript captured" }),
            ["worktree", "rm", ..] => Ok(new { }),
            ["workspace", "cleanup", "report", ..] => Report,
            ["workspace", "cleanup", "preview", ..] => Preview,
            _ => null,
        };
    }

    public OrcaReply? Git(string folder, IReadOnlyList<string> args) =>
        args[0] == "status" ? new(0, GitStatus) : NoUpstream ? new(128, "") : new(0, GitAhead);

    public OrcaClean Cleaner() => new(Cli, Git, Workspaces);

    public OrcaListing Read() => OrcaWorkers.Read(Data, Handoffs);
}
