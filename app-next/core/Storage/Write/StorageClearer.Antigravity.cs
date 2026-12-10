namespace Switcher.Core;

public sealed partial class StorageClearer
{
    private const string UnknownAgy = "clear-not-available: unknown Antigravity storage format";

    // agy 1.5.28, user_version 1: the first three hold the turns and are emptied, the others stay as they are
    private static readonly Dictionary<string, string> AgyTables = new()
    {
        ["steps"] = "idx step_type status has_subtrajectory metadata error_details permissions task_details render_info step_payload step_format",
        ["executor_metadata"] = "idx data",
        ["gen_metadata"] = "idx data size",
        ["battle_mode_infos"] = "idx data",
        ["parent_references"] = "idx data",
        ["trajectory_meta"] = "trajectory_id cascade_id trajectory_type source",
        ["trajectory_metadata_blob"] = "id data",
    };

    /// <summary>
    /// The conversation database without its turns, and the turn logs gone to the Recycle Bin. conversation_summaries.db is
    /// left alone: the app rewrites the row on the next turn.
    /// </summary>
    private StorageResult ClearAntigravity(StorageSession session)
    {
        var database = session.Parts.FirstOrDefault(p => p.Role == "conversation-db")?.Path;
        if (database is null) return StorageArchiver.Skip(session, UnknownAgy);
        var profile = session.Profiles.Count > 0 ? session.Profiles[0].Id : "";
        var home = roots.AgyDirs.FirstOrDefault(h => h.Id.Equals(profile, StringComparison.OrdinalIgnoreCase))?.Home
            ?? throw new StorageException($"clear-refused: no Antigravity folder is known for profile '{profile}'.");
        var generated = Path.Combine(home, "brain", session.Id, ".system_generated");
        foreach (var path in new[] { database, generated })
            if (!StorageGuard.PathAllowed(path, [home]))
                throw new StorageException($"clear-refused: {path} is not inside a known Antigravity data folder.");
        // a running conversation holds its presence file
        var presence = Path.Combine(home, "presence", session.Id + ".lock");
        if (Busy(database) || machine.Locked(presence)) return StorageArchiver.Skip(session, "The conversation is open in another program.");

        // VACUUM INTO: what is still only in the -wal is in the copy too
        var copy = SqliteReader.Snapshot(database);
        try
        {
            using (var edit = new SqliteWriter(copy))
            {
                if (edit.Query("PRAGMA user_version") is not ["1"] || !ClearSwap.Schema(edit, AgyTables, exact: true))
                    return StorageArchiver.Skip(session, UnknownAgy);
                if (edit.Query("select count(*) from steps") is ["0"]) return StorageArchiver.Skip(session, "already-empty");
                edit.Transaction(() =>
                {
                    edit.Query("delete from steps");
                    edit.Query("delete from executor_metadata");
                    edit.Query("delete from gen_metadata");
                });
                // the copy comes without the log mode agy writes in
                edit.Query("PRAGMA journal_mode=wal");
                edit.Vacuum();
                edit.Check();
            }
            // the database last, so that its log is never left beside another file
            var originals = new[] { Path.Combine(generated, "logs"), Path.Combine(generated, "messages") }.Where(Directory.Exists)
                .Concat(ClearSwap.Family(database).Reverse()).ToList();
            ClearSwap.Run(originals, () =>
            {
                Recycle(session, originals);
                File.Move(copy, database);
                // a log of the old file would be replayed into the new one
                if (File.Exists(database + "-wal") || File.Exists(database + "-shm"))
                    throw new IOException("a log of the old conversation database is still beside the new one");
            });
        }
        finally { SqliteReader.Remove(copy); }
        return new StorageResult(session.Key, true, false, "the preview updates after the next message", []);
    }

    // Delete's own step: refused when Windows would delete for good, and checked afterwards
    private void Recycle(StorageSession session, IReadOnlyList<string> paths)
    {
        var parts = paths.Select(path => Directory.Exists(path)
            ? new StoragePart("history", path, "dir", StorageGuard.Files(path).Sum(f => f.Length))
            : new StoragePart("history", path, "file", new FileInfo(path).Length)).ToList();
        remover.Recycle(session with { Parts = parts }, paths);
    }
}
