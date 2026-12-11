namespace Switcher.Core;

/// <summary>An Antigravity profile step that is refused or failed; the message is shown to the user.</summary>
public sealed class AgyException(string message) : IOException(message);

/// <summary>
/// The one check of a path inside the isolated profiles before it is written or deleted. Fail-closed: what cannot be read is
/// refused.
/// </summary>
public static class AgyPaths
{
    /// <summary>
    /// Throws unless <paramref name="path"/> lies inside <paramref name="root"/> and nothing from the parent of root down to it
    /// is a junction or link. The part of the path that does not exist yet is fine.
    /// </summary>
    public static void Check(string root, string path)
    {
        try
        {
            var top = Full(root);
            var full = Full(path);
            if (!Inside(full, top)) throw new AgyException($"path-refused: {full} is not inside {top}");
            var stop = Full(Path.GetDirectoryName(top)!);
            var elements = new Stack<string>();
            for (var at = full; !at.Equals(stop, StringComparison.OrdinalIgnoreCase); at = Path.GetDirectoryName(at)!) elements.Push(at);
            foreach (var element in elements)
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(element); }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return; }
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new AgyException($"path-refused: {element} is a junction or link");
            }
        }
        catch (Exception ex) when (ex is not AgyException) { throw new AgyException($"path-refused: {path} could not be checked ({ex.Message})"); }
    }

    /// <summary><see cref="Check"/> for a path under an isolated profiles folder; any other path is left alone.</summary>
    public static void CheckIsolated(string path)
    {
        var full = Path.GetFullPath(path);
        for (var at = full; at is not null; at = Path.GetDirectoryName(at))
            if (Path.GetFileName(at).Equals(".agy-profiles", StringComparison.OrdinalIgnoreCase))
            {
                Check(at, full);
                return;
            }
    }

    /// <summary>Throws when the folders of one profile lie inside those of another: deleting one would take the other.</summary>
    public static void CheckOverlaps(IEnumerable<AgyProfile> profiles)
    {
        var folders = profiles.SelectMany(p => new[] { p.IsolatedHome, p.UserDataDir }.OfType<string>().Select(f => (p.Id, Folder: Full(f)))).ToList();
        foreach (var one in folders)
            foreach (var other in folders)
                if (!one.Id.Equals(other.Id, StringComparison.OrdinalIgnoreCase) &&
                    (Inside(one.Folder, other.Folder) || one.Folder.Equals(other.Folder, StringComparison.OrdinalIgnoreCase)))
                    throw new AgyException($"path-refused: the folders of '{one.Id}' and '{other.Id}' overlap");
    }

    private static string Full(string path) => Path.GetFullPath(path).TrimEnd('\\');

    private static bool Inside(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + '\\', StringComparison.OrdinalIgnoreCase);
}
