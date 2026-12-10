using System.Text.Json;
using System.Text.Json.Nodes;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>
/// Drive over the bridge: two machines against one temp folder standing in for Drive, each with its own settings, switcher home,
/// .claude home and profile. The passphrase is made up, the key rounds are lowered and no app is looked for or closed.
/// </summary>
public sealed class SyncEndpointsTests : IDisposable, IDriveFsSource, IProfileState
{
    private const string Pass = "test-only fake passphrase", Cli = "11111111-1111-1111-1111-111111111111", Key = "claude:local_c1";
    private readonly TempFolder tmp = new();
    private readonly string drive, work;
    private readonly Machine a, b;

    private sealed record Machine(string Name, Dispatcher Calls, string Home, string ClaudeHome, ChatProfile Profile, Posted Events);

    private sealed class Posted
    {
        private readonly List<string> messages = [];
        public void Add(string message) { lock (messages) messages.Add(message); }
        public JsonNode? Done(string jobId)
        {
            lock (messages)
                return messages.Select(m => JsonNode.Parse(m)!).FirstOrDefault(m => (string?)m["event"] == "job.done" && (string?)m["data"]!["jobId"] == jobId)?["data"];
        }
    }

    public SyncEndpointsTests()
    {
        drive = Directory.CreateDirectory(At("drive")).FullName;
        work = Directory.CreateDirectory(At("work")).FullName;
        a = Make("a");
        b = Make("b");
    }

    public void Dispose() => tmp.Dispose();

    public string? ReadPreferences() => null;
    public string VolumeLabel(string mount) => "";
    public IReadOnlyList<string> DriveVolumes() => [];
    public IdleResult Check(string profilePath) => new(true, [], "");
    public Task<bool> StopAsync(string profilePath, CancellationToken ct = default) => throw new InvalidOperationException("nothing is closed here");

    private string At(string relative) => Path.Combine(tmp.Path, relative);

    private Machine Make(string name, bool oldSwitcher = false)
    {
        var settings = new SyncSettings(new SettingsStore(At($@"{name}\settings.json")), this);
        var store = Directory.CreateDirectory(At($@"{name}\profile\claude-code-sessions\{name}-account\{name}-org")).FullName;
        var profile = new ChatProfile(name, "Profile " + name, At($@"{name}\profile"), At($@"{name}\profile\claude-code-sessions"), store);
        var (home, claude) = (At($@"{name}\switcher"), At($@"{name}\.claude"));
        var sync = new SyncService(settings, home, () => [profile], claude, new SafeWriter(home), this, retryDelayMs: 5);
        var events = new Posted();
        var calls = new Dispatcher(new WriteGate(() => oldSwitcher), events.Add);
        SyncEndpoints.Register(calls, () => new SyncContext(sync, settings, home, () => [profile], 1000));
        return new Machine(name, calls, home, claude, profile, events);
    }

    private static async Task<JsonNode> Reply(Machine m, string method, object? args = null) =>
        JsonNode.Parse((await m.Calls.DispatchAsync(JsonSerializer.Serialize(new { id = 1, method, @params = args ?? new { } }, BridgeJson.Options)))!)!;

    /// <summary>The result of a call, waiting for the job when it starts one.</summary>
    private static async Task<JsonNode> Ok(Machine m, string method, object? args = null)
    {
        var reply = await Reply(m, method, args);
        Assert.True((bool)reply["ok"]!, reply.ToJsonString());
        if (reply["result"]?["jobId"] is not { } job) return reply["result"]!;
        for (var i = 0; i < 1000; i++, await Task.Delay(10))
            if (m.Events.Done((string)job!) is { } done)
            {
                Assert.True((bool)done["ok"]!, done.ToJsonString());
                return done["result"]!;
            }
        throw new TimeoutException(method);
    }

    private Task<JsonNode> Setup(Machine m) =>
        Ok(m, "sync.setup", new { accountIndex = (int?)null, customPath = drive, passphrase = Pass, confirmation = Pass, acknowledged = true });

    private void Chat(Machine m, long activity, string say = "hello")
    {
        File.WriteAllText(Path.Combine(m.Profile.Store!, "local_c1.json"), JsonSerializer.Serialize(
            new { sessionId = "local_c1", cliSessionId = Cli, title = "Fake chat", cwd = work, lastActivityAt = activity }));
        var project = Directory.CreateDirectory(Path.Combine(m.ClaudeHome, "projects", System.Text.RegularExpressions.Regex.Replace(work, "[^A-Za-z0-9]", "-"))).FullName;
        File.WriteAllText(Path.Combine(project, Cli + ".jsonl"), JsonSerializer.Serialize(new { type = "user", message = new { content = say } }) + "\n");
    }

    private static Task<JsonNode> PushPlan(Machine m, string scope = "ticked") =>
        Ok(m, "sync.push.plan", new { profileId = m.Name, scope, chatIds = new[] { "local_c1" } });

    private static async Task Push(Machine m) => await Ok(m, "sync.push.apply", new { plan = (await PushPlan(m))["plan"] });

    private static Task<JsonNode> PullPlan(Machine m) => Ok(m, "sync.pull.plan", new { profileId = m.Name, chatKeys = (string[]?)null });

    private static JsonNode Only(JsonNode result) => Assert.Single(result["rows"]!.AsArray())!;

    private static string Text(JsonNode row, string name) => (string)row[name]!;

    // a second chat, started by the first one
    private void Child(Machine m)
    {
        const string cli = "22222222-2222-2222-2222-222222222222";
        File.WriteAllText(Path.Combine(m.Profile.Store!, "local_c2.json"), JsonSerializer.Serialize(
            new { sessionId = "local_c2", cliSessionId = cli, title = "Fake child", cwd = work, lastActivityAt = 900, spawnedFrom = new { sessionId = "local_c1" } }));
        var project = Directory.CreateDirectory(Path.Combine(m.ClaudeHome, "projects", System.Text.RegularExpressions.Regex.Replace(work, "[^A-Za-z0-9]", "-"))).FullName;
        File.WriteAllText(Path.Combine(project, cli + ".jsonl"), JsonSerializer.Serialize(new { type = "user", message = new { content = "hi" } }) + "\n");
    }

    private async Task<Dictionary<string, (string? Parent, string Project)>> Places(Machine m) =>
        (await Ok(m, "sync.refresh"))["rows"]!.AsArray().ToDictionary(r => Text(r!, "chatKey"), r => ((string?)r!["parent"], Text(r!, "project")));

    private async Task PushBoth(Machine m) => await Ok(m, "sync.push.apply",
        new { plan = (await Ok(m, "sync.push.plan", new { profileId = m.Name, scope = "ticked", chatIds = new[] { "local_c1", "local_c2" } }))["plan"] });

    private string Index() => Assert.Single(Directory.GetFiles(Path.Combine(drive, "index"), "*.jsonl"));

    [Fact]
    public async Task A_pushed_chat_carries_its_parent_and_its_folder_encrypted()
    {
        await Setup(a);
        await Setup(b);
        Chat(a, 1000);
        Child(a);
        await PushBoth(a);

        var places = await Places(b);
        Assert.Equal((null, work), places[Key]);
        Assert.Equal((Key, work), places["claude:local_c2"]);
        Assert.DoesNotContain(work.Replace(@"\", @"\\"), File.ReadAllText(Index()));
    }

    [Fact]
    public async Task A_folder_under_a_named_root_is_this_machines_folder_of_that_name()
    {
        await Setup(a);
        await Setup(b);
        Chat(a, 1000);
        var theirs = Directory.CreateDirectory(At("elsewhere")).FullName;
        await Ok(a, "sync.roots.set", new { name = "code", path = tmp.Path });
        await Ok(b, "sync.roots.set", new { name = "code", path = theirs });
        await Push(a);

        Assert.Equal(Path.Combine(theirs, "work"), (await Places(b))[Key].Project);
    }

    [Fact]
    public async Task A_line_of_an_older_push_has_no_parent_and_no_folder_and_stays_as_it_is()
    {
        await Setup(a);
        await Setup(b);
        Chat(a, 1000);
        Child(a);
        await PushBoth(a);
        var old = string.Concat(File.ReadAllLines(Index()).Select(line =>
        {
            var json = JsonNode.Parse(line)!.AsObject();
            json.Remove("parentChatKey");
            json.Remove("projectEnc");
            return json.ToJsonString() + "\n";
        }));
        File.WriteAllText(Index(), old);

        Assert.All((await Places(b)).Values, p => Assert.Equal((null, ""), p));
        // the machine that has the chats still knows both
        var here = await Places(a);
        Assert.Equal((null, work), here[Key]);
        Assert.Equal((Key, work), here["claude:local_c2"]);
        Assert.Equal(old, File.ReadAllText(Index()));
    }

    [Fact]
    public async Task Setup_turns_the_status_ready_and_reports_what_is_wrong_with_what_was_typed()
    {
        Assert.Equal("none", Text(await Ok(a, "sync.status"), "state"));

        var short1 = await Ok(a, "sync.setup", new { accountIndex = (int?)null, customPath = drive, passphrase = "short", confirmation = "other", acknowledged = false });
        Assert.Equal(3, short1["problems"]!.AsArray().Count);
        Assert.False(File.Exists(Path.Combine(drive, "sync.json")));

        Assert.True((bool)(await Setup(a))["firstMachine"]!);
        var status = await Ok(a, "sync.status");
        Assert.Equal(("ready", drive), (Text(status, "state"), Text(status, "where")));
        Assert.True((bool)(await Ok(b, "sync.setup.check", new { accountIndex = (int?)null, customPath = drive }))["existing"]!);
    }

    [Fact]
    public async Task A_pushed_chat_is_listed_with_where_it_came_from_and_pulls_into_the_other_profile()
    {
        await Setup(a);
        await Setup(b);
        Chat(a, 1000);

        var planned = Only(await PushPlan(a));
        Assert.Equal(("push", "Not on Drive yet"), (Text(planned, "action"), Text(planned, "reason")));
        await Push(a);

        var row = Only(await Ok(b, "sync.refresh"));
        Assert.Equal(("NotHere", "Fake chat", "claude", Environment.MachineName), (Text(row, "status"), Text(row, "title"), Text(row, "harness"), Text(row, "from")));

        var pull = await PullPlan(b);
        Assert.Equal(("pull", "Not on this machine"), (Text(Only(pull), "action"), Text(Only(pull), "reason")));
        var done = Only(await Ok(b, "sync.pull.apply", new { plan = pull["plan"], choices = new Dictionary<string, string>() }));
        Assert.Equal("copied", Text(done, "status"));

        var after = Only(await Ok(b, "sync.refresh"));
        Assert.Equal(("UpToDate", $"{Environment.MachineName} · Profile a"), (Text(after, "status"), Text(after, "from")));
        Assert.Equal("Up to date", Text(Only(await PushPlan(b)), "reason"));
    }

    [Fact]
    public async Task A_row_says_where_each_profiles_copy_of_the_chat_stands()
    {
        await Setup(a);
        await Setup(b);
        Chat(a, 1000);
        await Push(a);
        Assert.Empty(Only(await Ok(b, "sync.refresh"))["copies"]!.AsArray());

        var copy = Only(new JsonObject { ["rows"] = Only(await Ok(a, "sync.refresh"))["copies"]!.DeepClone() });
        Assert.Equal(("a", "local_c1", "UpToDate"), (Text(copy, "profileId"), Text(copy, "chatId"), Text(copy, "status")));

        Chat(a, 2000, "more");
        var moved = Assert.Single(Only(await Ok(a, "sync.refresh"))["copies"]!.AsArray())!;
        Assert.Equal("LocalNewer", Text(moved, "status"));
    }

    [Fact]
    public async Task A_chat_changed_on_both_is_a_conflict_that_waits_for_a_choice()
    {
        await Setup(a);
        await Setup(b);
        Chat(a, 1000);
        await Push(a);
        Chat(b, 2000, "something else");

        Assert.Equal("Diverged", Text(Only(await Ok(b, "sync.refresh")), "status"));
        var push = await PushPlan(b);
        Assert.Equal("conflict", Text(Only(push), "action"));
        Assert.Equal("same", Text(Only((await Ok(b, "sync.push.apply", new { plan = push["plan"] }))), "status"));

        // no choice means nothing happens: Core would otherwise bring theirs in as a new chat
        var pull = await PullPlan(b);
        Assert.Equal("conflict", Text(Only(pull), "action"));
        var skipped = Only(await Ok(b, "sync.pull.apply", new { plan = pull["plan"], choices = new Dictionary<string, string>() }));
        Assert.Equal("cancelled", Text(skipped, "status"));

        var conflicts = (await PushPlan(b))["conflicts"];
        var mine = Only(await Ok(b, "sync.pull.apply", new { plan = conflicts, choices = new Dictionary<string, string> { [Key] = "push" } }));
        Assert.Equal("pushed-mine", Text(mine, "status"));
        Assert.Equal("UpToDate", Text(Only(await Ok(b, "sync.refresh")), "status"));
    }

    [Fact]
    public async Task Folder_roots_are_added_and_removed()
    {
        await Ok(a, "sync.roots.set", new { name = "code", path = work });
        var root = Assert.Single((await Ok(a, "sync.status"))["roots"]!.AsArray())!;
        Assert.Equal(("code", work), (Text(root, "name"), Text(root, "path")));
        await Ok(a, "sync.roots.remove", new { name = "code" });
        Assert.Empty((await Ok(a, "sync.status"))["roots"]!.AsArray());

        var bad = await Reply(a, "sync.roots.set", new { name = "no good", path = work });
        Assert.Equal("invalid", (string)bad["error"]!["code"]!);
    }

    [Theory]
    [InlineData("sync.setup")]
    [InlineData("sync.push.apply")]
    [InlineData("sync.pull.apply")]
    [InlineData("sync.roots.set")]
    [InlineData("sync.roots.remove")]
    public async Task Writes_are_refused_while_the_old_switcher_runs(string method)
    {
        var reply = await Reply(Make("c", oldSwitcher: true), method);
        Assert.Equal("old-switcher-running", (string)reply["error"]!["code"]!);
    }
}
