using System.Text.Json;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Core against what ClaudeSwitcher.ps1 gives (tests\Golden\Foundations). The inputs come from the same files.</summary>
public class FoundationsGoldenTests
{
    private static JsonElement Golden(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "Foundations", name + ".json")));
        return doc.RootElement.Clone();
    }

    [Fact]
    public void RecordTextEditsAreByteIdentical()
    {
        var actual = Golden("edits").EnumerateArray().Select(row =>
        {
            var input = row.GetProperty("input").GetString()!;
            var op = row.GetProperty("op").GetString()!;
            var keys = row.GetProperty("keys").EnumerateArray().Select(k => k.GetString()!).ToArray();
            var value = row.GetProperty("value").GetString();
            var result = op == "set" ? JsonText.SetTopLevelString(input, keys[0], value!) : JsonText.RemoveTopLevelKeys(input, keys);
            return new { input, op, keys, value, result };
        }).ToList();
        ParityAssert.Golden("Foundations", "edits", actual);
    }

    [Fact]
    public void ProfilePathsFollowTheStoreRules()
    {
        using var temp = new TempFolder();
        var local = Path.Combine(temp.Path, "Local");
        foreach (var d in new[]
                 {
                     @"ClaudeProfiles\Busy", @"ClaudeProfile-Busy\ChromeNativeHost", @"ClaudeProfile-Moved", @"ClaudeProfiles\Moved",
                     @"ClaudeProfile-Cached\claude-code-sessions", @"Packages\Claude_test\LocalCache\Local\ClaudeProfile-Cached\claude-code-sessions",
                     @"Claude-Data\Claude_test\claude-code-sessions",
                 }) Directory.CreateDirectory(Path.Combine(local, d));
        File.WriteAllText(Path.Combine(local, @"ClaudeProfile-Moved\config.json"), "{}");
        var paths = new ProfilePaths(local, Path.Combine(local, @"Packages\Claude_test\LocalCache\Roaming\Claude"), msix: true);

        var actual = new[] { "Default", "Work", "Busy", "Moved", "Cached" }.Select(id =>
        {
            var path = paths.ProfilePath(id);
            return new { id, path = path.Replace(temp.Path, "~"), sessions = paths.CodeSessionRoot(path, id == "Default").Replace(temp.Path, "~") };
        }).ToList();
        ParityAssert.Golden("Foundations", "paths", actual);
    }

    [Fact]
    public void TheChatListMatchesGetCodeSessions()
    {
        using var temp = new TempFolder();
        var golden = Golden("chats");
        var root = Path.Combine(temp.Path, "claude-code-sessions");
        var start = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var records = golden.GetProperty("records").EnumerateArray()
            .Select(r => new { file = r.GetProperty("file").GetString()!, text = r.GetProperty("text").GetString()!, minutes = r.GetProperty("minutes").GetInt32() }).ToList();
        foreach (var r in records)
        {
            var file = temp.Write(Path.Combine("claude-code-sessions", r.file), r.text);
            File.SetLastWriteTimeUtc(file, start.AddMinutes(r.minutes));
        }

        var chats = CodeSessions.List(root).Select(c => new
        {
            id = c.Id, account = c.Account, org = c.Org, title = c.Title, folder = c.Folder, parent = c.Parent, spawnedFrom = c.SpawnedFrom, activity = c.Activity,
        }).ToList();
        ParityAssert.Golden("Foundations", "chats", new { records, chats });
    }
}
