using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

public sealed class McpException(string message) : IOException(message);

public sealed record McpServerSpec(string Command, IReadOnlyList<string> Args);

public sealed record McpNode(bool Ok, string Version, string Path, string Reason);

/// <summary>
/// Registers the harness-transcripts server (Harness.McpRegister.ps1). Claude Code and Codex are changed through their own
/// CLIs only; their config files are never read or written here. States: registered, stale, missing, no-cli.
/// </summary>
public static class McpRegister
{
    public const string ServerName = "harness-transcripts";

    private static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>mcp\harness-transcripts\server.mjs under the app folder, or null.</summary>
    public static string? ServerPath(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        var path = Path.GetFullPath(Path.Combine(root, @"mcp\harness-transcripts\server.mjs"));
        return File.Exists(path) ? path : null;
    }

    public static McpServerSpec Spec(string serverPath, string nodePath = "node") =>
        new(string.IsNullOrWhiteSpace(nodePath) ? "node" : nodePath, [serverPath]);

    /// <summary>What the person does next in that app.</summary>
    public static string Note(string target) => target switch
    {
        "claude" => "Open a new chat in Claude to use it.",
        "codex" => "Open a new chat in Codex to use it.",
        "antigravity" => "Restart Antigravity (or press Refresh in its Manage MCP Servers panel) to load it.",
        _ => "",
    };

    /// <summary>codex is a .cmd shim on the PATH, so cmd.exe reads its arguments again: such a path cannot be passed safely.</summary>
    public static bool IsPathSafeForCmd(string? path) => !string.IsNullOrWhiteSpace(path) && path.IndexOfAny("&%^!\"<>|".ToCharArray()) < 0;

    /// <summary>Node 22.15 or later, which the server needs.</summary>
    public static McpNode TestNode(McpRunner run, string? nodePath)
    {
        if (string.IsNullOrEmpty(nodePath)) return new(false, "", "", "Node.js (>= 22.15) was not found on PATH.");
        try
        {
            var result = run(nodePath, ["--version"]);
            return result.ExitCode == 0 ? ParseNode(result.StdOut, nodePath)
                : new(false, "", nodePath, $"node --version failed ({result.ExitCode}): {SecretScan.Protect(result.StdErr.Trim())}");
        }
        catch (Exception ex) when (ex is IOException or Win32Exception) { return new(false, "", nodePath, SecretScan.Protect(ex.Message)); }
    }

    public static McpNode ParseNode(string version, string path)
    {
        var trimmed = version.Trim();
        var match = Regex.Match(trimmed, @"\Av?(\d+)\.(\d+)(?:\.(\d+))?", RegexOptions.None);
        if (!match.Success) return new(false, trimmed, path, $"Could not parse Node.js version: '{trimmed}'. Requires >= 22.15.");
        var (major, minor) = (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value));
        var clean = $"{major}.{minor}.{(match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0)}";
        var ok = major > 22 || (major == 22 && minor >= 15);
        return new(ok, clean, path, ok ? "" : $"Node.js {clean} is too old; >= 22.15 is required.");
    }

    public static string ClaudeJson(McpServerSpec spec) => new JsonObject
    {
        ["type"] = "stdio", ["command"] = spec.Command, ["args"] = new JsonArray(spec.Args.Select(a => (JsonNode)a).ToArray()),
    }.ToJsonString(Compact);

    /// <summary>Whether the text of `mcp get` names this server script, with either kind of slash.</summary>
    public static bool OutputNamesPath(string? text, string? serverPath)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(serverPath)) return false;
        var full = Path.GetFullPath(serverPath);
        return new[] { full, full.Replace('\\', '/'), full.Replace(@"\", @"\\") }.Any(variant =>
            Regex.IsMatch(text, @"(?:^|[\s""'\[,=:])" + Regex.Escape(variant) + @"(?:\r?$|[\s""'\],;])", RegexOptions.IgnoreCase | RegexOptions.Multiline));
    }

    private static string State(McpRunner run, string exe, string? serverPath, IReadOnlyDictionary<string, string>? environment)
    {
        McpRunResult result;
        try { result = run(exe, ["mcp", "get", ServerName], environment); }
        catch (Exception ex) when (ex is IOException or Win32Exception && !ex.Message.StartsWith("timeout:", StringComparison.Ordinal)) { return "no-cli"; }
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StdOut)) return "missing";
        return OutputNamesPath(result.StdOut, serverPath) ? "registered" : "stale";
    }

    private static void Change(McpRunner run, string exe, string what, string[] arguments, IReadOnlyDictionary<string, string>? environment, Action<string>? log)
    {
        var result = run(exe, arguments, environment);
        if (result.ExitCode == 0) return;
        var error = SecretScan.Protect(result.StdErr.Trim());
        log?.Invoke($"{what} failed: {error}");
        throw new McpException($"{what} failed (exit {result.ExitCode}): {error}");
    }

    public static string ClaudeState(McpRunner run, string? serverPath) => State(run, "claude", serverPath, null);

    /// <summary>
    /// When claude is a .cmd or .bat shim (an npm install), cmd.exe reads the JSON again, so the node and server paths in it
    /// must hold none of its special characters. <paramref name="resolve"/> finds claude.
    /// </summary>
    public static void RegisterClaude(McpRunner run, McpServerSpec spec, Action<string>? log = null, Func<string, string?>? resolve = null)
    {
        var shim = Path.GetExtension((resolve ?? (exe => McpCli.Resolve(exe)))("claude"));
        if (shim is not null && (shim.Equals(".cmd", StringComparison.OrdinalIgnoreCase) || shim.Equals(".bat", StringComparison.OrdinalIgnoreCase)) &&
            !spec.Args.Prepend(spec.Command).All(IsPathSafeForCmd))
            throw new McpException($"Claude Code is a {shim} script here, and the Node or server path contains unsafe cmd.exe characters (& % ^ ! \" < > |).");
        Change(run, "claude", "claude mcp add-json", ["mcp", "add-json", ServerName, ClaudeJson(spec), "--scope", "user"], null, log);
    }

    public static void UnregisterClaude(McpRunner run, Action<string>? log = null) =>
        Change(run, "claude", "claude mcp remove", ["mcp", "remove", ServerName, "--scope", "user"], null, log);

    private static Dictionary<string, string> CodexEnvironment(string codexHome, string userDataDir) =>
        string.IsNullOrWhiteSpace(codexHome) ? throw new McpException("Codex profile is missing CodexHome.")
            : new() { ["CODEX_HOME"] = codexHome, ["CODEX_ELECTRON_USER_DATA_PATH"] = userDataDir };

    public static string CodexState(McpRunner run, string codexHome, string userDataDir, string? serverPath) =>
        State(run, "codex", serverPath, CodexEnvironment(codexHome, userDataDir));

    public static void RegisterCodex(McpRunner run, string codexHome, string userDataDir, McpServerSpec spec, Action<string>? log = null)
    {
        var environment = CodexEnvironment(codexHome, userDataDir);
        if (spec.Args.Any(a => !IsPathSafeForCmd(a))) throw new McpException("Server path contains unsafe cmd.exe characters (& % ^ ! \" < > |).");
        Change(run, "codex", "codex mcp add", ["mcp", "add", ServerName, "--", spec.Command, .. spec.Args], environment, log);
    }

    public static void UnregisterCodex(McpRunner run, string codexHome, string userDataDir, Action<string>? log = null) =>
        Change(run, "codex", "codex mcp remove", ["mcp", "remove", ServerName], CodexEnvironment(codexHome, userDataDir), log);
}
