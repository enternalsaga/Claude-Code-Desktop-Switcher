using System.Text.Json;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Import and repair, on temp profiles and a temp .claude only. No app is looked for or closed.</summary>
public sealed class ImportRepairTests : IDisposable, IProfileState
{
    private const string Cli = "11111111-1111-1111-1111-111111111111", Other = "22222222-2222-2222-2222-222222222222";
    private readonly TempFolder tmp = new();
    private bool running;

    public void Dispose() => tmp.Dispose();

    public IdleResult Check(string profilePath) => running ? new IdleResult(false, [1], "running") : new IdleResult(true, [], "");

    public Task<bool> StopAsync(string profilePath, CancellationToken ct = default) => throw new InvalidOperationException("nothing is closed here");

    private string At(string relative) => Path.Combine(tmp.Path, relative);

    private SafeWriter Writer() => new(At("switcher"));

    private ChatProfile Profile(string name)
    {
        var store = Directory.CreateDirectory(At($@"{name}\claude-code-sessions\{name}-account\{name}-org")).FullName;
        return new ChatProfile(name, name, At(name), At($@"{name}\claude-code-sessions"), store);
    }

    private static string Record(string cwd, long activity = 1000) =>
        $$"""{"sessionId":"local_one","cliSessionId":"{{Cli}}","title":"T","cwd":{{JsonSerializer.Serialize(cwd)}},"account":"src-account","org":"src-org","realPath":{{JsonSerializer.Serialize(cwd)}},"turnOpenAt":5,"lastActivityAt":{{activity}}}""";

    private string Bundle(string machine, string cwd, JsonObject cwdRef, string harness = "claude", long activity = 1000, string transcript = "one")
    {
        var source = new JsonObject
        {
            ["harness"] = harness, ["chatId"] = "local_one", ["machineId"] = machine, ["cwd"] = cwdRef, ["lastActivityAt"] = activity,
            ["claude"] = new JsonObject { ["account"] = "src-account", ["org"] = "src-org", ["cliSessionId"] = Cli },
        };
        var path = At($"{Guid.NewGuid():N}.zip");
        HarnessBundle.Create(path, source,
        [
            new("native", "native/local_one.json", Content: Record(cwd, activity)),
            new("native", $"native/{Cli}.jsonl", Content: transcript),
            new("native", $"native/{Cli}/subagents/agent-1.jsonl", Content: "side"),
            new("transcript", "transcript.md", Content: "# x"),
        ]);
        return path;
    }

    private static JsonObject Ref(string? absolute, string? root = null, string? relative = null) =>
        new() { ["absolute"] = absolute, ["root"] = root, ["relative"] = relative };

    private ClaudeImport Import(params (string, string)[] roots) =>
        new(Writer(), this, At("home"), "this-machine", roots.ToDictionary(r => r.Item1, r => r.Item2));

    [Fact]
    public void A_bundle_of_this_machine_is_copied_as_a_move_copies_it()
    {
        var target = Profile("dst");
        var bundle = Bundle("this-machine", @"C:\work\alpha", Ref(@"C:\work\alpha"));

        var got = Import().Import(bundle, target);
        Assert.Equal(new ImportResult("copied"), got);
        var text = File.ReadAllText(Path.Combine(target.Store!, "local_one.json"));
        Assert.Equal(ChatCopy.Text(Record(@"C:\work\alpha"), "src-account", "src-org", "dst-account", "dst-org"), text);
        Assert.DoesNotContain("turnOpenAt", text);
        Assert.Equal("one", File.ReadAllText(At($@"home\projects\C--work-alpha\{Cli}.jsonl")));
        Assert.Equal("side", File.ReadAllText(At($@"home\projects\C--work-alpha\{Cli}\subagents\agent-1.jsonl")));
        Assert.Equal("exists", Import().Import(bundle, target).Status);
    }

    [Fact]
    public void Another_machines_folder_is_mapped_through_the_named_roots()
    {
        var target = Profile("dst");
        var bundle = Bundle("laptop", @"H:\src\proj", Ref(@"H:\src\proj", "Proj", "app"), activity: 1000);

        Assert.Equal(new ImportResult("needs-root", Root: "Proj"), Import(("Else", @"D:\x")).Import(bundle, target));
        Assert.Empty(Directory.GetFiles(target.Store!));
        Assert.False(Directory.Exists(At("home")));

        var here = At("proj");
        var got = Import(("proj", here)).Import(bundle, target);
        Assert.Equal(("copied", Path.Combine(here, "app"), true), (got.Status, got.Cwd, got.CwdMissing));
        var record = JsonNode.Parse(File.ReadAllText(Path.Combine(target.Store!, "local_one.json")))!;
        Assert.Equal(got.Cwd, record["cwd"]!.GetValue<string>());
        Assert.Equal(got.Cwd, record["realPath"]!.GetValue<string>());
        var project = Directory.GetDirectories(At(@"home\projects")).Single();
        Assert.Equal("one", File.ReadAllText(Path.Combine(project, Cli + ".jsonl")));

        // a newer bundle replaces the transcript, an older one changes nothing
        Assert.Equal("updated", Import(("proj", here)).Import(Bundle("laptop", @"H:\src\proj", Ref(null, "Proj", "app"), activity: 5000, transcript: "two"), target).Status);
        Assert.Equal("two", File.ReadAllText(Path.Combine(project, Cli + ".jsonl")));
    }

    [Fact]
    public void A_scratch_folder_moves_under_the_target_store()
    {
        var target = Profile("dst");
        var bundle = Bundle("laptop", @"X:\old\scratch-workspaces\a\o\scratch-ab1", Ref(@"X:\old\scratch-workspaces\a\o\scratch-ab1"));
        var got = Import().Import(bundle, target);
        Assert.Equal(At(@"dst\scratch-workspaces\dst-account\dst-org\scratch-ab1"), got.Cwd);
        Assert.False(got.CwdMissing);
    }

    [Fact]
    public void An_import_that_is_refused_writes_nothing()
    {
        var target = Profile("dst");
        Assert.Equal("Not a Claude bundle: codex", Import().Import(Bundle("this-machine", @"C:\w", Ref(@"C:\w"), "codex"), target).Reason);
        Assert.Equal("failed", Import().Import(Bundle("laptop", "rel", Ref(@"rel\path")), target).Status);
        Assert.Equal("failed", Import().Import(At("none.zip"), target).Status);
        running = true;
        Assert.Equal(new ImportResult("skipped", "profile-running"), Import().Import(Bundle("this-machine", @"C:\w", Ref(@"C:\w")), target));
        Assert.Empty(Directory.GetFiles(target.Store!));
        Assert.False(Directory.Exists(At("home")));
    }

    [Fact]
    public void A_failed_write_takes_the_whole_import_back()
    {
        var target = Profile("dst");
        Directory.CreateDirectory(Path.Combine(target.Store!, "local_one.json"));   // the record cannot be written
        Assert.Equal("failed", Import().Import(Bundle("this-machine", @"C:\w", Ref(@"C:\w")), target).Status);
        Assert.False(Directory.Exists(At("home")));   // the transcript and the folders made for it are gone
    }

    private string Orphan(string id, string cwd, string folder = "p") => tmp.Write($@"home\projects\{folder}\{id}.jsonl",
        JsonSerializer.Serialize(new { type = "user", cwd, timestamp = "2026-12-01T00:00:00Z", message = new { content = "Rebuild me. Please." } }));

    private static MissingChat Missing(string id, string path, string reason = "no-record") =>
        new("claude", "p1", id, path, reason, reason == "no-record", "", "");

    [Fact]
    public void Repair_recreates_the_record_from_a_chat_of_the_same_folder()
    {
        var profile = Profile("p1");
        tmp.Write(@"p1\claude-code-sessions\p1-account\p1-org\local_old.json",
            """{"sessionId":"local_old","cliSessionId":"x","title":"Old","cwd":"C:\\old","gitAnchors":{"a":1},"model":"m"}""");
        var orphan = Orphan(Cli, @"C:\work");
        var listed = Orphan("x", @"C:\work");
        var repair = new ChatRepair(() => [profile], At("home"), Writer(), this);
        MissingChat[] items =
        [
            Missing(Cli, orphan), Missing(Cli, orphan), Missing(Other, At($@"home\projects\p\{Other}.jsonl")),
            Missing(Other, orphan), Missing("x", listed), Missing(Cli, orphan, "archived"),
        ];

        var plan = repair.Plan("p1", items);
        Assert.Equal(["", "already-listed", "transcript-missing", "id-mismatch", "id-mismatch", "archived"], plan.Rows.Select(r => r.Reason));
        Assert.Single(Directory.GetFiles(profile.Store!));

        var done = repair.Apply(plan);
        Assert.Equal(("done", plan.Rows[0].NewChatId), (done.Rows[0].Status, done.Rows[0].NewChatId));
        Assert.All(done.Rows.Skip(1), r => Assert.Equal("skipped", r.Status));
        var record = JsonNode.Parse(File.ReadAllText(Path.Combine(profile.Store!, done.Rows[0].NewChatId + ".json")))!.AsObject();
        Assert.Equal((Cli, "Rebuild me", @"C:\work", "m"), (record["cliSessionId"]!.ToString(), record["title"]!.ToString(), record["cwd"]!.ToString(), record["model"]!.ToString()));
        Assert.False(record.ContainsKey("gitAnchors"));
        // listed now: applying the same plan again writes nothing
        Assert.Equal("already-listed", repair.Apply(plan).Rows[0].Reason);
    }

    [Fact]
    public void Repair_writes_nothing_for_a_running_profile_or_one_without_a_chat_folder()
    {
        var profile = Profile("p1");
        var items = new[] { Missing(Cli, Orphan(Cli, @"C:\work")) };
        var repair = new ChatRepair(() => [profile], At("home"), Writer(), this);

        Assert.Equal("no-account-folder", repair.Plan("p1", items).Refused);
        tmp.Write(@"p1\claude-code-sessions\p1-account\p1-org\local_old.json", """{"sessionId":"local_old","cliSessionId":"x","title":"Old"}""");
        var plan = repair.Plan("p1", items);
        running = true;
        Assert.Equal("profile-running", repair.Apply(plan).Refused);
        Assert.Single(Directory.GetFiles(profile.Store!));
    }

    [Fact]
    public void A_rebuilt_record_matches_PowerShell()
    {
        var golden = JsonDocument.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "ChatWrites", "rebuilt.json"))).RootElement;
        var template = golden.GetProperty("template").GetString()!;
        var session = "44444444-4444-4444-4444-444444444444";
        var d = "" + (char)0x110 + (char)0x1EC1;
        ParityAssert.Golden("ChatWrites", "rebuilt", new
        {
            template,
            dropped = ChatTranscripts.MergedRecord(template, "local_new", session, $"{d} <t>", 1234, $@"D:\{d} 'x'", 77,
                ["gitAnchors", "folderPlace", "shellFolders", "writtenBranches", "workedBranches", "sessionPermissionUpdates", "alwaysAllowedReasons"]),
            same = ChatTranscripts.MergedRecord(template, "local_new", session, "t", 1234, @"C:\old"),
        });
    }
}
