namespace Switcher.Core;

/// <summary>One piece of a session on disk. Kind: file, dir or row (a database row, never touched by the writes).</summary>
public sealed record StoragePart(string Role, string Path, string Kind, long Bytes = 0, long MTimeTicks = 0, string ProfileId = "",
    int Files = 1);

public sealed record StorageProfile(string Id, string Name);

public sealed record StorageFlags(bool DbUnreadable = false, bool NoRow = false, bool CodexArchived = false, bool Trimmable = false,
    bool HasZst = false, bool Subagent = false);

/// <summary>
/// The one record of a session of the Storage page: the inventory fills it and the writes read it. Times are Unix
/// milliseconds. Source is where the chat was made: "Desktop" or "CLI" (Claude), the thread's own (Codex), "App" or "IDE"
/// (Antigravity).
/// </summary>
public sealed record StorageSession(string Key, string Harness, string Id, string Title, string? Cwd, long? LastActivity, long Bytes,
    IReadOnlyList<StoragePart> Parts, IReadOnlyList<StorageProfile> Profiles, StorageFlags? Flags = null, long? Created = null,
    string Source = "")
{
    public StorageFlags Is => Flags ?? new StorageFlags();
}
