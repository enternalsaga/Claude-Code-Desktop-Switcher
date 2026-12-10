using System.Globalization;

namespace Switcher.Core;

/// <summary>What the Drive catalog says about a chat.</summary>
public sealed record CatalogRow(string ChatKey, string? BundleId, double? LastActivityAt = null, string? MachineName = null);

/// <summary>What the last sync of a chat left on this machine.</summary>
public sealed record SyncEntry(string? LastBundleId, string? ProfileId, double? LocalActivityAtSync);

/// <summary>Sync: NoSync, NotOnDrive, Synced, LocalNewer, DriveNewer or Diverged.</summary>
public sealed record ChatStatus(string Sync, CatalogRow? Row, string? FromMachine, bool CwdMissing);

/// <summary>Where a chat stands against Drive (src\Ui.ChatStatus.ps1). The caller loads the catalog and the state.</summary>
public static class ChatStatuses
{
    public static string Key(string harness, string chatId) => $"{harness.ToLowerInvariant()}:{chatId}";

    /// <summary>chatKey to the first catalog row with that key.</summary>
    public static Dictionary<string, CatalogRow> Index(IEnumerable<CatalogRow>? catalog)
    {
        var map = new Dictionary<string, CatalogRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in catalog ?? []) map.TryAdd(row.ChatKey, row);
        return map;
    }

    /// <summary>A null catalog is "sync not loaded". <paramref name="missing"/> remembers, for a whole list, which folders are gone.</summary>
    public static ChatStatus Of(ListedChat chat, string harness, IReadOnlyDictionary<string, CatalogRow>? catalog,
        IReadOnlyDictionary<string, SyncEntry>? state, Dictionary<string, bool>? missing = null)
    {
        var cwdMissing = false;
        if (!string.IsNullOrEmpty(chat.Cwd) && (missing is null || !missing.TryGetValue(chat.Cwd, out cwdMissing)))
        {
            cwdMissing = !Directory.Exists(chat.Cwd);
            if (missing is not null) missing[chat.Cwd] = cwdMissing;
        }
        if (catalog is null) return new ChatStatus("NoSync", null, null, cwdMissing);
        var key = Key(harness, chat.ChatId);
        if (!catalog.TryGetValue(key, out var row)) return new ChatStatus("NotOnDrive", null, null, cwdMissing);
        var entry = Entry(state, key, chat);
        var same = entry is not null && SameBundle(row, entry);
        var unchanged = Unchanged(chat, entry);
        var sync = same ? unchanged ? "Synced" : "LocalNewer" : unchanged ? "DriveNewer" : "Diverged";
        return new ChatStatus(sync, row, row.MachineName, cwdMissing);
    }

    /// <summary>For a row of the Drive tab: NotHere, UpToDate, DriveNewer or Diverged.</summary>
    public static string OfCatalogRow(CatalogRow row, ListedChat? local, IReadOnlyDictionary<string, SyncEntry>? state)
    {
        if (local is null) return "NotHere";
        var entry = Entry(state, row.ChatKey, local);
        if (entry is not null && SameBundle(row, entry)) return "UpToDate";
        return Unchanged(local, entry) ? "DriveNewer" : "Diverged";
    }

    // an entry made for another profile says nothing about this chat
    private static SyncEntry? Entry(IReadOnlyDictionary<string, SyncEntry>? state, string key, ListedChat chat)
    {
        if (state is null || !state.TryGetValue(key, out var entry)) return null;
        var other = !string.IsNullOrEmpty(entry.ProfileId) && chat.ProfileId.Length > 0 &&
                    !entry.ProfileId.Equals(chat.ProfileId, StringComparison.OrdinalIgnoreCase);
        return other ? null : entry;
    }

    private static bool SameBundle(CatalogRow row, SyncEntry entry) =>
        string.Equals(row.BundleId ?? "", entry.LastBundleId ?? "", StringComparison.OrdinalIgnoreCase);

    // unknown activity cannot be called unchanged
    private static bool Unchanged(ListedChat chat, SyncEntry? entry) =>
        entry?.LocalActivityAtSync is double at && chat.Activity is double now && now <= at;

    /// <summary>"10:42" (today), "yesterday", "3 days" (up to 6), "2026-11-05"; "" without a time.</summary>
    public static string FormatWhen(double? unixMs, DateTime? now = null)
    {
        if (unixMs is not double ms) return "";
        var when = DateTimeOffset.FromUnixTimeMilliseconds((long)ms).LocalDateTime;
        var days = ((now ?? DateTime.Now).Date - when.Date).Days;
        return days switch
        {
            0 => when.ToString("HH:mm", CultureInfo.InvariantCulture),
            1 => "yesterday",
            >= 2 and <= 6 => $"{days} days",
            _ => when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
    }
}
