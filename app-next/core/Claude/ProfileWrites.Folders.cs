using System.Text.RegularExpressions;

namespace Switcher.Core;

// the changes that touch a profile's folder: delete, and the one-time move out of ClaudeProfiles\<id>
public sealed partial class ProfileWrites
{
    private const string NewFolderHoldsFiles = "the new folder already holds files";

    public ProfileChange PlanRemove(string id)
    {
        var profile = Find(id);
        var change = new ProfileChange("delete", id, profile?.Name ?? id, "", Skipped);
        if (Same.Equals(id, ProfilePaths.DefaultName)) return change with { Reason = "The Default profile cannot be deleted." };
        if (profile is null) return change with { Reason = "row-gone" };
        var path = paths.ProfilePath(profile.Id);
        change = change with { Id = profile.Id, Path = path };
        if (!IsOurs(path, profile.Id)) return change with { Reason = $"Refusing to delete '{path}'." };
        var idle = Idle(path);
        if (!idle.Idle)
            return change with
            {
                Status = idle.Reason == "running" ? "profile-running" : idle.Reason,
                Reason = $"Close the '{profile.Name}' window before deleting it.",
            };
        return change with { Status = WouldDo };
    }

    // never recurse into anything but a profile folder of ours: ClaudeProfile-<id> directly under LocalAppData, or <id> in the
    // old place
    private bool IsOurs(string path, string id)
    {
        if (Regex.IsMatch(id, @"^\.|[\\/]")) return false;
        var leaf = System.IO.Path.GetFileName(path);
        var parent = System.IO.Path.GetDirectoryName(path);
        return Same.Equals(parent, paths.LocalAppData.TrimEnd('\\')) && Same.Equals(leaf, ProfilePaths.ProfileDirPrefix + id) ||
               Same.Equals(parent, paths.ProfileRoot) && Same.Equals(leaf, id);
    }

    private ProfileChange Remove(ProfileChange change)
    {
        if (Directory.Exists(change.Path)) DeleteTree(new DirectoryInfo(change.Path));
        // the junction at the old place goes with it; its target is not followed
        var link = System.IO.Path.Combine(paths.ProfileRoot, change.Id);
        if (ProfilePaths.IsJunction(link)) Directory.Delete(link);
        shortcuts?.Remove(change.Name);
        var icons = new DirectoryInfo(System.IO.Path.Combine(switcherHome, "icons"));
        if (icons.Exists)
        {
            var stale = new Regex("^" + Regex.Escape(change.Id) + "(-.)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            foreach (var icon in icons.GetFiles("*.ico").Where(f => stale.IsMatch(System.IO.Path.GetFileNameWithoutExtension(f.Name))))
                try { icon.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        SetLabel(change.Id, null);
        return change with { Status = Done };
    }

    // read-only files are deleted too; a junction or link inside goes as itself, what it points to stays
    private static void DeleteTree(DirectoryInfo folder)
    {
        if (!folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            foreach (var entry in folder.GetFileSystemInfos())
            {
                if (entry is DirectoryInfo child) DeleteTree(child);
                else
                {
                    entry.Attributes = FileAttributes.Normal;
                    entry.Delete();
                }
            }
        folder.Delete();
    }

    /// <summary>The profiles still in the old place, where Cowork's VM never starts, and whether each can move now.</summary>
    public List<ProfileChange> PlanMoveLegacy()
    {
        var root = new DirectoryInfo(paths.ProfileRoot);
        if (!root.Exists) return [];
        return root.GetDirectories().Where(d => !d.Name.StartsWith('.') && !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .Select(d => PlanMove(d.Name)).ToList();
    }

    private ProfileChange PlanMove(string id)
    {
        var from = System.IO.Path.Combine(paths.ProfileRoot, id);
        var change = new ProfileChange("move", id, id, from, Skipped);
        if (id.Length == 0 || id.StartsWith('.') || id.IndexOfAny(['\\', '/']) >= 0 || !Directory.Exists(from) || ProfilePaths.IsJunction(from))
            return change with { Reason = "row-gone" };
        var idle = Idle(from);
        if (!idle.Idle) return change with { Status = idle.Reason == "running" ? "profile-running" : idle.Reason };
        var target = Target(id);
        if (Directory.Exists(target) && Directory.EnumerateFiles(target, "*", AllFiles).Any()) return change with { Reason = NewFolderHoldsFiles };
        return change with { Status = WouldDo };
    }

    private static readonly EnumerationOptions AllFiles = new() { RecurseSubdirectories = true, AttributesToSkip = 0 };

    private string Target(string id) => System.IO.Path.Combine(paths.LocalAppData, ProfilePaths.ProfileDirPrefix + id);

    /// <summary>
    /// Moves what can move and logs why the rest stays, as the PowerShell app does at each start. Same volume, so a move is a
    /// rename: it happens whole or not at all.
    /// </summary>
    public List<ProfileChange> MoveLegacy()
    {
        var results = new List<ProfileChange>();
        foreach (var row in PlanMoveLegacy())
        {
            var result = row.Status == WouldDo ? Apply(row) : row;
            // a profile that stays because it is open is no failure
            if (result.Status is Skipped or Failed)
                Log($"Left profile '{row.Id}' in {row.Path}, not moved to {Target(row.Id)}: {result.Reason}");
            results.Add(result);
        }
        return results;
    }

    private ProfileChange Move(ProfileChange change)
    {
        var target = Target(change.Id);
        // only an empty leftover is in the way: it holds no files at all
        if (Directory.Exists(target))
        {
            try { DeleteTree(new DirectoryInfo(target)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return change with { Status = Failed, Reason = $"the empty new folder is in use: {ex.Message}" };
            }
        }
        Directory.Move(change.Path, target);
        // Claude writes absolute paths into a profile: a junction at the old place keeps them resolving
        try { (createJunction ?? Junction.Create)(change.Path, target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"Moved profile '{change.Id}' but could not leave a junction at {change.Path}: {ex.Message}");
        }
        MoveRedirected(change.Id, change.Path, target);
        return change with { Status = Done };
    }

    // the Store build can keep part of a profile in the package's LocalCache, under the same relative path: it moves along
    private void MoveRedirected(string id, string oldPath, string newPath)
    {
        if (paths.Redirected(oldPath) is not { } from || paths.Redirected(newPath) is not { } to || !Directory.Exists(from)) return;
        var why = Directory.Exists(to) ? "that folder already exists" : null;
        if (why is null)
            try { Directory.Move(from, to); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { why = ex.Message; }
        if (why is not null) Log($"Left part of profile '{id}' in {from}, not moved to {to}: {why}");
    }
}
