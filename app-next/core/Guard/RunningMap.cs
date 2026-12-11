using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// The main process of each Antigravity profile that has its app open, keyed by its canonical --user-data-dir ("" without one).
/// <c>Unknown</c>: a process of the install could not be read, so an isolated profile may be open without being seen.
/// </summary>
public sealed record AgyRunning(IReadOnlyDictionary<string, int> Roots, bool Unknown)
{
    /// <summary>
    /// The main process of the Default profile: one without --user-data-dir, or with any folder that is not an isolated
    /// profile's, so that an app started in a way not foreseen still counts. The lowest PID when there are several.
    /// </summary>
    public int? Default => Roots.Where(r => !RunningMap.IsIsolated(r.Key)).Select(r => (int?)r.Value).Min();
}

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

    /// <summary>The main process of the Antigravity install at that path, as the user starts it (the Default profile), or null.</summary>
    public int? Antigravity(string exe, bool fresh = false) => AntigravityProfiles(exe, fresh).Default;

    // <user>\.agy-profiles\<Id>\electron
    internal static bool IsIsolated(string userDataDir) =>
        Regex.IsMatch(userDataDir, @"\\\.agy-profiles\\[^\\]+\\electron\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The one form a --user-data-dir is compared in.</summary>
    public static string CanonicalDir(string path) => Path.GetFullPath(path).TrimEnd('\\');

    public AgyRunning AntigravityProfiles(string exe, bool fresh = false)
    {
        var folder = Path.GetDirectoryName(exe)!.TrimEnd('\\') + "\\";
        var unknown = false;
        var candidates = new List<(string Key, ProcessInfo Process)>();
        foreach (var p in Processes(Path.GetFileName(exe), fresh))
        {
            var line = p.CommandLine ?? "";
            // unreadable path: taken as ours, so nothing is written under a live app
            var unread = string.IsNullOrEmpty(p.ExecutablePath);
            if (IsChild(line) || line.Contains("--import=", StringComparison.OrdinalIgnoreCase) ||
                !unread && !p.ExecutablePath!.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) continue;
            var key = AgyDataDir(line);
            // the spike profiles of before stay left out; a profile of ours may be named like them
            if (!IsIsolated(key ?? "") && line.Contains("AgyProfile-", StringComparison.OrdinalIgnoreCase)) continue;
            // what cannot be read counts as Default, as before, and leaves the other profiles in doubt
            unknown |= unread || p.CommandLine is null || key is null;
            candidates.Add((key ?? "", p));
        }
        var roots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in candidates.GroupBy(c => c.Key, StringComparer.OrdinalIgnoreCase))
        {
            var ids = group.Select(c => c.Process.Id).ToHashSet();
            var top = group.Where(c => !ids.Contains(c.Process.ParentId)).ToList();
            roots[group.Key] = (top.Count > 0 ? top : group.ToList()).Min(c => c.Process.Id);
        }
        return new(roots, unknown);
    }

    // "" without the switch, null when it is there and cannot be read. Windows may quote the value or the whole argument.
    private static string? AgyDataDir(string line)
    {
        if (!line.Contains("--user-data-dir", StringComparison.OrdinalIgnoreCase)) return "";
        var m = Regex.Match(line, "\"--user-data-dir=([^\"]+)\"|(?<!\")--user-data-dir=(?:\"([^\"]+)\"|([^\\s\"]+)(?!\\S))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!m.Success) return null;
        var value = m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value;
        try { return Path.IsPathFullyQualified(value) ? CanonicalDir(value) : null; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }
}
