namespace Switcher.Core;

/// <summary>A refused or failed storage write; the message starts with the code the PowerShell app uses.</summary>
public sealed class StorageException(string message) : IOException(message);

public sealed record StorageClaudeRoot(string Id, string Name, string SessionRoot, bool IsDefault, string DataDir = "");

/// <summary>Kind is Antigravity's: "app" or "ide".</summary>
public sealed record StorageHome(string Id, string Name, string Home, string Kind = "app");

/// <summary>The folders a session may be read from, removed from and restored into.</summary>
public sealed record StorageRoots(string ClaudeProjects, IReadOnlyList<StorageClaudeRoot> ClaudeProfiles,
    IReadOnlyList<StorageHome> CodexHomes, IReadOnlyList<StorageHome> AgyDirs)
{
    /// <summary>~\.gemini\tmp, where Gemini CLI keeps a folder per project; "" for none.</summary>
    public string GeminiTmp { get; init; } = "";
}

/// <summary>Kind local (Path) or drive (SyncRoot, MachineId, Key). PathMap: another machine's folder to this machine's.</summary>
public sealed record StorageTarget(string Kind, string Path = "", string SyncRoot = "", string MachineId = "", byte[]? Key = null,
    IReadOnlyDictionary<string, string>? PathMap = null);

/// <summary>The profile ids whose app runs, per harness, and the folders of the running Claude CLIs ('*': one could not be read).</summary>
public sealed record StorageRunning(IReadOnlyList<string>? Claude = null, IReadOnlyList<string>? Antigravity = null,
    IReadOnlyList<string>? Codex = null, IReadOnlyList<string>? CliCwds = null)
{
    /// <summary>The folders of the running Gemini CLIs, '*' for one that could not be read.</summary>
    public IReadOnlyList<string>? GeminiCwds { get; init; }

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

    /// <summary>Where Delete puts a chat with a path too long for the Recycle Bin (UI-48); null: such a chat is refused.</summary>
    public QuarantineStore? Quarantine { get; init; }
}
