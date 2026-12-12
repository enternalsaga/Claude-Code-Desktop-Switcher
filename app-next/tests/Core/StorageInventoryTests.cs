using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The cases of tests\Storage.Scan, Storage.Inventory and Storage.CliProcess, on a temp tree.</summary>
public sealed class StorageInventoryTests : IDisposable
{
    private static readonly DateTime Old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly TempFolder tmp = new();

    public void Dispose() => tmp.Dispose();

    private string At(string relative) => Path.Combine(tmp.Path, relative);

    private static JsonNode Golden(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "Storage", name + ".json")))!;

    private StorageRoots Tree()
    {
        var tree = Golden("tree");
        foreach (var (relative, text) in tree["files"]!.AsObject()) tmp.Write(relative, text!.ToString());
        CodexFixture.Execute(At(@"codex\state_5.sqlite"), (string)tree["codexSql"]!);
        CodexFixture.Execute(At(@"agy\conversation_summaries.db"), (string)tree["agySql"]!);
        foreach (var file in Directory.EnumerateFiles(tmp.Path, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(file, Old);
        return new StorageRoots(At(@"claude\projects"),
            [new("Default", "Default", At(@"p1\claude-code-sessions"), true, At("p1")), new("Work", "Work", At(@"p2\claude-code-sessions"), false, At("p2"))],
            [new("Default", "Default", At("codex"))], [new("app", "Antigravity", At("agy"))]);
    }

    [Fact]
    public void The_inventory_and_the_statistics_match_PowerShell()
    {
        var inventory = StorageInventory.Get(Tree());
        var stats = StorageStats.From(inventory);
        string[] Flags(StorageFlags f) => new (string Name, bool Set)[]
        {
            ("DbUnreadable", f.DbUnreadable), ("NoRow", f.NoRow), ("CodexArchived", f.CodexArchived), ("Trimmable", f.Trimmable),
            ("HasZst", f.HasZst), ("Subagent", f.Subagent),
        }.Where(x => x.Set).Select(x => x.Name).ToArray();

        Assert.Empty(inventory.Warnings);
        ParityAssert.Golden("Storage", "inventory", new
        {
            sessions = inventory.Sessions.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase).Select(s => new
            {
                key = s.Key, title = s.Title, cwd = s.Cwd, lastActivity = s.LastActivity, created = s.Created, bytes = s.Bytes,
                profiles = string.Join(",", s.Profiles.Select(p => p.Id).Order(StringComparer.OrdinalIgnoreCase)),
                parts = string.Join(" ", s.Parts.Select(p => $"{p.Role}:{p.Kind}:{p.Bytes}:{p.Files}").Order(StringComparer.OrdinalIgnoreCase)),
                flags = string.Join(",", Flags(s.Is)),
            }),
            profiles = stats.ByProfile.Select(p => $"{p.Harness}/{p.Id} {p.Sessions} {p.SessionBytes} {p.SharedBytes}"),
            cliOnly = new { sessions = stats.CliOnly.Sessions, bytes = stats.CliOnly.Bytes },
        });
    }

    [Fact]
    public void A_second_scan_opens_nothing_and_the_cache_survives_on_disk()
    {
        var roots = Tree();
        var cache = new ScanCache();
        var first = StorageInventory.Get(roots, cache);
        var reads = cache.Reads;
        StorageInventory.Get(roots, cache);
        Assert.Equal(reads, cache.Reads);

        var file = At(@"cache\storage-cache.json");
        cache.Save(file);
        var loaded = ScanCache.Load(file);
        var again = StorageInventory.Get(roots, loaded);
        Assert.Equal(0, loaded.Reads);
        Assert.Equal(first.Sessions.Select(s => s.Key + s.Title + s.Bytes), again.Sessions.Select(s => s.Key + s.Title + s.Bytes));

        var gone = At(@"p2\claude-code-sessions\acct2\org2\local_y1.json");
        File.Delete(gone);
        StorageInventory.Get(roots, cache);
        Assert.False(cache.Contains(gone));
        Assert.Equal(0, ScanCache.Load(tmp.Write("bad.json", "{ nope")).Reads);
    }

    [Fact]
    public void What_cannot_be_read_is_flagged_and_not_kept()
    {
        var roots = Tree();
        var local = At(@"p1\claude-code-sessions\acct1\org1\local_x1.json");
        File.WriteAllText(local, "{\"title\":\"a\",\"Title\":\"b\"}");
        File.WriteAllText(At(@"codex\state_5.sqlite"), string.Concat(Enumerable.Repeat("this is not a database ", 20)));
        var cache = new ScanCache();

        var inventory = StorageInventory.Get(roots, cache);

        Assert.Equal(2, inventory.Warnings.Count);
        Assert.False(cache.Contains(local));
        Assert.All(inventory.Sessions.Where(s => s.Harness == "codex"), s => Assert.True(s.Is.DbUnreadable));
        Assert.All(inventory.Sessions.Where(s => s.Harness == "claude" && s.Profiles.Count == 0), s => Assert.True(s.Is.DbUnreadable));

        var transcript = Directory.GetFiles(At(@"claude\projects\C--a"), "*.jsonl")[0];
        File.SetLastWriteTimeUtc(transcript, Old.AddDays(1));
        using var locked = new FileStream(transcript, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var held = StorageInventory.Get(roots, cache);
        Assert.Contains(held.Warnings, w => w.Contains(transcript));
        Assert.True(held.Sessions.Single(s => s.Parts.Any(p => p.Path == transcript)).Is.DbUnreadable);
    }

    [Fact]
    public void Links_are_not_followed_and_missing_roots_are_empty()
    {
        var roots = Tree();
        tmp.Write(@"elsewhere\aaaaaaaa-0000-4000-8000-0000000000ff.jsonl", "{}\n");
        Junction.Create(At(@"claude\projects\C--linked"), At("elsewhere"));
        try { Assert.DoesNotContain(StorageInventory.Get(roots).Sessions, s => s.Key.EndsWith("ff")); }
        finally { Directory.Delete(At(@"claude\projects\C--linked")); }

        var none = new StorageRoots(At(@"no\projects"), [new("X", "X", At(@"no\sessions"), false, At(@"no\data"))], [new("c", "c", At("no"))], [new("a", "a", At("no"))]);
        var empty = StorageInventory.Get(none);
        Assert.Empty(empty.Sessions);
        Assert.Equal(3, empty.Profiles.Count);
        Assert.True(StorageInventory.Get(roots, ct: new CancellationToken(true)).Cancelled);
    }

    [Fact]
    public void A_scanned_session_is_recent_or_idle_to_the_guard()
    {
        var session = StorageInventory.Get(Tree()).Sessions.First(s => s.Harness == "codex");
        var machine = new StorageMachine(_ => false, _ => null, _ => { });
        Assert.Equal("idle", StorageGuard.Check(session, new StorageGuardOptions(), machine).State);
        File.SetLastWriteTimeUtc(session.Parts[0].Path, DateTime.UtcNow);
        Assert.Equal("recent", StorageGuard.Check(session, new StorageGuardOptions(), machine).State);
    }

    [Fact]
    public void Placeholders_are_not_opened_and_keys_stay_valid()
    {
        var file = tmp.Write("cloud.jsonl", "{\"cwd\":\"C:\\\\x\"}\n");
        File.SetAttributes(file, FileAttributes.Offline);
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(new StorageTranscriptMeta(), StorageMetaReader.Transcript(file));

        Assert.Equal(StorageInventory.ProfileTag("Default"), StorageInventory.ProfileTag("DEFAULT"));
        var key = StorageInventory.Key("claude", "x y/" + new string('z', 200));
        Assert.Matches(@"\Aclaude:[A-Za-z0-9_.-]{128}\z", key);
    }

    [Fact]
    public void A_long_line_widens_the_window()
    {
        var file = tmp.Write("big.jsonl", "{\"type\":\"user\",\"cwd\":\"C:\\\\first\",\"timestamp\":\"2026-11-10T08:00:00Z\",\"message\":{\"content\":\"" +
            new string('y', 200_000) + "\"}}\n{\"filler\":\"" + new string('f', 100_000) + "\"}\n{\"timestamp\":\"2026-11-12T10:00:00Z\",\"x\":\"" +
            new string('z', 200_000) + "\"}\n");
        var meta = StorageMetaReader.Transcript(file);
        Assert.Equal(@"C:\first", meta.Cwd);
        Assert.Equal(StorageMetaReader.Milliseconds("2026-11-12T10:00:00Z"), meta.Last);
    }

    private sealed class Processes(params (string Name, ProcessInfo Info)[] all) : IProcessSource
    {
        public IReadOnlyList<ProcessInfo> Find(string? exeName) => all.Where(p => p.Name.Equals(exeName, StringComparison.OrdinalIgnoreCase)).Select(p => p.Info).ToList();
    }

    [Fact]
    public void Only_command_line_Claude_processes_give_folders()
    {
        var processes = new Processes(
            ("claude.exe", new(10, 1, "claude --resume", @"C:\u\claude.exe")),
            ("node.exe", new(11, 1, @"node C:\npm\@anthropic-ai\claude-code\cli.js", @"C:\n\node.exe")),
            ("claude.exe", new(12, 1, "claude.exe --user-data-dir=X", @"C:\desk\claude.exe")),
            ("node.exe", new(13, 1, "node server.js", @"C:\n\node.exe")),
            ("claude.exe", new(14, 1, "claude.exe --type=renderer", null)));
        var desktop = new Regex(@"^C:\\desk\\", RegexOptions.IgnoreCase);

        Assert.Equal([@"D:\a", @"E:\b"], ClaudeCliFolders.Find(processes, desktop, id => id == 10 ? @"D:\a\" : @"E:\b"));
        Assert.Equal([@"D:\a", "*"], ClaudeCliFolders.Find(processes, desktop, id => id == 10 ? @"D:\a" : throw new InvalidOperationException()));
        Assert.Equal(Environment.CurrentDirectory.TrimEnd('\\'), ClaudeCliFolders.Read(Environment.ProcessId).TrimEnd('\\'), ignoreCase: true);
    }

    [Theory]
    // our own MCP server, matched through the name of the repository (UI-49)
    [InlineData(@"node H:\AI_Software\Claude-Code-Desktop-Switcher\mcp\harness-transcripts\server.mjs", false)]
    [InlineData(@"node D:\work\claude-code-desktop\server.js", false)]
    [InlineData(@"node D:\work\claude-code\server.js", false)]
    [InlineData(@"node C:\npm\node_modules\@anthropic-ai\claude-code-desktop\cli.js", false)]
    // npm global, as the claude.cmd shim starts it
    [InlineData(@"""C:\Program Files\nodejs\node.exe""  ""C:\Users\u\AppData\Roaming\npm\node_modules\@anthropic-ai\claude-code\cli.js""", true)]
    [InlineData("node C:/Users/u/AppData/Roaming/npm/node_modules/@anthropic-ai/claude-code/cli.js", true)]
    // npx cache
    [InlineData(@"node C:\Users\u\AppData\Local\npm-cache\_npx\0a1b2c\node_modules\.bin\\..\@Anthropic-AI\Claude-Code\cli.js", true)]
    [InlineData("node C:/Users/u/AppData/Local/npm-cache/_npx/0a1b2c/node_modules/@anthropic-ai/claude-code/cli.js", true)]
    // the wrapper that the current package ships beside its native binary
    [InlineData(@"node C:\npm\node_modules\@anthropic-ai\claude-code\cli-wrapper.cjs --resume", true)]
    public void A_node_process_is_a_CLI_only_when_it_runs_the_Claude_Code_package(string line, bool cli)
    {
        var processes = new Processes(("node.exe", new(11, 1, line, @"C:\n\node.exe")));

        Assert.Equal(cli ? [@"D:\a"] : [], ClaudeCliFolders.Find(processes, new Regex("^x:"), _ => @"D:\a"));
    }
}
