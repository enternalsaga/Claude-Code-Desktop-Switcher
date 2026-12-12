using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Switcher.Core;

namespace Switcher;

/// <summary>Where Orca is and how it and git are run (UI-51): no window, and a program that takes too long is ended.</summary>
public sealed record OrcaHost(string DataDir, string HandoffDir, string Workspaces,
    Func<IReadOnlyList<string>, OrcaReply?> Cli, Func<string, IReadOnlyList<string>, OrcaReply?> Git)
{
    private const string Installed = @"H:\Apps\Orca\resources\bin\orca.exe";

    public static OrcaHost ThisComputer()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var exe = File.Exists(Installed) ? Installed : "orca.exe";
        return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "orca"),
            Path.Combine(user, ".claude", "handoffs", "orca"), Path.Combine(user, "orca", "workspaces"),
            // status answers at once or Orca counts as not running
            args => Run(exe, args, "", args is ["status", ..] ? 3 : args is ["orchestration", "worker-release", ..] or ["worktree", "rm", ..] or ["workspace", "cleanup", "preview", ..] ? 60 : 10),
            (folder, args) => Run("git.exe", args, folder, 20));
    }

    private static OrcaReply? Run(string exe, IReadOnlyList<string> args, string folder, int seconds)
    {
        var start = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = folder,
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (process.WaitForExit(TimeSpan.FromSeconds(seconds)) && Task.WaitAll([output, error], TimeSpan.FromSeconds(5)))
                return new(process.ExitCode, output.Result);
            // our own child, by its handle
            process.Kill(entireProcessTree: true);
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) { return null; }
    }
}
