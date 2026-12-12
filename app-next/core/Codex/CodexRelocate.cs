using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>Status: done, skipped or failed. OldFolder: where a done row was, for Undo (UI-56).</summary>
public sealed record CodexRelocateRow(string ProfileId, string ChatId, string Status, string Reason = "", string? OldFolder = null);

/// <summary>
/// UI-47, UI-56: points Codex chats at another folder, through Codex's own app-server (thread/resume with a cwd,
/// tried on codex-cli 0.175.0: it writes threads.cwd in state_5.sqlite at once, leaves the rollout as it is, and a new server
/// reads the new folder). Nothing here opens the database or a rollout for writing; no turn is run and no sign-in is needed.
/// </summary>
public sealed class CodexRelocate(Func<IReadOnlyList<CodexProfile>> profiles, ProfileGuard guard, Func<string, CodexAppServer> start,
    Action<string>? log = null, TimeSpan? timeout = null, Func<CodexProfile, string, string?>? readFolder = null)
{
    private const string Done = "done", Skipped = "skipped", Failed = "failed";

    /// <summary>The folder Codex keeps for a thread, after the \\?\ prefix; null when the row is gone.</summary>
    private string? FolderOf(CodexProfile profile, string chatId) =>
        (readFolder ?? ((p, id) => CodexChats.ThreadRow(p, id, log) is { } row ? CodexChats.Text(row, "cwd") : null))(profile, chatId)
            is { } raw ? CodexChats.FromCodexPath(raw) : null;

    /// <summary>Row by row: what fails or times out fails alone, and the next one gets a new server.</summary>
    public IReadOnlyList<CodexRelocateRow> Apply(IReadOnlyList<CodexThreadRef> items, string folder, Func<string, string>? orca = null)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(30);
        var rows = new List<CodexRelocateRow>();
        var all = profiles();
        var there = Path.IsPathFullyQualified(folder) && Directory.Exists(folder);
        foreach (var group in items.GroupBy(i => i.ProfileId, StringComparer.OrdinalIgnoreCase))
        {
            var profile = all.FirstOrDefault(p => p.Id.Equals(group.Key, StringComparison.OrdinalIgnoreCase));
            var running = profile is not null && !guard.TestCodex(profile.IsDefault, profile.UserDataDir).Idle;
            CodexAppServer? server = null;
            try
            {
                foreach (var item in group)
                {
                    var row = new CodexRelocateRow(item.ProfileId, item.ChatId, Skipped);
                    if (!there) { rows.Add(row with { Reason = "folder-missing" }); continue; }
                    if (profile is null) { rows.Add(row with { Reason = "no-profile" }); continue; }
                    if (running) { rows.Add(row with { Reason = "profile-running" }); continue; }
                    try
                    {
                        if (CodexChats.ThreadRow(profile, item.ChatId, log) is not { } thread) { rows.Add(row with { Reason = "row-gone" }); continue; }
                        if (CodexChats.Text(thread, "archived") is not (null or "0")) { rows.Add(row with { Reason = "is-archived" }); continue; }
                        var current = CodexChats.FromCodexPath(CodexChats.Text(thread, "cwd"));
                        if (current.Length == 0) { rows.Add(row with { Reason = "no-folder" }); continue; }
                        if (SameFolder(current, folder)) { rows.Add(row with { Reason = ChatPipeline.SameFolderReason }); continue; }
                        if (orca?.Invoke(item.ChatId) is { Length: > 0 } held) { rows.Add(row with { Reason = held }); continue; }
                        var rollout = CodexChats.ResolveRollout(CodexChats.Text(thread, "rollout_path"));
                        if (rollout?.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) == true) { rows.Add(row with { Reason = CodexArchive.Compressed }); continue; }
                        if (rollout is not null && StorageGuard.IsLocked(rollout)) { rows.Add(row with { Reason = "file-in-use" }); continue; }
                        if (server is null)
                        {
                            server = start(profile.CodexHome);
                            CodexThreads.Initialize(server, limit);
                        }
                        server.Call("thread/resume", new JsonObject { ["threadId"] = item.ChatId, ["cwd"] = folder, ["excludeTurns"] = true }, limit);
                        // the call is believed only when the row says so
                        var after = FolderOf(profile, item.ChatId);
                        if (after is null || !SameFolder(after, folder))
                        {
                            rows.Add(row with { Status = Failed, Reason = "Codex did not keep the new folder" });
                            continue;
                        }
                        rows.Add(row with { Status = Done, OldFolder = current });
                    }
                    catch (Exception ex) when (ex is CodexException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                    {
                        log?.Invoke($"Relocate of {item.ChatId} failed: {ex.Message}");
                        rows.Add(row with { Status = Failed, Reason = ex.Message });
                        // after a failure the server may be gone or half way through
                        server?.Dispose();
                        server = null;
                    }
                }
            }
            finally { server?.Dispose(); }
        }
        return items.Select(i => rows.First(r => r.ProfileId == i.ProfileId && r.ChatId == i.ChatId)).ToList();
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
