using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>
/// A minimal JSON-RPC client over the stdio of "codex app-server" (src\Harness.Codex.AppServer.ps1). Run codex.exe itself,
/// never codex.cmd. The caller owns the CODEX_HOME it passes. A request that times out kills the process tree.
/// </summary>
public sealed class CodexAppServer : IDisposable
{
    private readonly Process process;
    private readonly List<JsonObject> notes = [];
    private readonly Queue<string> errors = new();
    private Task<string?>? pending;
    private int id;

    private CodexAppServer(Process process)
    {
        this.process = process;
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (errors)
            {
                errors.Enqueue(e.Data);
                if (errors.Count > 5) errors.Dequeue();
            }
        };
        process.BeginErrorReadLine();
    }

    public bool HasExited => process.HasExited;

    public static CodexAppServer Start(string codexExe, string codexHome, string arguments = "app-server")
    {
        var utf8 = new UTF8Encoding(false);
        var info = new ProcessStartInfo(codexExe, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardInputEncoding = utf8, StandardOutputEncoding = utf8,
        };
        info.Environment["CODEX_HOME"] = codexHome;
        info.Environment.Remove("CODEX_ELECTRON_USER_DATA_PATH");
        return new CodexAppServer(Process.Start(info) ?? throw new CodexException($"Could not start {codexExe}"));
    }

    public void Notify(string method) => Send(new JsonObject { ["method"] = method });

    /// <summary>The result of the request. Replies with other ids are dropped, notifications are kept.</summary>
    public JsonNode? Call(string method, JsonObject? parameters, TimeSpan timeout)
    {
        var request = new JsonObject { ["id"] = ++id, ["method"] = method };
        if (parameters is not null) request["params"] = parameters;
        Send(request);
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (!Read(timeout - watch.Elapsed, out var line))
            {
                Kill();
                throw new CodexException($"codex app-server: {method} timed out after {timeout.TotalSeconds:0} s");
            }
            if (line is null) throw new CodexException($"codex app-server closed its output during {method}. stderr: {ErrorTail()}");
            if (Parse(line) is not { } message) continue;
            if (message.ContainsKey("method")) notes.Add(message);
            else if (message["id"] is JsonValue v && v.TryGetValue<int>(out var answered) && answered == id)
                return message.ContainsKey("error")
                    ? throw new CodexException($"codex app-server: {method} failed: {message["error"]?["message"]}")
                    : message["result"];
        }
    }

    /// <summary>The first notification of that method, already seen or arriving in time; null when none does.</summary>
    public JsonObject? Wait(string method, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (notes.FirstOrDefault(n => (string?)n["method"] == method) is { } hit) return hit;
            if (watch.Elapsed >= timeout || !Read(timeout - watch.Elapsed, out var line) || line is null) return null;
            if (Parse(line) is { } message && message.ContainsKey("method")) notes.Add(message);
        }
    }

    /// <summary>Closing stdin lets the server exit; it is killed only when it does not.</summary>
    public void Dispose()
    {
        try { process.StandardInput.Close(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        if (!process.WaitForExit(5000)) Kill();
        process.Dispose();
    }

    private void Send(JsonObject message)
    {
        try
        {
            process.StandardInput.Write(message.ToJsonString() + "\n");
            process.StandardInput.Flush();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new CodexException($"codex app-server is gone: {ex.Message}");
        }
    }

    // an unfinished read is kept: a second one on the same stream would throw
    private bool Read(TimeSpan wait, out string? line)
    {
        line = null;
        pending ??= process.StandardOutput.ReadLineAsync();
        if (!pending.Wait(wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(1))) return false;
        line = pending.Result;
        pending = null;
        return true;
    }

    private static JsonObject? Parse(string line)
    {
        try { return JsonNode.Parse(line) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private void Kill()
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private string ErrorTail()
    {
        lock (errors) return string.Join(" | ", errors);
    }
}

/// <summary>What the switcher asks a Codex home's app-server to do. No model call is made.</summary>
public static class CodexThreads
{
    internal static void Initialize(CodexAppServer server, TimeSpan timeout, bool experimentalApi = false)
    {
        var parameters = new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "harness-switcher", ["version"] = "1" } };
        if (experimentalApi) parameters["capabilities"] = new JsonObject { ["experimentalApi"] = true };
        server.Call("initialize", parameters, timeout);
        server.Notify("initialized");
    }

    /// <summary>
    /// Asks a server on the profile's home to read the thread, which makes Codex register it in state_5.sqlite, then waits for
    /// the row. True when it appeared.
    /// </summary>
    public static bool Register(CodexProfile profile, string threadId, Func<string, CodexAppServer> start, TimeSpan? timeout = null,
        Action<string>? log = null)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(30);
        using var server = start(profile.CodexHome);
        Initialize(server, limit);
        server.Call("thread/read", new JsonObject { ["threadId"] = threadId, ["includeTurns"] = false }, limit);
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (CodexChats.ThreadRow(profile, threadId, log) is not null) return true;
            if (watch.Elapsed >= limit) return false;
            Thread.Sleep(TimeSpan.FromSeconds(1));
        }
    }
}
