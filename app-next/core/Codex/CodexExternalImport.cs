using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>Status: imported, exists, not-detected or skipped.</summary>
public sealed record CodexExternalImportResult(string Status, string? ThreadId = null);

/// <summary>
/// One Claude Code session into a Codex home through Codex's own importer (src\Harness.Codex.ExternalImport.ps1). Only that
/// session is sent, never other item types. A failure of Codex throws <see cref="CodexException"/>.
/// </summary>
public sealed class CodexExternalImport(Func<string, CodexAppServer> start, string claudeHome, TimeSpan? completionTimeout = null)
{
    private static readonly TimeSpan Request = TimeSpan.FromSeconds(60), Detect = TimeSpan.FromSeconds(120);

    public CodexExternalImportResult FromBundle(string bundlePath, CodexProfile profile, IReadOnlyDictionary<string, string> roots)
    {
        var work = Path.Combine(Path.GetTempPath(), $"codex-ext-{Guid.NewGuid():N}");
        try
        {
            var source = HarnessBundle.Read(bundlePath, work).Source;
            if (source["harness"]?.ToString() != "claude") throw new CodexException($"Not a Claude bundle: {source["harness"]}");
            var cli = source["claude"]?["cliSessionId"]?.ToString() ?? "";
            if (!Regex.IsMatch(cli, CodexImport.Uuid)) return new("not-detected");
            var cwd = source["cwd"] as JsonObject;
            var folder = CwdRefs.Resolve(new CwdRef(cwd?["absolute"]?.ToString(), cwd?["root"]?.ToString(), cwd?["relative"]?.ToString()), roots);
            var jsonl = Path.Combine(ClaudeImport.ProjectFolder(claudeHome, folder ?? "", cli), cli + ".jsonl");
            var age = double.TryParse(source["lastActivityAt"]?.ToString(), out var at) && at > 0
                ? Age((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - at) / 86_400_000) : 30;
            return File.Exists(jsonl) ? Import(jsonl, age, profile) : new("not-detected");
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public CodexExternalImportResult FromSource(string jsonl, CodexProfile profile) => File.Exists(jsonl)
        ? Import(jsonl, Age((DateTime.UtcNow - File.GetLastWriteTimeUtc(jsonl)).TotalDays), profile)
        : new("not-detected");

    // Codex only looks at sessions younger than this
    private static int Age(double days) => Math.Max(30, (int)Math.Ceiling(days) + 2);

    private CodexExternalImportResult Import(string jsonl, int ageDays, CodexProfile profile)
    {
        if (ImportedBefore(profile.CodexHome, jsonl) is { } thread) return new("exists", thread);

        using var server = start(profile.CodexHome);
        CodexThreads.Initialize(server, Request);
        var detected = server.Call("externalAgentConfig/detect",
            new JsonObject { ["includeHome"] = true, ["maxSessions"] = 5000, ["maxSessionAgeDays"] = ageDays }, Detect);
        if (Select(detected, jsonl) is not { } session) return new("not-detected");
        var item = new JsonObject
        {
            ["itemType"] = "SESSIONS", ["description"] = "Claude Code session", ["cwd"] = null,
            ["details"] = new JsonObject { ["sessions"] = new JsonArray(session.DeepClone()) },
        };
        server.Call("externalAgentConfig/import", new JsonObject { ["migrationItems"] = new JsonArray(item) }, Request);
        var done = server.Wait("externalAgentConfig/import/completed", completionTimeout ?? TimeSpan.FromSeconds(120))
            ?? throw new CodexException("Codex did not finish the import in time.");
        foreach (var result in Items(done["params"]?["itemTypeResults"]).OfType<JsonObject>())
        {
            if (Items(result["successes"]).FirstOrDefault() is { } ok) return new("imported", ok["target"]?.ToString());
            if (Items(result["failures"]).FirstOrDefault() is not { } fail) continue;
            if (fail["subErrorType"]?.ToString() == "session_not_detected") return new("not-detected");
            throw new CodexException($"Codex import failed: {fail["message"]}");
        }
        return new("skipped");
    }

    private static IEnumerable<JsonNode?> Items(JsonNode? node) => node as JsonArray ?? [];

    private static string Normal(string? path) => CodexChats.FromCodexPath(path).Replace('/', '\\').ToLowerInvariant();

    /// <summary>The session of a detect result with that path (case, slashes and the \\?\ prefix ignored), or null.</summary>
    public static JsonNode? Select(JsonNode? detected, string path) => Items(detected?["items"])
        .Where(i => i?["itemType"]?.ToString() == "SESSIONS")
        .SelectMany(i => Items(i?["details"]?["sessions"]))
        .FirstOrDefault(s => Normal(s?["path"]?.ToString()) == Normal(path));

    // the record Codex keeps for a source file it already imported
    private static string? ImportedBefore(string codexHome, string jsonl)
    {
        var records = Path.Combine(codexHome, "external_agent_session_imports.json");
        if (!File.Exists(records)) return null;
        using var stream = new FileStream(jsonl, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var sha = Convert.ToHexStringLower(SHA256.HashData(stream));
        try
        {
            return Items(JsonNode.Parse(File.ReadAllText(records))?["records"])
                .FirstOrDefault(r => sha.Equals(r?["content_sha256"]?.ToString(), StringComparison.OrdinalIgnoreCase) &&
                                     Normal(r?["source_path"]?.ToString()) == Normal(jsonl))?["imported_thread_id"]?.ToString();
        }
        catch (JsonException ex) { throw new CodexException($"Codex's import records cannot be read: {ex.Message}"); }
    }
}
