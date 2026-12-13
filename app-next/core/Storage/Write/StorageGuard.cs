using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using SearchOption = System.IO.SearchOption;

namespace Switcher.Core;

public sealed record StorageSafety(bool Safe, string State, string Reason);

/// <summary>Storage.Guard.ps1: what may be touched and what may go to the Recycle Bin.</summary>
public static partial class StorageGuard
{
    private const int WalkLimit = 2000;

    /// <summary>Held open by someone without sharing, or not ours to open: then we cannot tell.</summary>
    public static bool IsLocked(string path)
    {
        if (!File.Exists(path)) return false;
        try { using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); return false; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    public static string CliBlockReason(string? cwd, IReadOnlyList<string> cliCwds)
    {
        if (cliCwds.Contains("*")) return "A Claude CLI is running and its folder could not be read; close Claude Code terminals first.";
        var folder = (cwd ?? "").TrimEnd('\\');
        return folder.Length > 0 && cliCwds.Select(c => c.TrimEnd('\\')).Any(c => c.Length > 0 && (Under(c, folder) || Under(folder, c)))
            ? "A Claude CLI is running in the folder of this session." : "";
    }

    private static bool Under(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + '\\', StringComparison.OrdinalIgnoreCase);

    // junctions and symlinks left out; a folder that cannot be read ends the walk with what was seen
    private static IEnumerable<FileSystemInfo> Walk(string folder, int limit)
    {
        var todo = new Stack<string>([folder]);
        var seen = 0;
        while (todo.Count > 0 && seen < limit)
        {
            FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(todo.Pop()).GetFileSystemInfos(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
            foreach (var entry in entries)
            {
                if (seen++ >= limit) yield break;
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (entry is DirectoryInfo) todo.Push(entry.FullName);
                yield return entry;
            }
        }
    }

    private static long NewestTicks(StoragePart part)
    {
        if (part.Kind == "file") return File.Exists(part.Path) ? File.GetLastWriteTimeUtc(part.Path).Ticks : 0;
        if (part.Kind != "dir" || !Directory.Exists(part.Path)) return 0;
        return Walk(part.Path, WalkLimit).OfType<FileInfo>().Select(f => f.LastWriteTimeUtc.Ticks).DefaultIfEmpty(0).Max();
    }

    /// <summary>Only an idle session is safe; <paramref name="options"/> may let a recent one through, never a live or protected one.</summary>
    public static StorageSafety Check(StorageSession session, StorageGuardOptions options, StorageMachine machine)
    {
        if (session.Is.DbUnreadable) return new(false, "idle", "The database of this profile could not be read, so what belongs to this session is not known.");
        if (session.Parts.Any(p => p.Kind == "file" && machine.Locked(p.Path))) return new(false, "live", "A file of this session is open in another program.");
        if (session.Harness == "antigravity" && PresenceHeld(session, machine))
            return new(false, "live", "The conversation is open in Antigravity");
        var running = options.Running ?? new StorageRunning();
        if (session.Harness == "claude" && CliBlockReason(session.Cwd, running.CliCwds ?? []) is { Length: > 0 } why) return new(false, "live", why);
        // a Codex instance of Cockpit is told apart from a running Codex by its command line, so it is checked here too
        if (session.Harness != "codex" || session.Profiles.Any(p => CockpitInstances.IsCockpit(p.Id)))
        {
            var open = running.Of(session.Harness);
            var hit = session.Profiles.Where(p => open.Contains(p.Id, StringComparer.OrdinalIgnoreCase)).Select(p => p.Name).ToList();
            if (hit.Count > 0) return new(false, "protected", $"Close {string.Join(", ", hit)} first: its app is running.");
        }
        // looked at again now: the scan may be hours old
        var newest = session.Parts.Select(p => Math.Max(p.MTimeTicks, NewestTicks(p))).DefaultIfEmpty(0).Max();
        var window = options.RecentMinutes * TimeSpan.TicksPerMinute;
        var now = machine.Now;
        var recent = newest > 0 && now.UtcTicks - newest < window;
        if (!recent && session.LastActivity is > 0 and var last)
        {
            var ms = now.ToUnixTimeMilliseconds();
            recent = ms - last < options.RecentMinutes * 60000L && last <= ms + 60000;
        }
        if (!recent) return new(true, "idle", "");
        return options.IncludeRecent?.Contains(session.Key) == true
            ? new(true, "recent", "Included anyway although it was used in the last minutes.")
            : new(false, "recent", $"Used in the last {options.RecentMinutes} minutes.");
    }

    // whoever has a conversation loaded holds presence\<id>.lock of the data folder, beside conversations. For a chat of
    // the agy CLI this is the only sign between two turns: no app runs that could be told to close
    private static bool PresenceHeld(StorageSession session, StorageMachine machine) => session.Parts
        .Where(p => p.Role.StartsWith("conversation-", StringComparison.Ordinal))
        .Select(p => Path.GetDirectoryName(Path.GetDirectoryName(p.Path)))
        .Any(home => home is not null && machine.Locked(Path.Combine(home, "presence", session.Id + ".lock")));

    [GeneratedRegex(@"\A(?:[A-Za-z]:\\|\\\\)")]
    private static partial Regex Absolute();

    /// <summary>A path in an isolated Antigravity profile must not pass through a junction or link.</summary>
    internal static void AssertIsolated(string path, string refused)
    {
        try { AgyPaths.CheckIsolated(path); }
        catch (AgyException ex) { throw new StorageException($"{refused}: {ex.Message}"); }
    }

    /// <summary>A full path without a .. segment that lies below one of the roots, not a root itself.</summary>
    public static bool PathAllowed(string? path, IEnumerable<string?> roots)
    {
        if (string.IsNullOrEmpty(path) || path.Contains('\0') || !Absolute().IsMatch(path) || path.Split('\\', '/').Contains("..")) return false;
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
        return roots.Where(r => !string.IsNullOrEmpty(r)).Select(r => Path.GetFullPath(r!).TrimEnd('\\') + '\\')
            .Any(b => full.Length > b.Length && full.StartsWith(b, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The longest full path, in characters, that still goes to the Recycle Bin. Spike UI-45 (2026-12-12, Windows 11, the
    /// SendToRecycleBin call of SendToRecycleBin below): a tree whose longest path is 259 characters is kept and restores,
    /// one of 260 characters is deleted for good with no error. 259 is MAX_PATH - 1; the limit is 2 below that to be safe.
    /// </summary>
    internal const int RecyclePathLimit = 257;

    // every entry, however many: one long path missed here is a file Windows deletes for good
    private static int LongestPath(StoragePart part)
    {
        if (part.Kind != "dir" || !Directory.Exists(part.Path)) return part.Path.Length;
        var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        try { return Directory.EnumerateFileSystemEntries(part.Path, "*", all).Select(e => e.Length).Append(part.Path.Length).Max(); }
        // a folder that cannot be read may hold anything
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return int.MaxValue; }
    }

    /// <summary>A path of this session is too long for the Recycle Bin.</summary>
    public static bool HasLongPath(StorageSession session) => session.Parts.Any(p => p.Kind != "row" && LongestPath(p) > RecyclePathLimit);

    private static string NoBin(string why) => $"cannot go to the Recycle Bin, archive it instead ({why}).";

    /// <summary>"" when every file of the session will really land in the Recycle Bin, else why not. Unknown counts as no.</summary>
    public static string NotRecyclable(StorageSession session, Func<string, StorageVolume?> volume) =>
        HasLongPath(session) ? NoBin("a path is too long for the Recycle Bin, Windows could delete it for good") : VolumeRefusal(session, volume);

    /// <summary>What the drives of a session refuse, whatever the length of its paths.</summary>
    public static string VolumeRefusal(StorageSession session, Func<string, StorageVolume?> volume)
    {
        var byVolume = new Dictionary<string, (long Bytes, string Sample)>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in session.Parts.Where(p => p.Kind != "row"))
        {
            var root = (Path.GetPathRoot(part.Path) ?? "").ToUpperInvariant();
            byVolume[root] = byVolume.TryGetValue(root, out var seen) ? (seen.Bytes + part.Bytes, seen.Sample) : (part.Bytes, part.Path);
        }
        foreach (var (root, (bytes, sample)) in byVolume)
        {
            StorageVolume? info;
            try { info = volume(sample); }
            catch (Exception) { return NoBin("the drive could not be checked"); }
            if (info is null) return NoBin("the drive could not be checked");
            if (info.DriveType != DriveType.Fixed) return NoBin($"{root} is not a fixed drive");
            if (info.IsDriveFs) return NoBin($"{root} is a Google Drive drive");
            if (info.NukeOnDelete != 0) return NoBin($"the Recycle Bin of {root} is not set to keep deleted files");
            if (info.MaxCapacityMB is not { } megabytes) return NoBin($"the size of the Recycle Bin of {root} is not known");
            if (bytes >= megabytes * 1024 * 1024) return NoBin($"the session is larger than the Recycle Bin of {root}");
        }
        return "";
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder name, uint length);

    /// <summary>The real volume probe (spike S18): the drive and the bin's settings of the volume. Reads only.</summary>
    public static StorageVolume Volume(string path, IReadOnlyList<DriveAccount> driveFs)
    {
        var root = Path.GetPathRoot(path) ?? "";
        DriveType type;
        try { type = new DriveInfo(root).DriveType; }
        catch (Exception ex) when (ex is ArgumentException or IOException) { return new(null, false, null, null); }
        var isDriveFs = driveFs.Any(a => a.MyDrive is { } mine && string.Equals(Path.GetPathRoot(mine), root, StringComparison.OrdinalIgnoreCase));
        int? nuke = null;
        long? capacity = null;
        var name = new StringBuilder(64);
        if (GetVolumeNameForVolumeMountPointW(root, name, 64) && Regex.Match(name.ToString(), @"\{[0-9A-Fa-f-]{36}\}") is { Success: true } id)
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{id.Value}");
            nuke = key?.GetValue("NukeOnDelete") as int?;
            capacity = key?.GetValue("MaxCapacity") is int megabytes ? (uint)megabytes : null;
        }
        return new(type, isDriveFs, nuke, capacity);
    }

    public static void SendToRecycleBin(string path)
    {
        if (Directory.Exists(path)) FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else if (File.Exists(path)) FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }

    /// <summary>The probes of this computer.</summary>
    public static StorageMachine ThisComputer(Func<IReadOnlyList<DriveAccount>> driveFs, Action<string, string, string>? codexRpc = null) =>
        new(IsLocked, path => Volume(path, driveFs()), SendToRecycleBin, codexRpc);

    /// <summary>Every file below a folder, junctions left out.</summary>
    internal static IEnumerable<FileInfo> Files(string folder) => Directory.Exists(folder) ? Walk(folder, int.MaxValue).OfType<FileInfo>() : [];
}
