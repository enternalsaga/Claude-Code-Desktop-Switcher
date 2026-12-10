using System.Globalization;

namespace Switcher.Core;

/// <summary>The Mirror column of a chat list, and when a Codex re-sync is due (Ui.Mirror.ps1).</summary>
public static class MirrorStatus
{
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(60), ErrorBackoff = TimeSpan.FromSeconds(300);

    public static string Text(string state, string error = "", bool codexSync = false, string syncStatus = "", DateTimeOffset? syncAt = null,
        string syncError = "", DateTimeOffset? updatedAt = null, bool syncPending = false)
    {
        if (state == "missing") return "Source missing";
        if (state == "error") return error.Length > 0 ? error : "Mirror error";
        if (codexSync && syncStatus.Length > 0)
        {
            if (syncStatus == "error") return syncError.Length > 0 ? syncError : "Codex sync error";
            var text = syncStatus switch
            {
                "imported" or "exists" => syncAt is { } at ? "Synced to Codex " + Time(at) : "Synced to Codex",
                "skipped" => "Codex skipped: close the thread in Codex or stop chatting there, then retry",
                "not-detected" => "Codex did not detect the session (folder gone?)",
                _ => "",
            };
            if (text.Length > 0) return syncPending || updatedAt > syncAt ? text + " (pending)" : text;
        }
        return updatedAt is { } u ? "Live, updated " + Time(u) : "Live";
    }

    private static string Time(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Only a Claude chat with sync on, quiet for a minute, with no sync running and not just failed.</summary>
    public static bool SyncDue(MirrorPin pin, DateTimeOffset? lastEvent, DateTimeOffset? lastError, DateTimeOffset now, bool busy = false) =>
        !busy && lastEvent is { } changed && pin.Harness.Equals("claude", StringComparison.OrdinalIgnoreCase) && pin.CodexSync && pin.State == "ok"
        && now - changed >= Quiet && !(lastError is { } failed && now - failed < ErrorBackoff);
}
