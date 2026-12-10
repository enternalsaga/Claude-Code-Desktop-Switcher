using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>
/// Storage "Clear" (S18): the chat stays in its app's list and its history is gone, as after /clear. For Claude the history
/// goes to the Recycle Bin and the transcript becomes one placeholder line, because an empty file cannot be resumed (S18-0);
/// the profile records are never touched. A Codex chat has its rollout and its cached history emptied; in a format this does
/// not know, Codex is asked to revert it (thread/revert before its first turn), which keeps the old files and frees no space.
/// An Antigravity conversation has its turns deleted from its own database.
/// </summary>
public sealed partial class StorageClearer(StorageRoots roots, StorageMachine machine, ICodexReset? codex = null)
{
    private readonly StorageRemover remover = new(roots, machine);

    public IReadOnlyList<StorageResult> Clear(IReadOnlyList<StorageSession> sessions, StorageGuardOptions options,
        IProgress<CoreProgress>? progress = null, CancellationToken cancel = default) =>
        StorageArchiver.Each(sessions, "Clearing", progress, cancel, session =>
        {
            if (session.Harness is not ("claude" or "codex" or "antigravity")) return StorageArchiver.Fail(session, $"{session.Harness} sessions cannot be cleared.");
            var safe = StorageGuard.Check(session, options, machine);
            if (!safe.Safe) return StorageArchiver.Skip(session, safe.Reason);
            // the guard leaves a running Codex alone: its app shares one home for every chat
            var open = (options.Running ?? new StorageRunning()).Of("codex");
            if (session.Harness == "codex" && session.Profiles.Where(p => open.Contains(p.Id, StringComparer.OrdinalIgnoreCase)).ToList() is { Count: > 0 } busy)
                return StorageArchiver.Skip(session, $"Close {string.Join(", ", busy.Select(p => p.Name))} first: its app is running.");
            try
            {
                return session.Harness switch
                {
                    "codex" => ClearCodex(session, cancel),
                    "antigravity" => ClearAntigravity(session),
                    _ => ClearClaude(session),
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                return StorageArchiver.Fail(session, ex.Message);
            }
        });

    private StorageResult ClearCodex(StorageSession session, CancellationToken cancel)
    {
        const string unsupported = "clear-not-available: this Codex version cannot reset a chat";
        var profile = session.Profiles.Count > 0 ? session.Profiles[0].Id : "";
        var home = roots.CodexHomes.FirstOrDefault(h => h.Id.Equals(profile, StringComparison.OrdinalIgnoreCase))?.Home
            ?? throw new StorageException($"codex-home-unknown: no CODEX_HOME is known for profile '{profile}'.");

        if (ClearCodexFiles(session, home, cancel) is { } result) return result;
        if (codex is null) return StorageArchiver.Skip(session, unsupported);
        using (var server = codex.Open(home))
        {
            // asked before anything changes, the migration included
            if (!CanRevert(server)) return StorageArchiver.Skip(session, unsupported);
            var thread = server.Call("thread/read", new JsonObject { ["threadId"] = session.Id, ["includeTurns"] = false });
            if (Text(thread?["thread"] as JsonObject, "historyMode") != "legacy") return Revert(server, session, cancel);
        }
        // only a paginated thread can be reverted; Codex converts it while no server holds it
        cancel.ThrowIfCancellationRequested();
        codex.Migrate(home, session.Id);
        using var again = codex.Open(home);
        return Revert(again, session, cancel);
    }

    // a version that knows the method complains about the missing parameters, an older one about the method
    private static bool CanRevert(ICodexResetServer server)
    {
        try { server.Call("thread/revert", []); }
        catch (CodexException ex) { return !ex.Message.Contains("unknown variant", StringComparison.OrdinalIgnoreCase); }
        return true;
    }

    private static StorageResult Revert(ICodexResetServer server, StorageSession session, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        // revert works on a loaded thread only
        server.Call("thread/resume", new JsonObject { ["threadId"] = session.Id });
        var turns = server.Call("thread/turns/list", new JsonObject { ["threadId"] = session.Id, ["limit"] = 1, ["sortDirection"] = "asc" });
        if (turns?["data"] is not JsonArray data) throw new CodexException("codex app-server gave no list of turns.");
        if (data.Count == 0) return StorageArchiver.Skip(session, "already-empty");
        var first = Text(data[0] as JsonObject, "id") ?? throw new CodexException("codex app-server gave a turn without an id.");
        cancel.ThrowIfCancellationRequested();
        server.Call("thread/revert", new JsonObject { ["threadId"] = session.Id, ["beforeTurnId"] = first });
        // the threads row is not touched, so the list keeps showing the title and the first message
        return new StorageResult(session.Key, true, false, "frees no space; the title stays", []) { FreesNoSpace = true };
    }

    private StorageResult ClearClaude(StorageSession session)
    {
        // folders first: if one cannot go, the transcript is still whole
        var history = session.Parts.Where(p => p.Role == "cli-dir").Concat(session.Parts.Where(p => p.Role == "transcript")).ToList();
        foreach (var part in history)
            if (!StorageGuard.PathAllowed(part.Path, [roots.ClaudeProjects]))
                throw new StorageException($"clear-refused: {part.Path} is not inside a known Claude folder.");

        // reading one would make OneDrive download all of it, for one line
        foreach (var part in history.Where(p => p.Role == "transcript"))
            if (File.Exists(part.Path) && DirMeasure.IsCloudPlaceholder(File.GetAttributes(part.Path)))
                return StorageArchiver.Skip(session, "cloud-placeholder: the transcript is only on OneDrive; open it once so it downloads, then clear it.");

        var placeholders = new List<(string Path, string Line)>();
        foreach (var part in history.Where(p => p.Role == "transcript"))
        {
            if (Placeholder(part.Path) is not { } line) return StorageArchiver.Skip(session, "no-cwd-line");
            placeholders.Add((part.Path, line));
        }
        if (placeholders.Count == 0) return StorageArchiver.Skip(session, "no-cwd-line");

        var written = new List<(string Path, string Temp)>();
        try
        {
            foreach (var (path, line) in placeholders)
            {
                var temp = $"{path}.{Guid.NewGuid():N}.tmp";
                written.Add((path, temp));
                File.WriteAllText(temp, line + "\n");
            }
            remover.Recycle(session with { Parts = history }, history.Select(p => p.Path).ToList());
        }
        finally
        {
            // an original that is gone gets its placeholder even when something else failed; one that stayed is left alone
            foreach (var (path, temp) in written)
            {
                if (File.Exists(path)) File.Delete(temp);
                else if (File.Exists(temp)) File.Move(temp, path);
            }
        }
        return new StorageResult(session.Key, true, false, "", []);
    }

    /// <summary>The one line that replaces a transcript, from its first line with a cwd and a session id; null without one.</summary>
    private static string? Placeholder(string transcript)
    {
        foreach (var line in File.ReadLines(transcript))
        {
            JsonObject? source;
            try { source = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { continue; }
            if (source is null || Text(source, "cwd") is null || Text(source, "sessionId") is null) continue;

            var kept = new JsonObject { ["parentUuid"] = null, ["isSidechain"] = false, ["uuid"] = Guid.NewGuid().ToString() };
            foreach (var name in new[] { "timestamp", "userType", "entrypoint", "cwd", "sessionId", "version", "gitBranch" })
                if (source[name] is { } value) kept[name] = value.DeepClone();
            kept["type"] = "system";
            kept["subtype"] = "informational";
            kept["content"] = "History cleared";
            kept["level"] = "info";
            kept["isMeta"] = false;
            return kept.ToJsonString();
        }
        return null;
    }

    // a database is held by whoever holds it or one of its sidecars
    private bool Busy(string database) => new[] { database, database + "-wal", database + "-shm" }.Any(machine.Locked);

    private static string? Text(JsonObject? o, string name) =>
        o?[name] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
}
