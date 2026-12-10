using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>One "codex app-server" on a home, initialized. Disposing it stops the process.</summary>
public interface ICodexResetServer : IDisposable
{
    /// <summary>The result of the request; an error answer throws <see cref="CodexException"/>.</summary>
    JsonNode? Call(string method, JsonObject parameters);
}

/// <summary>What Clear asks codex.exe to do. Only Codex writes its rollouts and databases. Tests replace it.</summary>
public interface ICodexReset
{
    ICodexResetServer Open(string codexHome);

    /// <summary>"codex migrate-rollouts" for that one thread; throws <see cref="CodexException"/> on a non-zero exit.</summary>
    void Migrate(string codexHome, string threadId);
}

/// <param name="codexExe">The codex.exe of the installed app, or null without one.</param>
public sealed class CodexExeReset(Func<string?> codexExe) : ICodexReset
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan MigrationLimit = TimeSpan.FromMinutes(5);

    public ICodexResetServer Open(string codexHome)
    {
        var server = CodexAppServer.Start(Exe(), codexHome, "app-server --stdio");
        try
        {
            // thread/revert is behind the experimental API
            CodexThreads.Initialize(server, Limit, experimentalApi: true);
            return new Server(server);
        }
        catch
        {
            server.Dispose();
            throw;
        }
    }

    public void Migrate(string codexHome, string threadId)
    {
        var info = new ProcessStartInfo(Exe()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "migrate-rollouts", "--apply", "--thread", threadId, "--json" }) info.ArgumentList.Add(argument);
        info.Environment["CODEX_HOME"] = codexHome;
        info.Environment.Remove("CODEX_ELECTRON_USER_DATA_PATH");
        using var process = Process.Start(info) ?? throw new CodexException("Could not start codex.exe.");
        // both are drained, or a full pipe would hang the child
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(MigrationLimit))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
            throw new CodexException("codex migrate-rollouts did not finish.");
        }
        Task.WaitAll(output, errors);
        if (process.ExitCode != 0)
            throw new CodexException($"codex migrate-rollouts failed ({process.ExitCode}): {errors.Result.Trim().Split('\n')[^1].Trim()}");
    }

    private string Exe() => codexExe() ?? throw new CodexException("Codex is not installed on this machine.");

    private sealed class Server(CodexAppServer server) : ICodexResetServer
    {
        public JsonNode? Call(string method, JsonObject parameters) => server.Call(method, parameters, Limit);

        public void Dispose() => server.Dispose();
    }
}
