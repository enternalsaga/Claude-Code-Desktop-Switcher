using System.Text.Json.Nodes;

namespace Switcher.Core;

public sealed record CodexThreadRef(string ProfileId, string ChatId);
/// <summary>Status: done, skipped or failed. <paramref name="Rollout"/> is where the file is now, of a done row.</summary>
public sealed record CodexArchiveRow(string ProfileId, string ChatId, string Status, string Reason = "", string? Rollout = null);

/// <summary>
/// Archives and unarchives Codex chats through Codex's own app-server, which moves the rollout and writes state_5.sqlite
/// itself: nothing here opens either for writing. No sign-in is needed and no model is called.
/// </summary>
public sealed class CodexArchive(Func<IReadOnlyList<CodexProfile>> profiles, ProfileGuard guard, Func<string, CodexAppServer> start,
    Action<string>? log = null, TimeSpan? timeout = null)
{
    private const string Done = "done", Skipped = "skipped", Failed = "failed";
    public const string Compressed = "Compressed by Storage; restore it first";

    /// <summary>Row by row: what fails or times out fails alone, and the next one gets a new server.</summary>
    public IReadOnlyList<CodexArchiveRow> Apply(IReadOnlyList<CodexThreadRef> items, bool archive)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(30);
        var rows = new List<CodexArchiveRow>();
        var all = profiles();
        foreach (var group in items.GroupBy(i => i.ProfileId, StringComparer.OrdinalIgnoreCase))
        {
            var profile = all.FirstOrDefault(p => p.Id.Equals(group.Key, StringComparison.OrdinalIgnoreCase));
            var running = profile is not null && !guard.TestCodex(profile.IsDefault, profile.UserDataDir).Idle;
            CodexAppServer? server = null;
            try
            {
                foreach (var item in group)
                {
                    var row = new CodexArchiveRow(item.ProfileId, item.ChatId, Skipped);
                    if (profile is null) { rows.Add(row with { Reason = "no-profile" }); continue; }
                    if (running) { rows.Add(row with { Reason = "profile-running" }); continue; }
                    try
                    {
                        if (CodexChats.ThreadRow(profile, item.ChatId, log) is not { } thread) { rows.Add(row with { Reason = "row-gone" }); continue; }
                        if (CodexChats.Text(thread, "archived") is not (null or "0") == archive)
                        {
                            rows.Add(row with { Reason = archive ? "already-archived" : "not-archived" });
                            continue;
                        }
                        var rollout = CodexChats.ResolveRollout(CodexChats.Text(thread, "rollout_path"));
                        // what Codex does with a compressed rollout was never tried, so it is not guessed at
                        if (rollout?.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) == true) { rows.Add(row with { Reason = Compressed }); continue; }
                        if (rollout is not null && StorageGuard.IsLocked(rollout)) { rows.Add(row with { Reason = "file-in-use" }); continue; }
                        if (server is null)
                        {
                            server = start(profile.CodexHome);
                            CodexThreads.Initialize(server, limit);
                        }
                        // UI-42B, tried on codex-cli 0.175.0: archive moves the rollout to archived_sessions and sets archived=1;
                        // unarchive puts both back with the bytes unchanged and bumps updated_at. A refused call changes nothing.
                        server.Call(archive ? "thread/archive" : "thread/unarchive", new JsonObject { ["threadId"] = item.ChatId }, limit);
                        var after = CodexChats.ThreadRow(profile, item.ChatId, log);
                        rows.Add(row with
                        {
                            Status = Done,
                            Rollout = after is null ? null : CodexChats.ResolveRollout(CodexChats.Text(after, "rollout_path")),
                        });
                    }
                    catch (Exception ex) when (ex is CodexException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                    {
                        log?.Invoke($"{(archive ? "Archive" : "Unarchive")} of {item.ChatId} failed: {ex.Message}");
                        rows.Add(row with { Status = Failed, Reason = ex.Message });
                        // after a failure the server may be gone or half way through
                        server?.Dispose();
                        server = null;
                    }
                }
            }
            finally { server?.Dispose(); }
        }
        // in the order asked
        return items.Select(i => rows.First(r => r.ProfileId == i.ProfileId && r.ChatId == i.ChatId)).ToList();
    }
}
