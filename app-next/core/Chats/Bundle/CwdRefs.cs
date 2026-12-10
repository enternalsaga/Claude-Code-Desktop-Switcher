using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>A working folder as a bundle carries it: the path, and the named root it is under, if any.</summary>
public sealed record CwdRef(string? Absolute, string? Root, string? Relative);

/// <summary>ConvertTo-CwdRef and Resolve-CwdRef. The caller gives the named roots of this machine.</summary>
public static class CwdRefs
{
    /// <summary>The longest root that holds the path wins.</summary>
    public static CwdRef From(string path, IReadOnlyDictionary<string, string> roots)
    {
        string? best = null;
        var length = -1;
        foreach (var (name, value) in roots)
        {
            var root = value.TrimEnd('\\');
            if (root.Length <= length) continue;
            if (path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                (best, length) = (name, root.Length);
        }
        return best is null ? new CwdRef(path, null, null) : new CwdRef(path, best, path[length..].TrimStart('\\'));
    }

    /// <summary>
    /// The absolute path on this machine, or null when the named root is unknown here. The ref may come from another machine,
    /// so it is checked before it becomes a path.
    /// </summary>
    public static string? Resolve(CwdRef cwd, IReadOnlyDictionary<string, string> roots)
    {
        if (string.IsNullOrEmpty(cwd.Root))
        {
            var absolute = cwd.Absolute ?? "";
            return HasControl(absolute) || !Regex.IsMatch(absolute, @"^(?:[A-Za-z]:\\|\\\\)[^\\]") ? null : absolute;
        }
        var named = roots.FirstOrDefault(r => r.Key.Equals(cwd.Root, StringComparison.OrdinalIgnoreCase));
        if (named.Key is null) return null;
        var root = named.Value.TrimEnd('\\');
        var relative = cwd.Relative ?? "";
        if (relative.Length == 0) return root;
        if (HasControl(relative) || relative.Contains(':') || relative.StartsWith('\\') || relative.StartsWith('/')) return null;
        return relative.Split('\\', '/').Contains("..") ? null : root + "\\" + relative;
    }

    private static bool HasControl(string s) => s.Any(c => c < ' ' || c == '\x7f');
}
