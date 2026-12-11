using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>Action "clear" of storage.plan and storage.apply. Temp homes; the recycle bin and codex.exe are doubles.</summary>
public sealed class StorageClearEndpointsTests : IDisposable
{
    private const string Id = "11111111-2222-3333-4444-555555555555";
    private const string Claude = "claude:" + Id;
    private static readonly string Codex = StorageInventory.Key("codex", Id, "fx"), Agy = StorageInventory.Key("antigravity", Id, "ag");
    private static readonly string[] None = [];
    private readonly TempFolder temp = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;
    private readonly List<string> recycled = [];
    private readonly FakeReset reset = new();
    private StorageRunning running = new();
    private bool oldRunning;
    private readonly DateTimeOffset now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly HeldScan held = new();
    // off: the actions go on with what is held, as the page does between two scans
    private bool rescan = true;

    private StorageRoots Roots() => StorageInventory.Roots(Path.Combine(temp.Path, "claude"), [],
        [new CodexProfile("fx", "Fixture", false, Path.Combine(temp.Path, "codex"), null, null)],
        [new StorageHome("ag", "Agy", Path.Combine(temp.Path, "agy"))])
        with { ClaudeProfiles = [new("Work", "Work", Path.Combine(temp.Path, "profile"), false)] };

    public StorageClearEndpointsTests()
    {
        calls = new Dispatcher(new WriteGate(() => oldRunning), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        var settings = new SettingsStore(Path.Combine(temp.Path, "settings.json"));
        StorageWriteEndpoints.Register(calls, () => new StorageWriteContext(
            Roots,
            Path.Combine(temp.Path, "switcher", "storage-cache.json"), Path.Combine(temp.Path, "switcher", "work"), settings,
            () => new StorageMachine(_ => false, _ => new StorageVolume(DriveType.Fixed, false, 0, 100_000),
                path => { recycled.Add(path); File.Delete(path); }, Clock: () => now),
            () => running,
            () => ArchiveTargetSetting.Get(settings) is { } t ? new StorageStore(new LocalArchiveStore(t.Path, "this", () => now), "this", t.Kind) : null,
            () => [], () => false, () => ["claude"],
            (_, _, _, _) => "", _ => new Dictionary<string, string>(), _ => { }) { CodexReset = () => reset, Held = held });
    }

    public void Dispose() => temp.Dispose();

    private string Old(string relative, string content)
    {
        var path = temp.Write(relative, content);
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        return path;
    }

    private string ClaudeChat() => Old($@"claude\projects\D--p\{Id}.jsonl",
        $$$"""{"type":"user","cwd":"D:\\work\\proj","sessionId":"{{{Id}}}","timestamp":"2026-12-01T00:00:00Z","message":{"role":"user","content":"keep me safe"}}""" + "\n");

    // no state_5.sqlite: not the files Clear edits itself, so Codex is asked to revert the chat
    private string CodexChat() => Old($@"codex\sessions\2026\12\01\rollout-2026-12-01T00-00-00-{Id}.jsonl",
        $$$"""{"type":"session_meta","payload":{"id":"{{{Id}}}","cwd":"D:\\work\\proj"}}""" + "\n");

    // the files Clear edits itself: the databases as codex 0.174 makes them, plus what the scan reads from them
    private void CodexChatClearEditsItself()
    {
        var rollout = Old($@"codex\sessions\2026\12\01\rollout-2026-12-01T00-00-00-{Id}.jsonl",
            $$$"""{"type":"session_meta","payload":{"id":"{{{Id}}}","cwd":"D:\\work\\proj"}}""" + "\n" +
            """{"type":"event_msg","payload":{"type":"user_message","message":"hello"}}""" + "\n");
        var home = Path.Combine(temp.Path, "codex");
        CodexFixture.Execute(Path.Combine(home, "state_5.sqlite"), StorageClearerCodexFilesTests.State + ";" +
            string.Concat("cwd,name,archived,created_at,updated_at,updated_at_ms,source".Split(',').Select(c => $"alter table threads add column {c};")) +
            $"insert into threads (id, rollout_path, title, history_mode) values ('{Id}', '{rollout}', 'hello', 'legacy')");
        CodexFixture.Execute(Path.Combine(home, "thread_history_1.sqlite"), StorageClearerCodexFilesTests.History);
    }

    private async Task<JsonElement> Job(string method, object parameters)
    {
        if (rescan) held.Keep(StorageInventory.Get(Roots()));
        var reply = JsonDocument.Parse((await calls.DispatchAsync(JsonSerializer.Serialize(new { id = 1, method, @params = parameters })))!).RootElement;
        Assert.True(reply.GetProperty("ok").GetBoolean(), reply.ToString());
        while (posted.TryTake(out var message, TimeSpan.FromSeconds(30)))
            if (message.GetProperty("event").GetString() == "job.done")
            {
                var data = message.GetProperty("data");
                Assert.True(data.GetProperty("ok").GetBoolean(), data.ToString());
                return data.GetProperty("result");
            }
        throw new TimeoutException("no job.done");
    }

    [Theory]
    [InlineData("clear")]
    [InlineData("trim")]
    [InlineData("summarize")]
    public async Task AnActionOnTheCurrentTranscriptSaysTheEarlierOnesStay(string action)
    {
        const string earlier = "22222222-2222-3333-4444-555555555555";
        ClaudeChat();
        Old($@"claude\projects\D--p\{earlier}.jsonl",
            """{"type":"user","cwd":"D:\\work\\proj","timestamp":"2026-11-01T00:00:00Z","message":{"role":"user","content":"earlier"}}""" + "\n");
        Old(@"profile\acc\org\local_1.json", $$"""{"cliSessionId":"{{Id}}","priorCliSessionIds":["{{earlier}}"]}""");

        var plan = await Job("storage.plan", new { action, keys = new[] { Claude }, include = None });

        Assert.Contains("1 chat has earlier transcripts from being resumed: they are left as they are.", Text(plan, "text"));
    }

    [Fact]
    public async Task AChatClearedIsDeletedNextWithoutANewScan()
    {
        var transcript = ClaudeChat();
        Assert.Equal("done", (await Apply(Claude)).Status);
        rescan = false;

        var result = await Job("storage.apply", new { action = "delete", keys = new[] { Claude }, include = new[] { Claude } });

        Assert.True("done" == result.GetProperty("results")[0].GetProperty("status").GetString(), result.ToString());
        Assert.False(File.Exists(transcript));
    }

    private Task<JsonElement> Plan(params string[] keys) => Job("storage.plan", new { action = "clear", keys, include = None });

    private async Task<(string Status, string Reason)> Apply(string key, params string[] include)
    {
        var result = Assert.Single((await Job("storage.apply", new { action = "clear", keys = new[] { key }, include })).GetProperty("results").EnumerateArray());
        return (result.GetProperty("status").GetString()!, result.GetProperty("reason").GetString()!);
    }

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    [Fact]
    public async Task ThePlanSaysWhatEachChatFreesAndWritesNothing()
    {
        var transcript = ClaudeChat();
        var before = File.ReadAllText(transcript);
        CodexChat();

        var plan = await Plan(Claude, Codex);

        var notes = plan.GetProperty("rows").EnumerateArray().ToDictionary(r => Text(r, "key"), r => Text(r, "note"));
        Assert.Equal($"{new FileInfo(transcript).Length} B", notes[Claude]);
        Assert.Equal("frees no space", notes[Codex]);
        Assert.Equal("Clear chats", Text(plan, "title"));
        Assert.Equal("Clear", Text(plan, "ok"));
        Assert.StartsWith("Clear 2 chats: their history goes to the Recycle Bin; the chats stay in the list, empty. Frees " + notes[Claude] + ".",
            Text(plan, "text"));
        Assert.Contains("1 of them frees no space", Text(plan, "text"));
        Assert.False(plan.GetProperty("needsTarget").GetBoolean());
        Assert.Equal(before, File.ReadAllText(transcript));
        Assert.Empty(recycled);
        Assert.Empty(reset.Calls);
    }

    [Fact]
    public async Task TheConfirmationSaysWhatCannotBeUndoneAndWhatEachAppNeeds()
    {
        ClaudeChat();
        var claude = Text(await Plan(Claude), "text");
        var codex = CodexChat();
        var both = Text(await Plan(Claude, Codex), "text");

        Assert.Contains("No archive is made: it cannot be undone from the Archived view, only from the Recycle Bin.", claude);
        Assert.Contains("Close any Claude Code terminal", claude);
        Assert.DoesNotContain("Codex", claude);
        // Codex reverts this one and keeps its cache
        Assert.DoesNotContain("cached copy", both);
        Assert.True(File.Exists(codex));
    }

    [Fact]
    public async Task TheConfirmationSaysCodexCachedHistoryIsDeletedForGood()
    {
        CodexChatClearEditsItself();

        var plan = await Plan(Codex);

        Assert.Equal(1, plan.GetProperty("rows").GetArrayLength());
        Assert.NotEqual("frees no space", Text(plan.GetProperty("rows")[0], "note"));
        Assert.Contains("Codex's cached copy of their history is deleted for good.", Text(plan, "text"));
    }

    [Fact]
    public async Task AChatOnlyTheCacheStillHasIsSaidToBeGoneForGood()
    {
        CodexChatClearEditsItself();
        var home = Path.Combine(temp.Path, "codex");
        foreach (var rollout in Directory.GetFiles(Path.Combine(home, "sessions"), "*.jsonl", SearchOption.AllDirectories)) File.Delete(rollout);
        CodexFixture.Execute(Path.Combine(home, "thread_history_1.sqlite"), $"insert into thread_items (thread_id) values ('{Id}')");

        var plan = await Plan(Codex);

        Assert.Equal("frees no space", Text(Assert.Single(plan.GetProperty("rows").EnumerateArray()), "note"));
        var text = Text(plan, "text");
        Assert.Contains("1 of them exists only in Codex's cache: their history is deleted for good, nothing goes to the Recycle Bin.", text);
        Assert.DoesNotContain("Codex resets such a chat itself", text);
        Assert.DoesNotContain("cached copy", text);
        Assert.Equal(("done", "only Codex's cached copy existed; it is removed"), await Apply(Codex));
    }

    [Fact]
    public async Task DeletingAChatOnlyTheCacheHasSaysItIsForGoodWhileCodexRuns()
    {
        CodexChatClearEditsItself();
        var home = Path.Combine(temp.Path, "codex");
        foreach (var rollout in Directory.GetFiles(Path.Combine(home, "sessions"), "*.jsonl", SearchOption.AllDirectories)) File.Delete(rollout);
        running = new(Codex: ["fx"]);

        var plan = await Job("storage.plan", new { action = "delete", keys = new[] { Codex }, include = None });
        var result = await Job("storage.apply", new { action = "delete", keys = new[] { Codex }, include = None });

        Assert.Equal(1, plan.GetProperty("rows").GetArrayLength());
        Assert.Contains("1 of them exists only in Codex's cache: they are deleted for good and do not go to the Recycle Bin.", Text(plan, "text"));
        Assert.Equal("done", Text(result.GetProperty("results")[0], "status"));
        Assert.Empty(recycled);
    }

    [Fact]
    public async Task AChatOnlyTheCacheHasIsNeverArchived()
    {
        CodexChatClearEditsItself();
        var home = Path.Combine(temp.Path, "codex");
        foreach (var rollout in Directory.GetFiles(Path.Combine(home, "sessions"), "*.jsonl", SearchOption.AllDirectories)) File.Delete(rollout);
        var archive = Directory.CreateDirectory(Path.Combine(temp.Path, "archive")).FullName;
        ArchiveTargetSetting.Set(new SettingsStore(Path.Combine(temp.Path, "settings.json")), "local", archive);
        const string refused = "Only Codex's cache holds this chat; it cannot be archived. Use Clear or Delete.";

        foreach (var action in new[] { "archive", "trim", "summarize" })
        {
            var plan = await Job("storage.plan", new { action, keys = new[] { Codex }, include = None });
            var result = (await Job("storage.apply", new { action, keys = new[] { Codex }, include = None })).GetProperty("results")[0];

            Assert.Equal(0, plan.GetProperty("rows").GetArrayLength());
            Assert.Equal(refused, Text(plan.GetProperty("blocked")[0], "reason"));
            Assert.Equal(("skipped", refused), (Text(result, "status"), Text(result, "reason")));
        }

        Assert.Empty(Directory.GetFileSystemEntries(archive));
        Assert.Empty(recycled);
        Assert.Empty(reset.Calls);
        // the row is still there to be cleared
        Assert.Equal(1, (await Plan(Codex)).GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task AChatWhoseDatabaseCannotBeReadIsRefusedInThePlan()
    {
        CodexChat();
        temp.Write(@"codex\state_5.sqlite", "not a database");

        var plan = await Plan(Codex);

        Assert.Equal(0, plan.GetProperty("rows").GetArrayLength());
        Assert.Contains("could not be read", Text(plan.GetProperty("blocked")[0], "reason"));
    }

    [Fact]
    public async Task ClearIsRefusedWhileTheOldSwitcherRuns()
    {
        var transcript = ClaudeChat();
        var before = File.ReadAllText(transcript);
        oldRunning = true;

        var reply = JsonDocument.Parse((await calls.DispatchAsync(JsonSerializer.Serialize(
            new { id = 1, method = "storage.apply", @params = new { action = "clear", keys = new[] { Claude }, include = None } })))!).RootElement;

        Assert.Equal("old-switcher-running", reply.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(before, File.ReadAllText(transcript));
        Assert.Empty(recycled);
    }

    [Fact]
    public async Task ApplyEmptiesTheClaudeChatAndKeepsItInPlace()
    {
        var transcript = ClaudeChat();

        Assert.Equal("done", (await Apply(Claude)).Status);

        Assert.Contains(transcript, recycled);
        Assert.Contains("History cleared", File.ReadAllText(transcript));
    }

    [Fact]
    public async Task ARevertedCodexChatSaysItFreesNoSpace()
    {
        var rollout = CodexChat();

        var (status, reason) = await Apply(Codex);

        Assert.Equal("done", status);
        Assert.Contains("frees no space", reason);
        Assert.Contains("thread/revert", reset.Calls);
        Assert.True(File.Exists(rollout));
    }

    [Fact]
    public async Task ACodexChatWaitsForItsAppToClose()
    {
        CodexChat();
        running = new(Codex: ["fx"]);

        var plan = await Plan(Codex);
        var (status, reason) = await Apply(Codex);

        Assert.Equal(0, plan.GetProperty("rows").GetArrayLength());
        Assert.Contains("Close Fixture first", Text(plan.GetProperty("blocked")[0], "reason"));
        Assert.Equal("skipped", status);
        Assert.Contains("Close Fixture first", reason);
        Assert.Empty(reset.Calls);
    }

    [Fact]
    public async Task ACodexChatClearEditsItselfNeedsNoCloseFirst()
    {
        CodexChatClearEditsItself();
        running = new(Codex: ["fx"]);

        var plan = await Plan(Codex);

        Assert.Equal(1, plan.GetProperty("rows").GetArrayLength());
        Assert.Equal(0, plan.GetProperty("blocked").GetArrayLength());
        Assert.Equal("done", (await Apply(Codex)).Status);
        Assert.Empty(reset.Calls);
    }

    [Fact]
    public async Task ARecentChatIsRefusedUnlessIncluded()
    {
        var transcript = ClaudeChat();
        File.SetLastWriteTimeUtc(transcript, now.UtcDateTime.AddMinutes(-5));

        var plan = await Plan(Claude);

        Assert.Equal(0, plan.GetProperty("rows").GetArrayLength());
        Assert.Contains("Used in the last", Text(plan.GetProperty("blocked")[0], "reason"));
        // the page lists the refused rows itself
        Assert.DoesNotContain("Left out", Text(plan, "text"));
        Assert.Equal("skipped", (await Apply(Claude)).Status);
        Assert.Equal("done", (await Apply(Claude, Claude)).Status);
    }

    [Fact]
    public async Task AnAntigravityConversationWithoutADatabaseIsRefusedInThePlan()
    {
        Old($@"agy\conversations\{Id}.pb", "x");

        var plan = await Plan(Agy);

        Assert.Equal(0, plan.GetProperty("rows").GetArrayLength());
        Assert.Contains("unknown Antigravity storage format", Text(plan.GetProperty("blocked")[0], "reason"));
    }

    // a Codex that knows thread/revert, holding one paginated thread with one turn
    private sealed class FakeReset : ICodexReset
    {
        public List<string> Calls { get; } = [];

        public ICodexResetServer Open(string codexHome) => new Server(this);

        public void Migrate(string codexHome, string threadId) => Calls.Add("migrate");

        private sealed class Server(FakeReset fake) : ICodexResetServer
        {
            public JsonNode? Call(string method, JsonObject parameters)
            {
                if (method == "thread/revert" && parameters.Count == 0) throw new CodexException("missing field threadId");
                fake.Calls.Add(method);
                return method switch
                {
                    "thread/read" => new JsonObject { ["thread"] = new JsonObject { ["historyMode"] = "paginated" } },
                    "thread/turns/list" => new JsonObject { ["data"] = new JsonArray(new JsonObject { ["id"] = "turn-1" }) },
                    _ => new JsonObject(),
                };
            }

            public void Dispose() { }
        }
    }
}
