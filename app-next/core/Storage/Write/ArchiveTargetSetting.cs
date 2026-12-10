using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>Storage.ArchiveTarget in the settings: a local folder, or Drive (encrypted).</summary>
public sealed record ArchiveTargetSetting(string Kind, string Path = "")
{
    private const string Name = "Storage.ArchiveTarget";

    /// <summary>Null when unset or not usable.</summary>
    public static ArchiveTargetSetting? Get(SettingsStore settings)
    {
        if (settings.Get(Name) is not JsonObject value) return null;
        var (kind, path) = (ArchiveFile.Text(value, "kind"), ArchiveFile.Text(value, "path"));
        if (kind == "drive") return new("drive");
        return kind == "local" && SyncSettings.IsAbsolutePath(path) ? new("local", path.TrimEnd('\\')) : null;
    }

    public static void Set(SettingsStore settings, string kind, string path = "")
    {
        if (kind is not ("local" or "drive")) throw new StorageException("target-invalid: the archive target is a local folder or Drive.");
        if (kind == "local" && !SyncSettings.IsAbsolutePath(path))
            throw new StorageException($@"target-invalid: The archive folder must be a full path (D:\folder or \\server\share): {path}");
        settings.Set(Name, new JsonObject { ["kind"] = kind, ["path"] = kind == "local" ? path.TrimEnd('\\') : "" });
    }
}
