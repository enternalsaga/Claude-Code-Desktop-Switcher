namespace Switcher.Core;

/// <summary>What the direct file edits of Clear share: the schema check, the working copy and the way back.</summary>
internal static class ClearSwap
{
    private static readonly string[] Sidecars = ["-wal", "-shm"];

    /// <summary>
    /// Whether the database has those columns in those tables. <paramref name="exact"/>: and nothing else, for a file where an
    /// unknown table or column could hold what Clear is meant to remove.
    /// </summary>
    public static bool Schema(SqliteWriter database, IReadOnlyDictionary<string, string> tables, bool exact)
    {
        if (exact && !database.Query("select name from sqlite_master where type = 'table' and name not like 'sqlite!_%' escape '!'")
                .ToHashSet(StringComparer.Ordinal).SetEquals(tables.Keys)) return false;
        foreach (var (table, columns) in tables)
        {
            var found = database.Query("select name from pragma_table_info(?)", table).ToHashSet(StringComparer.Ordinal);
            var expected = columns.Split(' ');
            if (exact ? !found.SetEquals(expected) : !expected.All(found.Contains)) return false;
        }
        return true;
    }

    /// <summary>A database file with whichever of its sidecars exist.</summary>
    public static IEnumerable<string> Family(string database) => new[] { database }.Concat(Sidecars.Select(s => database + s)).Where(File.Exists);

    /// <summary>
    /// Runs <paramref name="swap"/>, which changes the <paramref name="originals"/>. When it fails, every one of them is put
    /// back as it was; the message of what is thrown names those that could not be.
    /// </summary>
    public static void Run(IReadOnlyList<string> originals, Action swap)
    {
        var backup = Directory.CreateTempSubdirectory("switcher-clear-").FullName;
        var keep = false;
        try
        {
            for (var i = 0; i < originals.Count; i++) Copy(originals[i], Path.Combine(backup, i.ToString()));
            try { swap(); }
            catch (Exception failure)
            {
                var lost = Restore(originals, backup);
                if (lost.Count == 0) throw;
                keep = true;
                throw new StorageException($"clear-failed: {failure.Message} These files were changed and could not be put back (copies are in {backup}): {string.Join(", ", lost)}");
            }
        }
        finally
        {
            if (!keep) Directory.Delete(backup, true);
        }
    }

    private static List<string> Restore(IReadOnlyList<string> originals, string backup)
    {
        var lost = new List<string>();
        for (var i = 0; i < originals.Count; i++)
        {
            var original = originals[i];
            try
            {
                var copy = Path.Combine(backup, i.ToString());
                if (!Same(copy, original)) Copy(copy, original);
                // a log the new file brought along would be replayed into the old one
                foreach (var sidecar in Sidecars.Select(s => original + s))
                    if (!originals.Contains(sidecar) && !Sidecars.Any(original.EndsWith) && File.Exists(sidecar)) File.Delete(sidecar);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lost.Add(original); }
        }
        return lost;
    }

    // an untouched file is not written again
    private static bool Same(string copy, string original)
    {
        if (!File.Exists(copy) || !File.Exists(original)) return false;
        var (a, b) = (new FileInfo(copy), new FileInfo(original));
        return a.Length == b.Length && a.LastWriteTimeUtc == b.LastWriteTimeUtc;
    }

    private static void Copy(string from, string to)
    {
        if (!Directory.Exists(from))
        {
            File.Copy(from, to, overwrite: true);
            return;
        }
        Directory.CreateDirectory(to);
        foreach (var entry in Directory.EnumerateFileSystemEntries(from)) Copy(entry, Path.Combine(to, Path.GetFileName(entry)));
    }
}
