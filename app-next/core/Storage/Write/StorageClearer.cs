using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>
/// Storage "Clear" (S18): the chat stays in its app's list and its history goes to the Recycle Bin, as after /clear. Claude
/// only: the transcript becomes one placeholder line, because an empty file cannot be resumed (S18-0). The profile records
/// are never touched.
/// </summary>
public sealed class StorageClearer(StorageRoots roots, StorageMachine machine)
{
    private readonly StorageRemover remover = new(roots, machine);

    public IReadOnlyList<StorageResult> Clear(IReadOnlyList<StorageSession> sessions, StorageGuardOptions options,
        IProgress<CoreProgress>? progress = null, CancellationToken cancel = default) =>
        StorageArchiver.Each(sessions, "Clearing", progress, cancel, session =>
        {
            if (session.Harness == "codex") return StorageArchiver.Skip(session, "clear-not-available: Codex is not supported yet");
            if (session.Harness == "antigravity") return StorageArchiver.Skip(session, "clear-not-available: Antigravity is not supported");
            if (session.Harness != "claude") return StorageArchiver.Fail(session, $"{session.Harness} sessions cannot be cleared.");
            var safe = StorageGuard.Check(session, options, machine);
            if (!safe.Safe) return StorageArchiver.Skip(session, safe.Reason);
            try { return ClearClaude(session); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                return StorageArchiver.Fail(session, ex.Message);
            }
        });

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

    private static string? Text(JsonObject o, string name) =>
        o[name] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
}
