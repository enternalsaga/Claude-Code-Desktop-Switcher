namespace Switcher.Core;

/// <summary>What happened to one session. <see cref="Ok"/> with warnings: the archive is safe but not every original is gone.</summary>
public sealed record StorageResult(string Key, bool Ok, bool Skipped, string Reason, IReadOnlyList<string> Warnings, string? Path = null)
{
    /// <summary>Done without taking a byte off the disk: a Codex chat reset by Codex keeps its old files.</summary>
    public bool FreesNoSpace { get; init; }
}

/// <summary>
/// Archive and delete (Invoke-StorageArchive). Per session: guard, build, check, store, check the stored copy, index, and
/// only then remove the original. One that fails or is skipped does not stop the rest; cancel stops before the next one.
/// </summary>
public sealed class StorageArchiver(StorageRoots roots, StorageMachine machine, string workDir, Func<string, long?>? freeBytes = null)
{
    private readonly StorageRemover remover = new(roots, machine);

    public IReadOnlyList<StorageResult> Archive(IReadOnlyList<StorageSession> sessions, IArchiveStore store, string machineId,
        StorageGuardOptions options, bool recycleOriginals = false, IProgress<CoreProgress>? progress = null, CancellationToken cancel = default,
        Action<string>? zipBuilt = null, Action<string>? placed = null)
    {
        var results = Each(sessions, "Archiving", progress, cancel, session =>
        {
            var safe = StorageGuard.Check(session, options, machine);
            if (!safe.Safe) return Skip(session, safe.Reason);
            if (session.Harness is not ("claude" or "codex" or "antigravity")) return Fail(session, $"{session.Harness} sessions cannot be archived.");
            BuiltArchive? built = null;
            string where;
            try
            {
                var storeFolder = store switch
                {
                    LocalArchiveStore local => local.MonthFolder(session.Harness),
                    DriveArchiveStore drive => drive.Root,
                    _ => null,
                };
                built = ArchiveFile.Create(session, workDir, machineId, ArchiveFile.NewId(machine.Now), machine.Now,
                    freeBytes: freeBytes, storeFolder: storeFolder);
                zipBuilt?.Invoke(built.ZipPath);
                where = store.Put(built, session, workDir, placed);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Fail(session, ex.Message); }
            finally
            {
                if (built is not null) File.Delete(built.ZipPath);
            }
            try
            {
                var removal = remover.Remove(session, recycleOriginals, built.Manifest);
                return new StorageResult(session.Key, true, false, "", removal.Skipped.Select(s => "Not removed: " + s).ToList(), where);
            }
            catch (Exception ex)
            {
                return new StorageResult(session.Key, true, false, "", [$"The archive is safe, but the original could not be removed: {ex.Message}"], where);
            }
        });
        DropWorkDir();
        return results;
    }

    /// <summary>Delete without an archive: to the Recycle Bin, or refused when Windows would delete for good.</summary>
    public IReadOnlyList<StorageResult> Delete(IReadOnlyList<StorageSession> sessions, StorageGuardOptions options,
        IProgress<CoreProgress>? progress = null, CancellationToken cancel = default) =>
        Each(sessions, "Deleting", progress, cancel, session =>
        {
            var safe = StorageGuard.Check(session, options, machine);
            if (!safe.Safe) return Skip(session, safe.Reason);
            try
            {
                var removal = remover.Remove(session, recycle: true);
                var until = removal.QuarantinedUntil is { } at ? $"Quarantined until {at.ToLocalTime():yyyy-MM-dd}." : "";
                return new StorageResult(session.Key, true, false, until, removal.Skipped);
            }
            catch (SqliteBusyException) { return Skip(session, "Codex is busy; try again"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { return Fail(session, ex.Message); }
        });

    internal static StorageResult Skip(StorageSession session, string reason) => new(session.Key, false, true, reason, []);

    internal static StorageResult Fail(StorageSession session, string reason) => new(session.Key, false, false, reason, []);

    internal static List<StorageResult> Each(IReadOnlyList<StorageSession> sessions, string text, IProgress<CoreProgress>? progress,
        CancellationToken cancel, Func<StorageSession, StorageResult> one)
    {
        var results = new List<StorageResult>();
        foreach (var session in sessions)
        {
            if (cancel.IsCancellationRequested) break;
            progress?.Report(new CoreProgress(results.Count, sessions.Count, text));
            results.Add(one(session));
        }
        return results;
    }

    private void DropWorkDir()
    {
        if (Directory.Exists(workDir) && !Directory.EnumerateFileSystemEntries(workDir).Any()) Directory.Delete(workDir);
    }
}
