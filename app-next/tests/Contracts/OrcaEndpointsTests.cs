using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>UI-51 through the bridge, with a temp Orca, a temp Claude folder and doubles for the machine.</summary>
public sealed class OrcaEndpointsTests : IDisposable
{
    private const string Id = "99999999-2222-3333-4444-555555555555", Worker = "claude:" + Id;
    private readonly OrcaFixture orca = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;
    private readonly HeldScan held = new();
    private readonly string transcript;
    private readonly List<string> recycled = [];

    public OrcaEndpointsTests()
    {
        transcript = orca.Temp.Write($@"projects\D--p\{Id}.jsonl", """{"type":"user","cwd":"D:\\p","message":{"role":"user","content":"hi"}}""" + "\n");
        File.SetLastWriteTimeUtc(transcript, DateTime.UtcNow.AddDays(-3));
        orca.Chat("s1", "claude", Id, "p-work-1");
        orca.Dispatch("ctx_1", "s1", "t", release: "retained");
        calls = new Dispatcher(new WriteGate(() => false), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        StorageWriteEndpoints.Register(calls, () => new StorageWriteContext(
            Roots, Path.Combine(orca.Temp.Path, "switcher", "storage-cache.json"), Path.Combine(orca.Temp.Path, "switcher", "work"),
            new SettingsStore(Path.Combine(orca.Temp.Path, "settings.json")),
            () => new StorageMachine(_ => false, _ => new StorageVolume(DriveType.Fixed, false, 0, 1000),
                path => { recycled.Add(path); File.Delete(path); }),
            () => new StorageRunning(), () => null, () => [], () => false, () => [], (_, _, _, _) => "", _ => new Dictionary<string, string>(), _ => { })
        { Held = held, Orca = () => new OrcaHost(orca.Data, orca.Handoffs, orca.Workspaces, orca.Cli, orca.Git) });
    }

    public void Dispose() => orca.Dispose();

    private StorageRoots Roots() => new(Path.Combine(orca.Temp.Path, "projects"), [], [], []);

    private async Task<JsonElement> Job(string method, object parameters)
    {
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

    [Fact]
    public async Task TheViewRefersToTheScannedSessionAndLabelsItsId()
    {
        held.Keep(StorageInventory.Get(Roots()));

        var row = Assert.Single((await Job("storage.orca.view", new { })).GetProperty("workers").EnumerateArray());

        Assert.Equal(new FileInfo(transcript).Length, row.GetProperty("bytes").GetInt64());
        Assert.StartsWith("claude:" + Id, row.GetProperty("keys")[0].GetString());
        Assert.Equal(Id, Assert.Single((await Job("storage.orca.labels", new { })).GetProperty("ids").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task AListingAsksOrcaOnceHoweverManyWorktreesThereAreAndARemoveAsksAgain()
    {
        for (var i = 1; i <= 3; i++)
        {
            var path = Directory.CreateDirectory(Path.Combine(orca.Workspaces, "p", "lane" + i)).FullName;
            orca.Dispatch("ctx_w" + i, "sw" + i, "p-work-" + i, worktree: "r::" + path.Replace('\\', '/'));
        }
        int Count(string start) => orca.Calls.Count(c => c.StartsWith(start, StringComparison.Ordinal));
        (int, int, int) Asked() => (Count("status"), Count("orchestration worker-list"), Count("agent list"));

        var view = await Job("storage.orca.view", new { });

        var trees = view.GetProperty("worktrees").EnumerateArray().ToList();
        Assert.Equal(3, trees.Count);
        Assert.All(trees, t => Assert.Equal("", t.GetProperty("blocked").GetString()));
        Assert.Equal((1, 1, 1), Asked());

        await Job("storage.orca.worktree.remove", new { worktreeId = trees[0].GetProperty("id").GetString() });

        Assert.Equal((2, 2, 2), Asked());
    }

    [Fact]
    public async Task TheViewCarriesOrcasReportAndAPreviewIsItsOwnJob()
    {
        orca.Preview = new(0, """{"ok":true,"result":{"rows":[{"path":"C:/w/a","evaluation":{"action":"delete"}}]}}""");

        var view = await Job("storage.orca.view", new { });
        Assert.Equal("", view.GetProperty("cleanup").GetProperty("reason").GetString());
        Assert.Single(orca.Calls, "workspace cleanup report --json");
        Assert.DoesNotContain(orca.Calls, c => c.StartsWith("workspace cleanup preview", StringComparison.Ordinal));

        var preview = await Job("storage.orca.cleanup.preview", new { });

        Assert.Equal(1, preview.GetProperty("count").GetInt32());
        Assert.DoesNotContain(orca.Calls, c => c.StartsWith("workspace cleanup run", StringComparison.Ordinal)
            || c.StartsWith("open", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheViewCarriesTheTwoTogglesAndNothingElseOfOrcasSettings()
    {
        orca.Settings("""{"deleteAgentTranscriptsWithWorkspace":true,"account":"fake-account@example.test"}""");
        orca.Index("""{"activeProfileId":"local-default","profiles":[{"id":"local-default","cloud":{"email":"fake-owner@example.test"}}]}""");

        var view = await Job("storage.orca.view", new { });

        var toggles = view.GetProperty("toggles");
        Assert.True(toggles.GetProperty("agentTranscripts").GetBoolean());
        Assert.False(toggles.GetProperty("orcaChats").GetBoolean());
        Assert.DoesNotContain("fake-", view.ToString());
        Assert.DoesNotContain(orca.Calls, c => c.Contains("fake-", StringComparison.Ordinal));
    }

    // a Claude chat no Orca worker ran
    private string Plain()
    {
        const string id = "88888888-2222-3333-4444-555555555555";
        var path = orca.Temp.Write($@"projects\D--p\{id}.jsonl", """{"type":"user","cwd":"D:\\p","message":{"role":"user","content":"plain"}}""" + "\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-3));
        return path;
    }

    private List<string> Keys()
    {
        var found = StorageInventory.Get(Roots());
        held.Keep(found);
        return found.Sessions.Select(s => s.Key).OrderByDescending(k => k.Contains(Id)).ToList();
    }

    private Task<JsonElement> Apply(string action, List<string> keys) =>
        Job("storage.apply", new { action, keys, include = Array.Empty<string>() });

    private int Releases => orca.Calls.Count(c => c.StartsWith("orchestration worker-release", StringComparison.Ordinal));

    private static (string, string)[] Results(JsonElement view) => view.GetProperty("results").EnumerateArray()
        .Select(r => (r.GetProperty("status").GetString()!, r.GetProperty("reason").GetString()!)).ToArray();

    [Fact]
    public async Task ABulkDeleteLeavesAnOrcaChatThatIsNotReleasedAndDeletesTheRest()
    {
        var plain = Plain();
        orca.Releases["ctx_1"] = new(0, """{"ok":true,"result":{"state":"retained"}}""");

        var view = await Apply("delete", Keys());

        var results = view.GetProperty("results").EnumerateArray().ToList();
        var skipped = Assert.Single(results, r => r.GetProperty("status").GetString() == "skipped");
        Assert.StartsWith("claude:" + Id, skipped.GetProperty("key").GetString());
        Assert.Contains("did not release", skipped.GetProperty("reason").GetString());
        Assert.Single(results, r => r.GetProperty("status").GetString() == "done");
        Assert.Equal([plain], recycled);
        Assert.True(File.Exists(transcript));
    }

    [Fact]
    public async Task AnOrcaChatIsReleasedOnceBeforeItIsDeleted()
    {
        Plain();

        var view = await Apply("delete", Keys());

        Assert.Equal(["done", "done"], Results(view).Select(r => r.Item1));
        Assert.Equal(1, Releases);
    }

    [Fact]
    public async Task CleanReleasesOnce()
    {
        held.Keep(StorageInventory.Get(Roots()));

        await Job("storage.orca.clean", new { ids = new[] { Worker } });

        Assert.Equal(1, Releases);
    }

    [Fact]
    public async Task OrcaDataThatCannotBeReadKeepsEveryPickedChat()
    {
        Plain();
        File.WriteAllText(Path.Combine(orca.Data, "orchestration.db"), "not a database");
        var keys = Keys();
        // the Orca chat and a Claude chat no worker ran
        Assert.Equal(2, keys.Count);
        Assert.Single(keys, k => !k.Contains(Id));

        var view = await Apply("delete", keys);

        Assert.Equal(2, Results(view).Length);
        Assert.All(Results(view), r =>
        {
            Assert.Equal("skipped", r.Item1);
            // what SQLite says of this file is the cause
            Assert.Contains("file is not a database", r.Item2);
        });
        Assert.Empty(recycled);
    }

    [Fact]
    public async Task APlainChatIsRefusedWithTheCauseThePageShows()
    {
        var plain = Plain();
        File.WriteAllText(Path.Combine(orca.Data, "orchestration.db"), "not a database");
        var cause = (await Job("storage.orca.view", new { })).GetProperty("problem").GetString();
        var key = Assert.Single(Keys(), k => !k.Contains(Id));

        var result = Assert.Single(Results(await Apply("delete", [key])));

        Assert.NotEqual("", cause);
        Assert.Equal(("skipped", $"Orca's data can't be read ({cause}): can't tell which chats are Orca's."), result);
        Assert.True(File.Exists(plain));
    }

    [Fact]
    public async Task ACompactPlanCountsTheOrcaChatsAndAsksOrcaNothing()
    {
        // only chats idle for 30 days are ready to be compacted
        foreach (var path in new[] { Plain(), transcript }) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-40));

        var plan = await Job("storage.compact.plan", new { keys = Keys(), compress = true });

        Assert.Equal(1, plan.GetProperty("orcaChats").GetInt32());
        Assert.Empty(orca.Calls);
    }

    [Fact]
    public async Task ThePlanSaysHowManyAreOrcasAndAsksOrcaNothing()
    {
        Plain();

        var plan = await Job("storage.plan", new { action = "delete", keys = Keys(), include = Array.Empty<string>() });

        Assert.Contains("1 of them is an Orca worker's chat", plan.GetProperty("text").GetString());
        Assert.Empty(orca.Calls);
    }

    [Fact]
    public async Task ACompactLeavesAnOrcaChatWhileOrcaIsNotRunning()
    {
        orca.Reachable = false;
        var keys = Keys();

        var run = await Job("storage.compact.apply", new { keys, compress = true, chats = false });

        Assert.Contains("not running", Assert.Single(run.GetProperty("skipped").EnumerateArray()).GetProperty("reason").GetString());
        Assert.Equal(0, run.GetProperty("beforeBytes").GetInt64());
        Assert.Equal(0, Releases);
    }

    [Fact]
    public async Task TheSizeJobMeasuresOrcasWorktrees()
    {
        var path = Directory.CreateDirectory(Path.Combine(orca.Workspaces, "p", "lane")).FullName;
        File.WriteAllText(Path.Combine(path, "a.txt"), "12345");
        orca.Dispatch("ctx_w", "sw", "p-work-9", worktree: "r::" + path.Replace('\\', '/'));

        var size = await Job("storage.orca.size", new { });

        Assert.Equal((1, 5L), (size.GetProperty("worktrees").GetInt32(), size.GetProperty("bytes").GetInt64()));
        Assert.Empty(orca.Calls);
    }

    [Fact]
    public async Task CleanReleasesFirstAndThenDeletes()
    {
        held.Keep(StorageInventory.Get(Roots()));

        var result = Assert.Single((await Job("storage.orca.clean", new { ids = new[] { Worker } })).GetProperty("results").EnumerateArray());

        Assert.Equal("done", result.GetProperty("status").GetString());
        Assert.Equal([transcript], recycled);
        Assert.Contains(orca.Calls, c => c.StartsWith("orchestration worker-release", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AWorkerWithoutAKnownTranscriptIsReleasedAndNothingIsDeleted()
    {
        orca.Dispatch("ctx_2", "typed", "p-work-1", release: "retained");
        held.Keep(StorageInventory.Get(Roots()));

        var result = Assert.Single((await Job("storage.orca.clean", new { ids = new[] { "typed" } })).GetProperty("results").EnumerateArray());

        Assert.Equal("done", result.GetProperty("status").GetString());
        Assert.Contains("nothing was deleted", result.GetProperty("reason").GetString());
        Assert.Contains("orchestration worker-release --dispatch ctx_2 --json", orca.Calls);
        Assert.Empty(recycled);
        Assert.True(File.Exists(transcript));
    }

    [Fact]
    public async Task AFailedReleaseDeletesNothing()
    {
        held.Keep(StorageInventory.Get(Roots()));
        orca.Releases["ctx_1"] = null;

        var result = Assert.Single((await Job("storage.orca.clean", new { ids = new[] { Worker } })).GetProperty("results").EnumerateArray());

        Assert.Equal("skipped", result.GetProperty("status").GetString());
        Assert.True(File.Exists(transcript));
        Assert.Empty(recycled);
    }
}
