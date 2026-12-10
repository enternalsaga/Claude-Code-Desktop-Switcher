using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// Which profiles have their app open (Get-RunningProfileMap, Get-CodexRunningMap, Find-AgyMainProcessId), read from process
/// command lines. The lists are remembered for 2 seconds; <paramref name="fresh"/> reads them again.
/// </summary>
public sealed class RunningMap(IProcessSource processes)
{
    private static readonly TimeSpan Life = TimeSpan.FromSeconds(2);
    private readonly Dictionary<string, (long At, IReadOnlyList<ProcessInfo> List)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public void Reset()
    {
        lock (_cache) _cache.Clear();
    }

    private IReadOnlyList<ProcessInfo> Processes(string exeName, bool fresh)
    {
        lock (_cache)
        {
            if (!fresh && _cache.TryGetValue(exeName, out var hit) && Stopwatch.GetElapsedTime(hit.At) < Life) return hit.List;
            var list = processes.Find(exeName);
            _cache[exeName] = (Stopwatch.GetTimestamp(), list);
            return list;
        }
    }

    /// <summary>
    /// Matches the desktop app's own executable whichever version runs. It matters: the Claude Code CLI is also claude.exe, one
    /// per Code session.
    /// </summary>
    public static Regex DesktopExePattern(string claudeExe, bool msix)
    {
        var folder = Path.GetDirectoryName(claudeExe)!;
        if (msix)
        {
            // ...\WindowsApps\Claude_1.2.3.0_x64__<publisher>\app\Claude.exe
            var package = Path.GetDirectoryName(folder)!;
            var parts = Regex.Match(Path.GetFileName(package), "^([^_]+)_.*__(.+)$");
            if (parts.Success)
                return Pattern("^" + Regex.Escape(Path.GetDirectoryName(package)!) + @"\\" + Regex.Escape(parts.Groups[1].Value) +
                               @"_[^\\]*__" + Regex.Escape(parts.Groups[2].Value) + @"\\");
        }
        if (Path.GetFileName(folder).StartsWith("app-", StringComparison.OrdinalIgnoreCase)) folder = Path.GetDirectoryName(folder)!;
        return Pattern("^" + Regex.Escape(folder) + @"\\");

        static Regex Pattern(string text) => new(text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static bool IsChild(string commandLine) => commandLine.Contains("--type=", StringComparison.OrdinalIgnoreCase);

    // quoted paths may contain spaces, unquoted ones cannot
    internal static string? UserDataDir(string commandLine)
    {
        var m = Regex.Match(commandLine, "--user-data-dir=(?:\"([^\"]+)\"|(\\S+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).TrimEnd('\\') : null;
    }

    /// <summary>Profile folder to the PID of its top-level window process.</summary>
    public Dictionary<string, int> Claude(Regex desktopExe, string defaultProfilePath, bool fresh = false)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Processes("Claude.exe", fresh))
        {
            if (p.CommandLine is null || IsChild(p.CommandLine) || p.ExecutablePath is null || !desktopExe.IsMatch(p.ExecutablePath)) continue;
            map.TryAdd(UserDataDir(p.CommandLine) ?? defaultProfilePath.TrimEnd('\\'), p.Id);
        }
        return map;
    }

    /// <summary>Electron data folder to PID; the key "" is the Default profile.</summary>
    public Dictionary<string, int> Codex(bool fresh = false)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Processes("ChatGPT.exe", fresh))
        {
            if (p.CommandLine is null || IsChild(p.CommandLine) || p.ExecutablePath is null ||
                !p.ExecutablePath.Contains(@"\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)) continue;
            map.TryAdd(UserDataDir(p.CommandLine) ?? "", p.Id);
        }
        return map;
    }

    /// <summary>The main process of the Antigravity install at that path, or null.</summary>
    public int? Antigravity(string exe, bool fresh = false)
    {
        var folder = Path.GetDirectoryName(exe)!.TrimEnd('\\') + "\\";
        var candidates = Processes(Path.GetFileName(exe), fresh).Where(p =>
        {
            var line = p.CommandLine ?? "";
            return !IsChild(line) && !line.Contains("--import=", StringComparison.OrdinalIgnoreCase) &&
                   !line.Contains("AgyProfile-", StringComparison.OrdinalIgnoreCase) &&
                   // unreadable path: taken as ours, so nothing is written under a live app
                   (string.IsNullOrEmpty(p.ExecutablePath) || p.ExecutablePath.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
        }).ToList();
        if (candidates.Count == 0) return null;
        var ids = candidates.Select(p => p.Id).ToHashSet();
        var roots = candidates.Where(p => !ids.Contains(p.ParentId)).ToList();
        return (roots.Count > 0 ? roots : candidates).Min(p => p.Id);
    }
}
