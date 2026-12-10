using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The CLIs are doubles and the config is a file in a temp folder: no real MCP entry or server is touched.</summary>
public sealed class McpTests : IDisposable
{
    private readonly TempFolder tmp = new();
    private readonly List<(string Exe, string Args, IReadOnlyDictionary<string, string>? Env)> ran = [];

    public void Dispose() => tmp.Dispose();

    private McpRunner Answer(int exit = 0, string output = "", string error = "") => (exe, args, env) =>
    {
        ran.Add((exe, string.Join(' ', args), env));
        return new(exit, output, error);
    };

    private static JsonNode Golden(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "McpMirror", name + ".json")))!;

    private static string Text(JsonNode node, string name) => node[name]!.GetValue<string>();

    private const string Server = @"C:\apps\switcher\mcp\harness-transcripts\server.mjs";

    [Fact]
    public void PathsNodeVersionsAndTheClaudePayloadAreAsInPowerShell()
    {
        foreach (var row in Golden("outputs").AsArray())
            Assert.True(row!["named"]!.GetValue<bool>() == McpRegister.OutputNamesPath(Text(row, "text"), Server), Text(row, "text"));
        foreach (var row in Golden("safe").AsArray())
            Assert.True(row!["safe"]!.GetValue<bool>() == McpRegister.IsPathSafeForCmd(Text(row, "path")), Text(row, "path"));
        foreach (var row in Golden("node").AsArray())
        {
            var node = McpRegister.ParseNode(Text(row!, "input"), "node");
            Assert.Equal((row!["ok"]!.GetValue<bool>(), Text(row, "version"), Text(row, "reason")), (node.Ok, node.Version, node.Reason));
        }
        Assert.Equal(Text(Golden("claude"), "json"), McpRegister.ClaudeJson(McpRegister.Spec(Server)));
    }

    [Fact]
    public void ClaudeAndCodexAreChangedThroughTheirClisOnly()
    {
        var spec = McpRegister.Spec(Server);
        McpRegister.RegisterClaude(Answer(), spec);
        McpRegister.RegisterCodex(Answer(), @"C:\codex\work", @"C:\codex\work-ui", spec);
        McpRegister.UnregisterClaude(Answer());
        McpRegister.UnregisterCodex(Answer(), @"C:\codex\work", @"C:\codex\work-ui");

        Assert.Equal(["claude", "codex", "claude", "codex"], ran.Select(r => r.Exe));
        Assert.StartsWith("mcp add-json harness-transcripts {\"type\":\"stdio\"", ran[0].Args);
        Assert.EndsWith("--scope user", ran[0].Args);
        Assert.Equal($"mcp add harness-transcripts -- node {Server}", ran[1].Args);
        Assert.Equal(@"C:\codex\work", ran[1].Env!["CODEX_HOME"]);
        Assert.Equal("mcp remove harness-transcripts", ran[3].Args);
        Assert.Null(ran[0].Env);

        var failed = Assert.Throws<McpException>(() => McpRegister.RegisterClaude(Answer(1, error: "no"), spec));
        Assert.Equal("claude mcp add-json failed (exit 1): no", failed.Message);
        var count = ran.Count;
        Assert.Throws<McpException>(() => McpRegister.RegisterCodex(Answer(), @"C:\codex\work", "", McpRegister.Spec(@"C:\a&b\server.mjs")));
        Assert.Throws<McpException>(() => McpRegister.UnregisterCodex(Answer(), "", ""));
        Assert.Equal(count, ran.Count);

        // claude as an npm shim: cmd.exe would read the JSON again
        var unsafeSpec = McpRegister.Spec(@"C:\a&b\server.mjs");
        var refused = Assert.Throws<McpException>(() => McpRegister.RegisterClaude(Answer(), unsafeSpec, resolve: _ => @"C:\npm\claude.CMD"));
        Assert.Contains("unsafe cmd.exe characters", refused.Message);
        Assert.Equal(count, ran.Count);
        McpRegister.RegisterClaude(Answer(), unsafeSpec, resolve: _ => @"C:\bin\claude.exe");
        McpRegister.RegisterClaude(Answer(), spec, resolve: _ => @"C:\npm\claude.cmd");
        Assert.Equal(count + 2, ran.Count);
    }

    [Fact]
    public void TheStateComesFromWhatTheCliSays()
    {
        Assert.Equal("registered", McpRegister.ClaudeState(Answer(0, "Args: " + Server), Server));
        Assert.Equal("stale", McpRegister.ClaudeState(Answer(0, @"Args: C:\old\server.mjs"), Server));
        Assert.Equal("missing", McpRegister.ClaudeState(Answer(1), Server));
        Assert.Equal("no-cli", McpRegister.ClaudeState((_, _, _) => throw new FileNotFoundException("Command not found: claude"), Server));
        Assert.Throws<McpException>(() => McpRegister.ClaudeState((_, _, _) => throw new McpException("timeout: claude"), Server));
    }

    [Fact]
    public void TheRealRunnerPassesTheEnvironmentToTheChildOnlyAndStopsARunThatHangs()
    {
        var run = McpCli.Runner();
        var said = run("cmd.exe", ["/c", "echo", "%SWITCHER_TEST_VALUE%"], new Dictionary<string, string> { ["SWITCHER_TEST_VALUE"] = "child-only" });
        Assert.Equal("child-only", said.StdOut.Trim());
        Assert.Null(Environment.GetEnvironmentVariable("SWITCHER_TEST_VALUE"));
        Assert.Null(McpCli.Resolve("claude", tmp.Path));
        var shim = tmp.Write("codex.cmd", "@echo off");
        Assert.Equal(shim, McpCli.Resolve("codex", tmp.Path));
        var slow = McpCli.Runner(timeout: TimeSpan.FromSeconds(1));
        Assert.StartsWith("timeout:", Assert.Throws<McpException>(() => slow("cmd.exe", ["/c", "ping", "-n", "30", "127.0.0.1"])).Message);
    }

    [Fact]
    public void AntigravityKeepsOtherServersAndABackup()
    {
        var path = tmp.Write(@"antigravity\mcp_config.json", """{"mcpServers":{"other":{"command":"x","env":{"KEY":"v"}}},"extra":1}""");
        var now = new DateTime(2026, 12, 10, 14, 30, 5);
        Assert.Equal("missing", McpAgyConfig.State(path, Server));

        Assert.True(McpAgyConfig.Register(path, McpRegister.Spec(Server), now, () => true));

        Assert.Equal("registered", McpAgyConfig.State(path, Server));
        Assert.Equal("stale", McpAgyConfig.State(path, @"C:\elsewhere\server.mjs"));
        var written = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("v", written["mcpServers"]!["other"]!["env"]!["KEY"]!.GetValue<string>());
        Assert.Equal(1, written["extra"]!.GetValue<int>());
        Assert.DoesNotContain("harness-transcripts", File.ReadAllText(path + ".bak-261210-143005"));

        Assert.False(McpAgyConfig.Unregister(path, now.AddSeconds(1)));
        Assert.Equal("missing", McpAgyConfig.State(path, Server));
        Assert.False(McpAgyConfig.Unregister(path, now, () => true)); // nothing left to remove
    }

    [Fact]
    public void ABrokenAntigravityConfigIsLeftAlone()
    {
        var path = tmp.Write("mcp_config.json", "{not json");
        Assert.Equal("bad-json", McpAgyConfig.State(path, Server));
        Assert.StartsWith("bad-json", Assert.Throws<McpException>(() => McpAgyConfig.Register(path, McpRegister.Spec(Server), DateTime.Now)).Message);
        Assert.Equal("{not json", File.ReadAllText(path));
        var fresh = Path.Combine(tmp.Path, "new", "mcp_config.json");
        McpAgyConfig.Register(fresh, McpRegister.Spec(Server), DateTime.Now);
        Assert.Equal("registered", McpAgyConfig.State(fresh, Server));
    }
}
