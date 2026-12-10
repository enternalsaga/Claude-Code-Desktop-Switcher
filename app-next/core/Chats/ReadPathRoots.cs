using System.Text.RegularExpressions;

namespace Switcher.Core;

public sealed record PathRoot(string Name, string Path);

/// <summary>The folders worth naming as sync path roots for a set of working folders (Get-SuggestedPathRoots).</summary>
public static class PathRoots
{
    private static readonly HashSet<string> System = new(StringComparer.OrdinalIgnoreCase)
        { "Windows", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin", "System Volume Information" };

    /// <summary>Folders under an existing root are left out; a taken name gets the drive letter as a suffix.</summary>
    public static List<PathRoot> Suggest(IEnumerable<string?> cwds, IReadOnlyDictionary<string, string> existing)
    {
        var taken = new HashSet<string>(existing.Keys, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<PathRoot>();
        foreach (var cwd in cwds)
        {
            if (string.IsNullOrEmpty(cwd) || existing.Values.Any(r => Covers(r, cwd))) continue;
            if (Candidate(cwd) is not { } path || seen.Contains(path)) continue;
            if (existing.Values.Any(r => r.TrimEnd('\\').Equals(path, StringComparison.OrdinalIgnoreCase))) continue;
            seen.Add(path);
            var name = Name(path);
            if (taken.Contains(name))
            {
                var drive = Regex.Match(path, @"\A([A-Za-z]):");
                var suffix = drive.Success ? drive.Groups[1].Value.ToUpperInvariant() : "Net";
                name = $"{name}_{suffix}";
                for (var i = 2; taken.Contains(name); i++) name = $"{Name(path)}_{suffix}{i}";
            }
            taken.Add(name);
            found.Add(new PathRoot(name, path));
        }
        return found;
    }

    private static bool Covers(string root, string path)
    {
        var r = root.TrimEnd('\\');
        return path.Equals(r, StringComparison.OrdinalIgnoreCase) || path.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The first folder under a drive or share; inside C:\Users\&lt;user&gt; the folder under the user folder (a root is never
    /// named after the user). Null when not worth naming.
    /// </summary>
    public static string? Candidate(string cwd)
    {
        if (string.IsNullOrEmpty(cwd) || cwd.Any(c => c < ' ')) return null;
        var m = Regex.Match(cwd, @"\A([A-Za-z]:)\\(.+)\z");
        if (!m.Success) m = Regex.Match(cwd, @"\A(\\\\[^\\]+\\[^\\]+)\\(.+)\z");
        if (!m.Success) return null;
        var head = m.Groups[1].Value;
        var parts = m.Groups[2].Value.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || System.Contains(parts[0]) || parts.Contains("..")) return null;
        if (head.Length == 2 && parts[0].Equals("Users", StringComparison.OrdinalIgnoreCase))
        {
            if (parts.Length < 3 || parts[2].Equals("AppData", StringComparison.OrdinalIgnoreCase) || parts[2].StartsWith('.')) return null;
            return $@"{head}\{parts[0]}\{parts[1]}\{parts[2]}";
        }
        return $@"{head}\{parts[0]}";
    }

    private static string Name(string path)
    {
        var leaf = path[(path.LastIndexOf('\\') + 1)..];
        var name = Regex.Replace(leaf, "[^A-Za-z0-9_-]+", "_").Trim('_');
        if (name.Length == 0) name = "Root";
        return name.Length > 40 ? name[..40] : name;
    }
}
