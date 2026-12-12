using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>
/// One chat in the quarantine, as the view shows it. Partial: a purge deleted only a part of it. Elsewhere: purged, or
/// being purged by another app.
/// </summary>
public sealed record QuarantineGroup(string Id, string Label, long Bytes, DateTimeOffset? PurgeAfter, bool Partial, bool Elsewhere,
    IReadOnlyList<string> Paths);

/// <summary>What one purge pass did.</summary>
public sealed record PurgeOutcome(int Purged, int Partial);

// restore, list and purge: the ways out of the quarantine
public sealed partial class QuarantineStore
{
    private const string AlreadyTaken = "already purged, or in progress in another app";

    /// <summary>The chats of this app that have a manifest. Items of DiskAtlas are not listed.</summary>
    public IReadOnlyList<QuarantineGroup> Groups() => Entries()
        .Where(e => e.Source == OurSource && e.Group.Length > 0)
        .Select(e => (Entry: e, HeldAt(e).State))
        .GroupBy(x => x.Entry.Group)
        .Select(g => new QuarantineGroup(g.Key, g.First().Entry.Label, g.Sum(x => x.Entry.Bytes), g.Min(x => x.Entry.PurgeAfter),
            g.Any(x => x.Entry.Partial), g.Any(x => x.State == Hold.Elsewhere),
            [.. g.Select(x => x.Entry.OriginalPath)]))
        .OrderBy(g => g.PurgeAfter)
        .ToList();

    /// <summary>
    /// Renames a whole group back. Refused when an original path exists again, its parent is gone (never made anew), or
    /// <paramref name="refusal"/> says why that path may not be written now (not a known folder, its app is open).
    /// </summary>
    public void Restore(string group, Func<string, string?> refusal)
    {
        lock (gate)
        {
            var entries = Entries().Where(e => e.Source == OurSource && e.Group == group && group.Length > 0).ToList();
            if (entries.Count == 0) throw new StorageException($"restore-refused: {AlreadyTaken}.");
            var held = entries.Select(e => (Entry: e, Path: CheckRestore(e, refusal))).ToList();

            var claimed = new List<(QuarantineEntry Entry, string Claim)>();
            var done = new List<(string Original, string Held)>();
            try
            {
                foreach (var (e, path) in held)
                {
                    claimed.Add((e, Claim(path, e.Item, "restoring") ?? throw new StorageException($"restore-refused: {AlreadyTaken}.")));
                    // a purge may have had it between the look and the claim
                    if (Read(e.ManifestPath, e.Root) is not { } now || new QuarantineEntry(e.Root, e.RunDir, e.Number, e.ManifestPath, e.Item, now).Partial)
                        throw new StorageException($"restore-refused: {AlreadyTaken}.");
                    CheckClaimed(e, path, claimed[^1].Claim);
                }
                foreach (var (e, claim) in claimed)
                {
                    var original = Path.GetFullPath(e.OriginalPath);
                    var inside = Path.Combine(claim, Path.GetFileName(original));
                    if (Rename(inside, original) is not 0 and var error)
                        throw new StorageException($"restore-refused: {original} could not be put back (Windows error {error}); nothing was restored.");
                    done.Add((original, inside));
                }
            }
            catch
            {
                foreach (var (original, inside) in Enumerable.Reverse(done))
                    if (Rename(original, inside) is not 0 and var error) probes.Log($"quarantine: {original} stayed restored (error {error})");
                foreach (var (e, claim) in claimed) Release(claim, e.Item);
                throw;
            }
            // the manifests last: until here every item can still be found again
            foreach (var (e, claim) in claimed)
            {
                Drop(claim, e.ManifestPath);
                probes.Log($"quarantine: restored {e.OriginalPath} (group {group})");
            }
        }
    }

    // what only the claimed folder can tell, now that nobody else can change it
    private void CheckClaimed(QuarantineEntry e, string held, string claim)
    {
        if (IsLink(File.GetAttributes(Extended(claim)))) throw new StorageException("restore-refused: its folder is a junction or link.");
        // taken over from a purge that died: it comes back only when nothing of it was deleted
        if (!Path.GetFileName(held).StartsWith(e.Number + ".purging-", StringComparison.OrdinalIgnoreCase)) return;
        if (Measure(Path.Combine(claim, Path.GetFileName(Path.GetFullPath(e.OriginalPath)))).Bytes >= e.Bytes) return;
        MarkPartial(e);
        throw new StorageException("restore-refused: a part of this chat was already deleted.");
    }

    // the folder to claim, once nothing speaks against the restore
    private string CheckRestore(QuarantineEntry e, Func<string, string?> refusal)
    {
        static StorageException No(string why) => new($"restore-refused: {why}.");
        var (state, held) = HeldAt(e);
        if (state == Hold.Elsewhere) throw No(AlreadyTaken);
        if (e.Partial) throw No("a part of this chat was already deleted");
        if (Refusal(e, held) is { } astray)
        {
            probes.Log($"quarantine: restore refused for {e.ManifestPath}: {astray}");
            throw No(astray);
        }
        var original = e.OriginalPath;
        if (original.Length == 0 || !Path.IsPathFullyQualified(original) || original.Split('\\', '/').Contains("..")) throw No("the manifest names no usable path");
        var full = Path.GetFullPath(original);
        if (refusal(full) is { Length: > 0 } why) throw No(why);
        if (!Exists(Path.Combine(held!, Path.GetFileName(full)))) throw No(AlreadyTaken);
        if (Exists(full)) throw No($"{full} exists again");
        var parent = Path.GetDirectoryName(full);
        if (parent is null || !Directory.Exists(Extended(parent))) throw No($"the folder {parent} is gone");
        for (var at = parent; at is not null; at = Path.GetDirectoryName(at))
            if (IsLink(File.GetAttributes(Extended(at)))) throw No($"{at} is a junction or link");
        return held!;
    }

    /// <summary>Deletes for good every item past its date, whoever put it there.</summary>
    public PurgeOutcome Purge(CancellationToken cancel = default) =>
        PurgeWhere(aged, e => e.PurgeAfter is { } after && after <= probes.Clock(), cancel);

    /// <summary>"Purge now": only this app's items, whatever their date, and only with the word PURGE typed.</summary>
    public PurgeOutcome PurgeNow(string confirm, CancellationToken cancel = default)
    {
        if (confirm != "PURGE") throw new StorageException("purge-refused: type PURGE to delete the quarantined chats for good.");
        // it takes items of any date, so it must not meet a move that is under way
        return PurgeWhere(gate, e => e.Source == OurSource, cancel);
    }

    private PurgeOutcome PurgeWhere(Lock one, Func<QuarantineEntry, bool> wanted, CancellationToken cancel)
    {
        lock (one)
        {
            int purged = 0, partial = 0;
            foreach (var e in Entries().Where(wanted))
            {
                if (cancel.IsCancellationRequested) break;
                var (state, held) = HeldAt(e);
                if (Refusal(e, held) is { } why)
                {
                    probes.Log($"quarantine: purge refused for {e.ManifestPath}: {why}");
                    continue;
                }
                // somebody else's: skipped. With nothing left of it at all, only the manifest is cleared away
                if (state == Hold.Elsewhere)
                {
                    if (Gone(e)) Forget(e);
                    continue;
                }
                var claim = Claim(held!, e.Item, "purging");
                if (claim is null) continue;
                if (DeleteTree(claim))
                {
                    Forget(e);
                    purged++;
                    probes.Log($"quarantine: purged {e.Item} ({e.OriginalPath})");
                    continue;
                }
                partial++;
                probes.Log($"quarantine: purgePartial {e.Item} ({e.OriginalPath}); it is tried again at the next pass");
                // marked before the name is given back, so that no restore takes a part for the whole
                MarkPartial(e);
                Release(claim, e.Item);
            }
            return new(purged, partial);
        }
    }

    private void MarkPartial(QuarantineEntry e)
    {
        try
        {
            var manifest = (JsonObject)e.Manifest.DeepClone();
            manifest["purgePartial"] = true;
            Write(e.ManifestPath, manifest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { probes.Log($"quarantine: {e.ManifestPath} was not marked: {ex.Message}"); }
    }

    // the manifest last, then the run folder when it is empty
    private void Forget(QuarantineEntry e)
    {
        try
        {
            File.Delete(Extended(e.ManifestPath));
            if (!Directory.EnumerateFileSystemEntries(Extended(e.RunDir)).Any()) Directory.Delete(Extended(e.RunDir));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { probes.Log($"quarantine: {e.ManifestPath} stayed: {ex.Message}"); }
    }

    // links are unlinked, never entered; read-only is cleared; what is already gone counts as deleted
    private bool DeleteTree(string path)
    {
        var all = true;
        try
        {
            var extended = Extended(path);
            var attributes = File.GetAttributes(extended);
            var directory = attributes.HasFlag(FileAttributes.Directory);
            if (directory && !IsLink(attributes))
                foreach (var child in new DirectoryInfo(extended).GetFileSystemInfos()) all &= DeleteTree(Path.Combine(path, child.Name));
            if (!all) return false;
            if (attributes.HasFlag(FileAttributes.ReadOnly) && !IsLink(attributes)) File.SetAttributes(extended, attributes & ~FileAttributes.ReadOnly);
            if (directory) Directory.Delete(extended);
            else File.Delete(extended);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return all; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            probes.Log($"quarantine: {path} could not be deleted: {ex.Message}");
            return false;
        }
    }
}
