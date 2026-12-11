using System.Diagnostics;
using System.Text;

namespace Switcher.Core;

public sealed record McpRunResult(int ExitCode, string StdOut, string StdErr);

/// <summary>Runs claude, codex or node with arguments and extra environment variables.</summary>
public delegate McpRunResult McpRunner(string exe, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment = null);

/// <summary>The real runner: finds the program on the PATH, and on a timeout kills the whole process tree.</summary>
public static class McpCli
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>The full path of a program, or null: a rooted path as given, else the first match on the PATH.</summary>
    public static string? Resolve(string exe, string? path = null)
    {
        if (System.IO.Path.IsPathRooted(exe) && File.Exists(exe)) return exe;
        var extensions = System.IO.Path.HasExtension(exe) ? [""] : new[] { ".exe", ".cmd", ".bat" };
        return (path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(folder => extensions.Select(x => System.IO.Path.Combine(folder.Trim('"'), exe + x)))
            .FirstOrDefault(File.Exists);
    }

    /// <param name="fallback">Where else to look for a program that is not on the PATH (the Codex desktop install).</param>
    public static McpRunner Runner(Func<string, string?>? fallback = null, TimeSpan? timeout = null) => (exe, arguments, environment) =>
    {
        var file = Resolve(exe) ?? fallback?.Invoke(exe) ?? throw new FileNotFoundException("Command not found: " + exe);
        var start = new ProcessStartInfo(file)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // set for the child only, never for this process
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) start.Environment[name] = value;
        using var process = Process.Start(start) ?? throw new FileNotFoundException("Command not found: " + exe);
        process.StandardInput.Close();
        // each on a thread of its own: the pool's async reads wait behind a busy pool, and the child's output is then lost
        var output = Task.Factory.StartNew(process.StandardOutput.ReadToEnd, TaskCreationOptions.LongRunning);
        var error = Task.Factory.StartNew(process.StandardError.ReadToEnd, TaskCreationOptions.LongRunning);
        if (!process.WaitForExit(timeout ?? Timeout))
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            throw new McpException("timeout: " + exe);
        }
        Task.WaitAll([output, error], TimeSpan.FromSeconds(5));
        return new(process.ExitCode, output.IsCompletedSuccessfully ? output.Result : "", error.IsCompletedSuccessfully ? error.Result : "");
    };
}
