using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Switcher.Core;

/// <summary>What the machine says about Google Drive for desktop. Read only.</summary>
public interface IDriveFsSource
{
    /// <summary>The raw JSON of PerAccountPreferences, or null.</summary>
    string? ReadPreferences();
    string VolumeLabel(string mount);
    /// <summary>Root paths of the local volumes Drive mounted.</summary>
    IReadOnlyList<string> DriveVolumes();
}

public sealed class DriveFsSystem : IDriveFsSource
{
    public string? ReadPreferences()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Google\DriveFS");
        return key?.GetValue("PerAccountPreferences") as string;
    }

    public string VolumeLabel(string mount)
    {
        try { return new DriveInfo(mount[..1]).VolumeLabel; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    }

    // network drives are skipped so a dead share cannot stall the read
    public IReadOnlyList<string> DriveVolumes() => DriveInfo.GetDrives()
        .Where(d => d.DriveType == DriveType.Fixed && d.IsReady && Directory.Exists(Path.Combine(d.Name, ".shortcut-targets-by-id")))
        .Select(d => d.Name).ToList();
}

/// <summary>Label is the volume label, which Drive sets to the account's address: shown to the user, never stored.</summary>
public sealed record DriveAccount(string Token, string MountPoint, string Label, string? MyDrive);

/// <summary>Where the sync folder is. Path is null when it cannot be found; Reason: custom-missing, no-settings or token-not-mounted.</summary>
public sealed record SyncRoot(string? Path, string? Source, string? Reason);

public sealed record SyncMachine(string Id, string Name);

/// <summary>The Drive folder and the Sync.* settings (Harness.Sync.Config.ps1). Nothing here writes to Drive.</summary>
public sealed class SyncSettings(SettingsStore settings, IDriveFsSource drive)
{
    // the two names of "My Drive" that are known; anything else is found by the fallback
    private static readonly string[] MyDriveNames = ["My Drive", "Drive c" + (char)0x1EE7 + "a t" + (char)0x00F4 + "i"];

    public JsonNode? Get(string name) => settings.Get("Sync." + name);

    public string Text(string name) => Get(name)?.ToString() ?? "";

    public void Set(string name, JsonNode? value)
    {
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9]+\z")) throw new ArgumentException($"Bad sync setting name: {name}");
        if (name.Equals("Folder", StringComparison.OrdinalIgnoreCase) && value is not null && !IsFolderName(value.ToString()))
            throw new ArgumentException("Sync.Folder must be one plain folder name.");
        settings.Set("Sync." + name, value);
    }

    public static bool IsFolderName(string? name) =>
        name is not null && Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9 _.-]{0,63}\z") && !name.Contains("..");

    /// <summary>A full path on a drive letter or a UNC share: no '..' segment, no reserved characters, no ':' past the drive.</summary>
    public static bool IsAbsolutePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || Regex.IsMatch(path, "[\\x00-\\x1f<>|\"*?]")) return false;
        if (!Regex.IsMatch(path, @"\A(?:[A-Za-z]:\\|\\\\[^\\]+\\[^\\])")) return false;
        var rest = path[(path.StartsWith(@"\\", StringComparison.Ordinal) ? 2 : 3)..];
        return !rest.Contains(':') && !rest.Split('\\').Contains("..");
    }

    public IReadOnlyList<DriveAccount> Accounts()
    {
        var raw = drive.ReadPreferences();
        if (string.IsNullOrEmpty(raw)) return [];
        var entries = new List<(string Token, string Mount)>();
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("per_account_preferences", out var list) ||
                list.ValueKind != JsonValueKind.Array) return [];
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("key", out var key) || key.ToString().Length == 0) continue;
                var mount = entry.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Object &&
                    value.TryGetProperty("mount_point_path", out var at) ? at.ToString() : "";
                if (Regex.IsMatch(mount, @"\A[A-Za-z]\z")) mount = mount.ToUpperInvariant() + @":\";
                entries.Add((key.ToString(), mount));
            }
        }
        catch (JsonException) { return []; }

        // Drive writes no mount path for an account on its default letter. Only when exactly one account lacks it and exactly
        // one Drive volume is not taken by another account do the two surely belong together.
        if (entries.Count(e => e.Mount.Length == 0) == 1)
        {
            var claimed = entries.Select(e => e.Mount).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var free = drive.DriveVolumes().Where(v => !claimed.Contains(v)).ToList();
            if (free.Count == 1)
            {
                var n = entries.FindIndex(e => e.Mount.Length == 0);
                entries[n] = (entries[n].Token, free[0]);
            }
        }
        return entries.Where(e => e.Mount.Length > 0)
            .Select(e => new DriveAccount(e.Token, e.Mount, drive.VolumeLabel(e.Mount), FindMyDrive(e.Mount))).ToList();
    }

    // a folder with a known name, else (in a mount that holds .shortcut-targets-by-id) the first folder that is not another one
    private static string? FindMyDrive(string mount)
    {
        if (!Directory.Exists(mount)) return null;
        foreach (var name in MyDriveNames)
            if (Directory.Exists(Path.Combine(mount, name))) return Path.Combine(mount, name);
        if (!Directory.Exists(Path.Combine(mount, ".shortcut-targets-by-id"))) return null;
        string[] skip = ["Other computers", "Shared drives", "Computers"];
        return SafeScan.SubFolders(new DirectoryInfo(mount))
            .Where(d => d.Name[0] is not ('.' or '$') && !skip.Contains(d.Name, StringComparer.OrdinalIgnoreCase))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault()?.FullName;
    }

    /// <summary>A Drive folder that is mounted but not created yet still gets a path: the first machine creates it.</summary>
    public SyncRoot Root()
    {
        var custom = Text("CustomPath");
        if (custom.Length > 0)
            return IsAbsolutePath(custom) && Directory.Exists(custom) ? new SyncRoot(custom, "custom", null) : new SyncRoot(null, "custom", "custom-missing");
        var token = Text("DriveAccountToken");
        var folder = Text("Folder");
        if (folder.Length == 0) folder = "HarnessSync";
        if (token.Length == 0 || !IsFolderName(folder)) return new SyncRoot(null, null, "no-settings");
        var account = Accounts().FirstOrDefault(a => a.Token.Equals(token, StringComparison.OrdinalIgnoreCase));
        return account?.MyDrive is { } myDrive ? new SyncRoot(Path.Combine(myDrive, folder), "drive", null) : new SyncRoot(null, "drive", "token-not-mounted");
    }

    /// <summary>The id of this machine, made once.</summary>
    public SyncMachine Machine()
    {
        var id = Text("MachineId");
        if (!Regex.IsMatch(id, @"\A[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z", RegexOptions.IgnoreCase))
        {
            id = Guid.NewGuid().ToString();
            Set("MachineId", id);
        }
        return new SyncMachine(id, Environment.MachineName);
    }

    /// <summary>Named folders that differ per machine, for cwd mapping. Names ignore case.</summary>
    public Dictionary<string, string> PathRoots()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Get("PathRoots") is JsonObject stored)
            foreach (var (name, value) in stored)
                if (Regex.IsMatch(name, @"\A[A-Za-z0-9_-]+\z") && IsAbsolutePath(value?.ToString())) map[name] = value!.ToString();
        return map;
    }

    public void SetPathRoot(string name, string path)
    {
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9_-]+\z")) throw new ArgumentException($"Bad path root name: {name}");
        if (!IsAbsolutePath(path)) throw new ArgumentException($@"The path root must be a full path (D:\folder or \\server\share): {path}");
        var roots = PathRoots();
        roots[name] = path.Length > 3 ? path.TrimEnd('\\') : path;
        Set("PathRoots", new JsonObject(roots.Select(r => KeyValuePair.Create<string, JsonNode?>(r.Key, r.Value))));
    }
}
