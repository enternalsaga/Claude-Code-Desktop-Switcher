namespace Switcher.Core;

public sealed record StorageRemoval(IReadOnlyList<string> Removed, IReadOnlyList<string> Skipped)
{
    /// <summary>Set when the chat went to the quarantine: when it will be deleted for good.</summary>
    public DateTimeOffset? QuarantinedUntil { get; init; }
}

/// <summary>
/// Storage.Harness.ps1: what removing a session means for each harness. Delete is for good (used after a verified archive);
/// Recycle goes to the Recycle Bin and is refused as a whole when Windows would delete instead; a Claude or Antigravity chat
/// whose only trouble is a path too long for the bin goes to the quarantine (UI-48).
/// </summary>
public sealed class StorageRemover(StorageRoots roots, StorageMachine machine)
{
    private QuarantineStore.Batch? batch;

    /// <summary>With <paramref name="manifest"/> only the files the archive holds are removed.</summary>
    public StorageRemoval Remove(StorageSession session, bool recycle, ArchiveManifest? manifest = null)
    {
        if (session.Is.DbUnreadable) throw new StorageException("remove-refused: the database of this profile could not be read, so what belongs to this session is not known.");
        return session.Harness switch
        {
            "claude" => RemoveParts(session, [roots.ClaudeProjects, .. roots.ClaudeProfiles.Select(p => p.SessionRoot)], "known Claude", recycle, manifest),
            // the conversation files and brain\<id> only: the summaries database is never touched (S17)
            "antigravity" => RemoveParts(session, [.. roots.AgyDirs.Select(d => d.Home)], "known Antigravity data", recycle, manifest),
            "codex" => RemoveCodex(session, recycle, manifest),
            "gemini" => RemoveGemini(session, recycle, manifest),
            _ => throw new StorageException($"remove-unsupported: {session.Harness} sessions cannot be removed."),
        };
    }

    private StorageRemoval RemoveParts(StorageSession session, string[] allowed, string label, bool recycle, ArchiveManifest? manifest)
    {
        var paths = new List<string>();
        foreach (var part in session.Parts.Where(p => p.Kind != "row"))
        {
            if (!StorageGuard.PathAllowed(part.Path, allowed)) throw new StorageException($"remove-refused: {part.Path} is not inside a {label} folder.");
            StorageGuard.AssertIsolated(part.Path, "remove-refused");
            paths.Add(part.Path);
        }
        if (manifest is not null) return RemoveArchived(session, manifest, allowed, label, recycle);
        if (recycle && machine.Quarantine is { } quarantine && StorageGuard.HasLongPath(session)) return Quarantine(quarantine, session, paths);
        if (recycle) return new(Recycle(session, paths), []);
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else File.Delete(path);
        }
        return new(paths, []);
    }

    // chat files, subagent folders, logs and checkpoints of one project folder; looked at again right before
    private StorageRemoval RemoveGemini(StorageSession session, bool recycle, ArchiveManifest? manifest)
    {
        if (manifest is not null || !StorageInventory.GeminiShape(session, roots.GeminiTmp))
            throw new StorageException("remove-refused: this is not a chat or log of a known Gemini CLI folder.");
        if (StorageInventory.GeminiRefusal(session, machine.Locked) is { Length: > 0 } why) throw new StorageException("remove-refused: " + why);
        return RemoveParts(session, [roots.GeminiTmp], "known Gemini CLI", recycle, null);
    }

    // every part of the chat, as one group
    private StorageRemoval Quarantine(QuarantineStore quarantine, StorageSession session, List<string> paths)
    {
        if (StorageGuard.VolumeRefusal(session, machine.Volume) is { Length: > 0 } why) throw new StorageException("recycle-refused: " + why);
        foreach (var path in paths)
            if (!File.Exists(path) && !Directory.Exists(path)) throw new StorageException("recycle-missing: " + path);
        var moved = quarantine.Move(batch ??= quarantine.NewBatch(), Guid.NewGuid().ToString("N"), session.Title, paths);
        return new(moved.Paths, []) { QuarantinedUntil = moved.PurgeAfter };
    }

    // exactly the files the manifest lists, then the folders left empty; anything else stays and is reported
    private StorageRemoval RemoveArchived(StorageSession session, ArchiveManifest manifest, string[] allowed, string label, bool recycle)
    {
        AssertUnchanged(manifest, allowed, label);
        var files = manifest.Parts.Select(p => p.OriginalPath).Where(File.Exists).ToList();
        var done = new List<string>();
        if (recycle && files.Count > 0) done.AddRange(Recycle(session, files));
        else
            foreach (var file in files)
            {
                File.Delete(file);
                done.Add(file);
            }
        var skipped = new List<string>();
        foreach (var part in session.Parts.Where(p => p.Kind == "dir"))
        {
            RemoveEmptyFolders(part.Path, done);
            skipped.AddRange(StorageGuard.Files(part.Path).Select(f => $"{f.FullName} was not archived, so it was kept"));
        }
        return new(done, skipped);
    }

    /// <summary>Throws when a file of the manifest is no longer what was archived. A file already gone is fine.</summary>
    private static void AssertUnchanged(ArchiveManifest manifest, string[] allowed, string label)
    {
        foreach (var part in manifest.Parts)
        {
            if (!StorageGuard.PathAllowed(part.OriginalPath, allowed)) throw new StorageException($"remove-refused: {part.OriginalPath} is not inside a {label} folder.");
            StorageGuard.AssertIsolated(part.OriginalPath, "remove-refused");
            var file = new FileInfo(part.OriginalPath);
            if (!file.Exists) continue;
            var sameSize = file.Length == part.Size;
            if (sameSize && part.MtimeUtcTicks == file.LastWriteTimeUtc.Ticks) continue;
            if (!sameSize || ArchiveFile.Sha256(part.OriginalPath) != part.Sha256)
                throw new StorageException($"remove-refused: {part.OriginalPath} changed after it was archived, so nothing of this session was removed.");
        }
    }

    // children first, never through a junction and never recursively
    private static void RemoveEmptyFolders(string folder, List<string> gone)
    {
        var info = new DirectoryInfo(folder);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        foreach (var child in SafeScan.SubFolders(info)) RemoveEmptyFolders(child.FullName, gone);
        try
        {
            if (Directory.EnumerateFileSystemEntries(folder).Any()) return;
            Directory.Delete(folder);
            gone.Add(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal List<string> Recycle(StorageSession session, IReadOnlyList<string> paths)
    {
        if (session.Is.DbUnreadable) throw new StorageException("recycle-refused: the database of this profile could not be read, so what belongs to this session is not known.");
        if (StorageGuard.NotRecyclable(session, machine.Volume) is { Length: > 0 } why) throw new StorageException("recycle-refused: " + why);
        // before anything moves: a path that is not there is not a success
        foreach (var path in paths)
            if (!File.Exists(path) && !Directory.Exists(path)) throw new StorageException("recycle-missing: " + path);
        foreach (var path in paths)
        {
            machine.Recycle(path);
            if (File.Exists(path) || Directory.Exists(path)) throw new StorageException($"recycle-failed: {path} is still there after it was sent to the Recycle Bin.");
        }
        return [.. paths];
    }

    // Codex is changed through its app-server: thread/delete removes row and rollout; Recycle is thread/archive, then the bin
    private StorageRemoval RemoveCodex(StorageSession session, bool recycle, ArchiveManifest? manifest)
    {
        var profile = session.Profiles.Count > 0 ? session.Profiles[0].Id : "";
        var home = roots.CodexHomes.FirstOrDefault(h => h.Id.Equals(profile, StringComparison.OrdinalIgnoreCase))?.Home
            ?? throw new StorageException($"codex-home-unknown: no CODEX_HOME is known for profile '{profile}'.");
        if (manifest is not null) AssertUnchanged(manifest, [home], "CODEX_HOME");
        var rollout = session.Parts.FirstOrDefault(p => p.Role == "rollout");
        var noRow = session.Is.NoRow;
        if (rollout is not null && (noRow || recycle) && !StorageGuard.PathAllowed(rollout.Path, [home]))
            throw new StorageException($"remove-refused: {rollout.Path} is not inside CODEX_HOME.");
        // Codex cannot load a chat only its cache still has, and there is no file to recycle
        if (!noRow && rollout is null && new StorageClearer(roots, machine) is var clearer && clearer.CacheOnly(session))
        {
            // an archive holds nothing of it, so it must not be removed on the strength of one
            if (manifest is not null)
                throw new StorageException("remove-refused: only Codex's cache has this chat, and the archive holds nothing of it. Delete removes it.");
            clearer.DeleteCacheOnly(session);
            return new([session.Id], []);
        }
        const string noRpc = "codex-rpc-missing: Codex sessions are changed through the Codex app-server only.";
        if (!recycle)
        {
            if (noRow)
            {
                if (rollout is null) return new([], []);
                File.Delete(rollout.Path);
                return new([rollout.Path], []);
            }
            (machine.CodexRpc ?? throw new StorageException(noRpc))(home, "thread/delete", session.Id);
            return new([session.Id], []);
        }
        if (rollout is null) throw new StorageException("recycle-refused: nothing to send to the Recycle Bin (this session has no file).");
        var viaRpc = !(noRow || session.Is.CodexArchived);
        if (viaRpc && machine.CodexRpc is null) throw new StorageException(noRpc);
        var target = viaRpc ? Path.Combine(home, "archived_sessions", Path.GetFileName(rollout.Path)) : rollout.Path;
        var moved = session with { Parts = [new StoragePart("rollout", target, "file", rollout.Bytes)] };
        // asked before anything moves
        if (StorageGuard.NotRecyclable(moved, machine.Volume) is { Length: > 0 } why) throw new StorageException("recycle-refused: " + why);
        if (viaRpc) machine.CodexRpc!(home, "thread/archive", session.Id);
        return new(Recycle(moved, [target]), []);
    }
}
