using System.Text.Json;

namespace Switcher.Core;

/// <summary>What a program answered; a caller gets null for one that could not be run or did not end in time.</summary>
public sealed record OrcaReply(int Exit, string Out);

/// <summary>
/// What may be done with Orca's workers (UI-51), decided on what its CLI says now, not on the listing. It only asks and, when
/// told to, releases a worker or removes a worktree; it never starts Orca and never forces.
/// </summary>
/// <param name="cli">orca.exe with these arguments.</param>
/// <param name="git">git.exe with these arguments, in a folder.</param>
/// <param name="workspaces">Orca's workspaces folder: only worktrees below it are ever removed.</param>
public sealed partial class OrcaClean(Func<IReadOnlyList<string>, OrcaReply?> cli, Func<string, IReadOnlyList<string>, OrcaReply?> git, string workspaces)
{
    private static readonly string[] Busy = ["working", "blocked", "waiting"];

    internal sealed record Now(string Verdict, string Terminal, string Workspace);

    /// <summary>What Orca says, each question asked once and only when needed. For one request: never kept for a later one.</summary>
    public sealed class Answers
    {
        private readonly Lazy<string> off;
        private readonly Lazy<bool> busyKnown;
        private readonly Lazy<OrcaCleanupReport> report;
        private Dictionary<string, Now>? dispatches;
        private List<JsonElement>? agents;

        internal Answers(OrcaClean cli)
        {
            off = new(cli.Unreachable);
            report = new(() => Off.Length > 0 ? NoReport(NotRunning) : cli.Report());
            busyKnown = new(() => (dispatches = cli.Dispatches("")) is not null && (agents = cli.Agents()?.ToList()) is not null);
        }

        /// <summary>"" when Orca's runtime answers, else why nothing can be cleaned.</summary>
        public string Off => off.Value;

        /// <summary>What Orca's own Workspace Cleanup did last and does next (UI-51C).</summary>
        public OrcaCleanupReport Report => report.Value;

        internal bool Known(out IEnumerable<Now> all, out IEnumerable<JsonElement> chats)
        {
            var known = busyKnown.Value;
            (all, chats) = (dispatches?.Values ?? Enumerable.Empty<Now>(), agents ?? Enumerable.Empty<JsonElement>());
            return known;
        }
    }

    public Answers Ask() => new(this);

    // {ok, result}: the result, or null when the call failed
    private JsonElement? Call(params string[] args)
    {
        if (cli([.. args, "--json"]) is not { Exit: 0 } reply) return null;
        try
        {
            using var doc = JsonDocument.Parse(reply.Out);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True
                && doc.RootElement.TryGetProperty("result", out var result) ? result.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string Text(JsonElement e, params string[] path)
    {
        foreach (var name in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out e)) return "";
        return e.ValueKind == JsonValueKind.String ? e.GetString()! : "";
    }

    private static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray() : [];

    /// <summary>"" when Orca's runtime answers, else why nothing can be cleaned.</summary>
    public string Unreachable() =>
        Call("status") is { } status && status.TryGetProperty("runtime", out var runtime)
            && runtime.TryGetProperty("reachable", out var reachable) && reachable.ValueKind == JsonValueKind.True
            ? "" : "Orca is not running, so what its workers are doing is not known.";

    // every dispatch of a Run, or of all of them; null when a page failed
    private Dictionary<string, Now>? Dispatches(string run)
    {
        var found = new Dictionary<string, Now>(StringComparer.Ordinal);
        var cursor = "";
        do
        {
            string[] args = ["orchestration", "worker-list", "--full", "--limit", "100", .. run.Length > 0 ? new[] { "--run", run } : [],
                .. cursor.Length > 0 ? new[] { "--cursor", cursor } : []];
            if (Call(args) is not { } page) return null;
            foreach (var w in Items(page, "workers"))
                found[Text(w, "dispatchId")] = new(Text(w, "projection", "liveness", "verdict"), Text(w, "terminalState"),
                    Text(w, "projection", "workspace", "id"));
            cursor = Text(page, "page", "nextCursor");
        } while (cursor.Length > 0);
        return found;
    }

    private static bool MayStillRun(Now now) => now.Verdict != "exited" && now.Terminal != "released";

    private IEnumerable<JsonElement>? Agents() => Call("agent", "list") is { } result ? Items(result, "agents").ToList() : null;

    /// <summary>"" when the worker is at rest now, else why it is left alone.</summary>
    public string Blocked(OrcaWorker worker)
    {
        if (Unreachable() is { Length: > 0 } off) return off;
        const string Unknown = "Orca did not answer, so whether this worker is at rest is not known.";
        foreach (var run in worker.Dispatches.GroupBy(d => d.RunId))
        {
            if (Dispatches(run.Key) is not { } now) return Unknown;
            foreach (var dispatch in run)
            {
                if (!now.TryGetValue(dispatch.Id, out var seen)) return $"Orca no longer lists the dispatch {dispatch.Id}.";
                if (seen.Verdict == "live") return "This worker is live in Orca.";
                if (MayStillRun(seen)) return "Orca cannot tell whether this worker is still running.";
            }
        }
        if (Agents() is not { } agents) return Unknown;
        return worker.SessionId.Length > 0 && agents.Any(a => Text(a, "orcaSessionId") == worker.SessionId && Busy.Contains(Text(a, "state")))
            ? "Its chat is working or waiting in Orca." : "";
    }

    /// <summary>Releases every dispatch of the worker: "" when all are released (or already were), else why not.</summary>
    public string Release(OrcaWorker worker)
    {
        foreach (var dispatch in worker.Dispatches)
        {
            // an ok answer is not enough: "retained" released nothing (no terminal of Orca's, or a tab kept open and maybe being
            // read), and "release_pending" is not done yet
            if (Call("orchestration", "worker-release", "--dispatch", dispatch.Id) is not { } result
                || Text(result, "state") is not ("released" or "already_released"))
                return $"Orca did not release the dispatch {dispatch.Id}; nothing was deleted.";
        }
        return "";
    }

    private static bool Same(string a, string b) => string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static string PathOf(string worktreeId) =>
        worktreeId.Contains("::") ? worktreeId[(worktreeId.IndexOf("::", StringComparison.Ordinal) + 2)..].Replace('/', '\\') : "";

    /// <summary>"" when this worktree may be removed, else why not. Orca is asked only when there is something to remove.</summary>
    /// <param name="asked">Shared by the worktrees of one listing; null: Orca is asked now.</param>
    public string WorktreeBlocked(string path, IReadOnlyList<OrcaWorker> workers, Answers? asked = null)
    {
        if (!StorageGuard.PathAllowed(path, [workspaces])) return "Only worktrees in Orca's workspaces folder are removed here.";
        if (!Directory.Exists(path)) return "The folder is not there.";
        if (workers.Any(w => w.State == "live" && Same(w.Workspace, path))) return "A live worker uses it.";
        if (git(path, ["status", "--porcelain"]) is not { Exit: 0 } status) return "Git could not read it.";
        if (status.Out.Trim().Length > 0) return "It has uncommitted changes.";
        // no upstream counts as unpushed
        if (git(path, ["log", "--oneline", "@{u}.."]) is not { Exit: 0 } ahead) return "Its branch has no upstream, so its commits count as unpushed.";
        if (ahead.Out.Trim().Length > 0) return "It has unpushed commits.";
        asked ??= Ask();
        if (asked.Off.Length > 0) return asked.Off;
        if (!asked.Known(out var now, out var agents)) return "Orca did not answer, so whether it is in use is not known.";
        if (now.Any(d => MayStillRun(d) && Same(PathOf(d.Workspace), path))) return "A worker in it may still be running.";
        return agents.Any(a => Busy.Contains(Text(a, "state")) && Same(PathOf(Text(a, "worktreeId")), path)) ? "An agent is working in it." : "";
    }

    /// <summary>Through Orca, never with --force: "" when removed.</summary>
    public string RemoveWorktree(string worktreeId) => Call("worktree", "rm", "--worktree", "id:" + worktreeId) is null
        ? "Orca did not remove the worktree." : "";
}
