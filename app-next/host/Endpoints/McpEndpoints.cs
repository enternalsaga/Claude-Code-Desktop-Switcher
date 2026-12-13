using Switcher.Core;

namespace Switcher;

[Bridge("mcp.rows")] public sealed record McpRowsRequest : IJobRequest<McpRows>;
/// <summary><paramref name="Action"/> is register or remove, of the rows named by <paramref name="Keys"/>.</summary>
[Bridge("mcp.apply", Write = true)] public sealed record McpApplyRequest(string Action, IReadOnlyList<string> Keys) : IJobRequest<McpRows>;

/// <summary>
/// One app the harness-transcripts server can be registered in. State is registered, stale, missing, no-cli or bad-json;
/// <paramref name="Reason"/> says why it cannot be registered, or what the last action did.
/// </summary>
public sealed record McpRow(string Key, string Name, string State, string Target, string Note, string Reason, bool CanRegister, bool CanRemove);
public sealed record McpRows(IReadOnlyList<McpRow> Rows);

/// <summary>What the MCP bridge works with. Tests give a fake runner and temp files, so no test runs a CLI or touches a config.</summary>
public sealed record McpServices(
    McpRunner Run, string? ServerPath, string? NodePath, Func<IReadOnlyList<CodexProfile>> Codex, string AgyConfig, Func<bool> AgyRunning)
{
    public static McpServices Windows()
    {
        var codex = CodexServices.Windows();
        var agy = AgyServices.Windows();
        return new McpServices(
            McpCli.Runner(exe => exe == "codex" ? codex.App.Find().CodexExe : null),
            McpRegister.ServerPath(Path.GetFullPath(Path.Combine(AppPaths.AppRoot(), ".."))), McpCli.Resolve("node"),
            () => codex.Profiles.Known(),
            McpAgyConfig.DefaultPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
            // the config is the apps' own: a running agy CLI does not hold it
            () => agy.Profiles.Get().Any(p => p.Kind != "cli" && p.Pid is not null));
    }
}

/// <summary>
/// The MCP bridge of Settings: where the harness-transcripts server is registered, and registering or removing it. Claude Code
/// and Codex change their own files through their CLIs; nothing of any config is sent to the page or logged.
/// </summary>
public static class McpEndpoints
{
    private const string Register_ = "register", Remove = "remove";

    private sealed record Target(McpRow Row, CodexProfile? Codex);

    public static void Register(Dispatcher calls, Func<McpServices>? services = null)
    {
        var get = services ?? McpServices.Windows;
        calls.HandleJob<McpRowsRequest, McpRows>((_, progress, cancel) =>
            Task.FromResult(new McpRows(Probe(get(), progress, cancel).Select(t => t.Row).ToList())));
        calls.HandleJob<McpApplyRequest, McpRows>((r, progress, cancel) => Task.FromResult(Apply(get(), r, progress, cancel)));
    }

    private static List<Target> Probe(McpServices s, IProgress<CoreProgress> progress, CancellationToken cancel)
    {
        var node = McpRegister.TestNode(s.Run, s.NodePath);
        var codex = s.Codex();
        var total = codex.Count + 2;
        var targets = new List<Target>();
        Add("claude", "claude", "Claude Code", "~/.claude.json (via claude mcp)", null, () => McpRegister.ClaudeState(s.Run, s.ServerPath));
        foreach (var p in codex)
            Add($"codex:{p.Id}", "codex", $"Codex · {p.Name}", $"{p.Name} config.toml (via codex mcp)", p,
                () => McpRegister.CodexState(s.Run, p.CodexHome, p.UserDataDir ?? "", s.ServerPath));
        Add("antigravity", "antigravity", "Antigravity", s.AgyConfig, null, () => McpAgyConfig.State(s.AgyConfig, s.ServerPath));
        return targets;

        void Add(string key, string harness, string name, string target, CodexProfile? profile, Func<string> state)
        {
            cancel.ThrowIfCancellationRequested();
            progress.Report(new CoreProgress(targets.Count, total, $"Asking {name}…"));
            string now, why = "";
            try { now = state(); }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { (now, why) = ("no-cli", SecretScan.Protect(ex.Message)); }
            var blocked = now switch
            {
                "no-cli" => $"The {harness} command line tool was not found.",
                "bad-json" => "mcp_config.json has invalid JSON.",
                _ => s.ServerPath is null ? @"mcp\harness-transcripts\server.mjs was not found."
                    : !node.Ok ? node.Reason
                    : harness == "codex" && !McpRegister.IsPathSafeForCmd(s.ServerPath) ? "The server path has characters cmd.exe cannot take."
                    : "",
            };
            targets.Add(new Target(new McpRow(key, name, now, target, McpRegister.Note(harness), why.Length > 0 ? why : blocked,
                CanRegister: blocked.Length == 0 && now != "registered", CanRemove: now is "registered" or "stale"), profile));
        }
    }

    private static McpRows Apply(McpServices s, McpApplyRequest r, IProgress<CoreProgress> progress, CancellationToken cancel)
    {
        if (r.Action is not (Register_ or Remove)) throw new BridgeException(BridgeError.Invalid, $"no MCP action '{r.Action}'");
        var wanted = new HashSet<string>(r.Keys, StringComparer.OrdinalIgnoreCase);
        var done = new Dictionary<string, string>();
        // asked again here: only what can be done now is done, whatever the page last showed
        foreach (var target in Probe(s, progress, cancel))
        {
            var row = target.Row;
            if (!wanted.Contains(row.Key) || !(r.Action == Register_ ? row.CanRegister : row.CanRemove)) continue;
            cancel.ThrowIfCancellationRequested();
            progress.Report(new CoreProgress(0, 0, $"{(r.Action == Register_ ? "Registering in" : "Removing from")} {row.Name}…"));
            try { done[row.Key] = Change(s, r.Action, target); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                done[row.Key] = SecretScan.Protect(ex.Message);
            }
        }
        return new McpRows(Probe(s, progress, cancel)
            .Select(t => done.TryGetValue(t.Row.Key, out var said) && said.Length > 0 ? t.Row with { Reason = said } : t.Row).ToList());
    }

    /// <returns>What the person still has to do, or nothing.</returns>
    private static string Change(McpServices s, string action, Target target)
    {
        var register = action == Register_;
        var stale = target.Row.State == "stale";
        if (target.Codex is { } p)
        {
            var data = p.UserDataDir ?? "";
            if (!register || stale) McpRegister.UnregisterCodex(s.Run, p.CodexHome, data);
            if (register) McpRegister.RegisterCodex(s.Run, p.CodexHome, data, McpRegister.Spec(s.ServerPath!));
        }
        else if (target.Row.Key == "claude")
        {
            if (!register || stale) McpRegister.UnregisterClaude(s.Run);
            if (register) McpRegister.RegisterClaude(s.Run, McpRegister.Spec(s.ServerPath!));
        }
        else
        {
            var restart = register
                ? McpAgyConfig.Register(s.AgyConfig, McpRegister.Spec(s.ServerPath!), DateTime.Now, s.AgyRunning)
                : McpAgyConfig.Unregister(s.AgyConfig, DateTime.Now, s.AgyRunning);
            return restart ? "Antigravity needs a restart to pick this up." : "";
        }
        return "";
    }
}
