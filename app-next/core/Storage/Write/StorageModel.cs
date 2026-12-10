namespace Switcher.Core;

/// <summary>A refused or failed storage write; the message starts with the code the PowerShell app uses.</summary>
public sealed class StorageException(string message) : IOException(message);

/// <summary>One piece of a session on disk. Kind: file, dir or row (a database row, never touched here).</summary>
public sealed record StoragePart(string Role, string Path, string Kind, long Bytes = 0, long MTimeTicks = 0, string ProfileId = "");

public sealed record StorageProfile(string Id, string Name);

public sealed record StorageFlags(bool DbUnreadable = false, bool NoRow = false, bool CodexArchived = false, bool Trimmable = false,
    bool HasZst = false, bool Subagent = false);

/// <summary>A session as the inventory (S5) gives it: only what the writes need. Times are Unix milliseconds.</summary>
public sealed record StorageSession(string Key, string Harness, string Id, string Title, string? Cwd, long? LastActivity, long Bytes,
    IReadOnlyList<StoragePart> Parts, IReadOnlyList<StorageProfile> Profiles, StorageFlags? Flags = null, long? Created = null)
{
    public StorageFlags Is => Flags ?? new StorageFlags();
}

public sealed record StorageClaudeRoot(string Id, string Name, string SessionRoot, bool IsDefault);

public sealed record StorageHome(string Id, string Name, string Home);

/// <summary>The folders a session may be read from, removed from and restored into.</summary>
public sealed record StorageRoots(string ClaudeProjects, IReadOnlyList<StorageClaudeRoot> ClaudeProfiles,
    IReadOnlyList<StorageHome> CodexHomes, IReadOnlyList<StorageHome> AgyDirs);

/// <summary>Kind local (Path) or drive (SyncRoot, MachineId, Key). PathMap: another machine's folder to this machine's.</summary>
public sealed record StorageTarget(string Kind, string Path = "", string SyncRoot = "", string MachineId = "", byte[]? Key = null,
    IReadOnlyDictionary<string, string>? PathMap = null);

/// <summary>The profile ids whose app runs, per harness, and the folders of the running Claude CLIs ('*': one could not be read).</summary>
public sealed record StorageRunning(IReadOnlyList<string>? Claude = null, IReadOnlyList<string>? Antigravity = null,
    IReadOnlyList<string>? Codex = null, IReadOnlyList<string>? CliCwds = null)
{
    public IReadOnlyList<string> Of(string harness) => harness switch
    {
        "claude" => Claude ?? [], "antigravity" => Antigravity ?? [], "codex" => Codex ?? [], _ => [],
    };
}

public sealed record StorageGuardOptions(StorageRunning? Running = null, int RecentMinutes = 30, IReadOnlyList<string>? IncludeRecent = null);

/// <summary>What Windows says about the volume of a path; null for what could not be found out.</summary>
public sealed record StorageVolume(DriveType? DriveType, bool IsDriveFs, int? NukeOnDelete, long? MaxCapacityMB);

/// <summary>Every look at the machine and every call into another program, so that tests give doubles.</summary>
/// <param name="CodexRpc">CODEX_HOME, method (thread/delete, thread/archive, thread/read) and thread id.</param>
public sealed record StorageMachine(Func<string, bool> Locked, Func<string, StorageVolume?> Volume, Action<string> Recycle,
    Action<string, string, string>? CodexRpc = null, Func<DateTimeOffset>? Clock = null)
{
    public DateTimeOffset Now => Clock?.Invoke() ?? DateTimeOffset.UtcNow;
}
