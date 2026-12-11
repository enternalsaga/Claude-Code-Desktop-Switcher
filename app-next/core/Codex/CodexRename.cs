using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>
/// Renames Codex chats through Codex's own app-server (thread/name/set), which writes state_5.sqlite and
/// session_index.jsonl itself: nothing here opens either for writing. No sign-in is needed and no model is called.
/// </summary>
public sealed class CodexRename(Func<IReadOnlyList<CodexProfile>> profiles, ProfileGuard guard, Func<string, CodexAppServer> start,
    Action<string>? log = null, TimeSpan? timeout = null)
{
    private const string Done = "done", Skipped = "skipped", Failed = "failed";

    /// <summary>Row by row: what fails or times out fails alone, and the next one gets a new server.</summary>
    public IReadOnlyList<RenameResult> Apply(IReadOnlyList<RenameItem> items)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(30);
        var rows = new List<RenameResult>();
        var all = profiles();
        foreach (var group in items.GroupBy(i => i.ProfileId, StringComparer.OrdinalIgnoreCase))
        {
            var profile = all.FirstOrDefault(p => p.Id.Equals(group.Key, StringComparison.OrdinalIgnoreCase));
            var idle = profile is null ? null : guard.TestCodex(profile.IsDefault, profile.UserDataDir);
            var running = idle is { Idle: false };
            CodexAppServer? server = null;
            try
            {
                foreach (var item in group)
                {
                    var row = new RenameResult(item.ProfileId, item.ChatId, Skipped);
                    var title = ChatTitle.OneLine(item.Title);
                    if (title.Length == 0) { rows.Add(row with { Reason = "empty" }); continue; }
                    if (profile is null) { rows.Add(row with { Reason = "no-profile" }); continue; }
                    if (running)
                    {
                        rows.Add(row with { Reason = "profile-running", WaitFor = idle!.Reason == "running" ? [profile.Id] : null });
                        continue;
                    }
                    try
                    {
                        if (CodexChats.ThreadRow(profile, item.ChatId, log) is not { } thread) { rows.Add(row with { Reason = "row-gone" }); continue; }
                        if ((CodexChats.Text(thread, "name") is { Length: > 0 } name ? name : CodexChats.Text(thread, "title")) == title)
                        {
                            rows.Add(row with { Reason = "unchanged" });
                            continue;
                        }
                        // a command-line Codex writing the thread holds its rollout
                        if (CodexChats.ResolveRollout(CodexChats.Text(thread, "rollout_path")) is { } rollout && StorageGuard.IsLocked(rollout))
                        {
                            rows.Add(row with { Reason = "file-in-use" });
                            continue;
                        }
                        if (server is null)
                        {
                            server = start(profile.CodexHome);
                            CodexThreads.Initialize(server, limit);
                        }
                        server.Call("thread/name/set", new JsonObject { ["threadId"] = item.ChatId, ["name"] = title }, limit);
                        rows.Add(row with { Status = Done });
                    }
                    catch (Exception ex) when (ex is CodexException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                    {
                        log?.Invoke($"Rename of {item.ChatId} failed: {ex.Message}");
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
