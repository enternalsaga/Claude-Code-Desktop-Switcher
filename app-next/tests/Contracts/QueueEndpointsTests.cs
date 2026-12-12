using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;

namespace Switcher.Tests.Contracts;

/// <summary>UI-43: what waits is replayed through the same bridge calls, so the write gate decides it as it does for the page.</summary>
public sealed class QueueEndpointsTests
{
    private static readonly QueueProfile Work = new("claude", "work", "Work");

    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;
    private readonly ConcurrentQueue<object> ran = new();
    private readonly TaskCompletionSource closed = new();
    private TaskCompletionSource hold = new();
    private volatile bool open = true, oldRunning;

    public QueueEndpointsTests()
    {
        hold.SetResult();
        calls = new Dispatcher(new WriteGate(() => oldRunning), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        calls.Handle<ChatsRenameRequest, ChatsRenameResult>(async r =>
        {
            ran.Enqueue(r);
            await hold.Task;
            return new ChatsRenameResult([new RenameResult("work", "c", "done")]);
        });
        calls.HandleJob<ChatsApplyRequest, BatchResult>((r, _, _) =>
        {
            ran.Enqueue(r);
            return Task.FromResult(new BatchResult(r.Plan.Rows.Select(x => x with { Status = "skipped", Reason = "row-gone" }).ToList(), [], []));
        });
        calls.HandleJob<StorageQueuedApplyRequest, StorageApplyView>((r, _, _) =>
        {
            ran.Enqueue(r);
            return Task.FromResult(new StorageApplyView([new("claude:x", "x", "done", "")], false));
        });
        calls.Handle<ChatsRenameProfilesRequest, QueueProfiles>(_ => Task.FromResult(new QueueProfiles([Work])));
        calls.Handle<StorageQueuedProfilesRequest, QueueProfiles>(r =>
            Task.FromResult(new QueueProfiles(r.Chats.Count > 0 ? [Work] : [])));
        QueueEndpoints.Register(calls,
            _ => open ? new IdleResult(false, [7], "running") : new IdleResult(true, [], ""),
            _ => closed.Task, (_, _) => Task.CompletedTask);
    }

    private async Task<JsonElement> Send(string method, object parameters) => JsonDocument.Parse(
        (await calls.DispatchAsync(JsonSerializer.Serialize(new { id = 1, method, @params = parameters }, BridgeJson.Options)))!).RootElement.Clone();

    private async Task<JsonElement> Ok(string method, object parameters)
    {
        var reply = await Send(method, parameters);
        Assert.True(reply.GetProperty("ok").GetBoolean(), reply.ToString());
        return reply.GetProperty("result");
    }

    private void Close()
    {
        open = false;
        closed.SetResult();
    }

    private async Task<JsonElement> Ended()
    {
        for (var i = 0; i < 6000; i++)
        {
            var items = (await Ok("queue.list", new { })).GetProperty("items");
            if (items.GetArrayLength() > 0 && items[0].GetProperty("state").GetString() is "done" or "failed") return items[0];
            await Task.Delay(10);
        }
        throw new TimeoutException("the item did not end");
    }

    private static object Rename() => new { harness = "claude", items = new[] { new RenameItem("work", "c", "New") } };

    private Task<JsonElement> Add(object? rename = null, object? plan = null, object? storage = null, QueueProfile[]? profiles = null) =>
        Ok("queue.add", new { title = "t", profiles = profiles ?? [Work], rename, plan, storage });

    private static BatchPlan Restarting(params BatchRow[] rows) => new([new ChatStep("1", "move", ["c"])], rows, ["work"]);

    // whatever the page says, the host works out what a rename or a Storage action waits for
    [Fact]
    public async Task TheHostDecidesWhatARenameAndAStorageActionWaitFor()
    {
        await Add(Rename(), profiles: [new("claude", "other", "Other")]);
        await Add(storage: new { action = "delete", chats = new[] { new StorageChatPick("claude", "work", "local_1", "x") } }, profiles: []);

        var items = (await Ok("queue.list", new { })).GetProperty("items").EnumerateArray().ToList();

        Assert.All(items, i => Assert.Equal("work", i.GetProperty("profiles").EnumerateArray().Single().GetProperty("id").GetString()));
        Assert.Equal(2, items.Count);
    }

    [Fact]
    public async Task APlanSentWithOtherProfilesThanItWaitsForIsRefused()
    {
        var plan = Restarting(new BatchRow("1", "move", "c", "work", "would-do"));

        var reply = await Send("queue.add", new { title = "t", profiles = new[] { new QueueProfile("claude", "other", "Other") }, plan });

        Assert.False(reply.GetProperty("ok").GetBoolean());
        Assert.Equal(0, (await Ok("queue.list", new { })).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task APlanWaitsForTheAppAChatIsToMoveInto()
    {
        var plan = new BatchPlan([new ChatStep("1", "transfer", ["c"], TargetProfileId: "g", TargetHarness: "antigravity")],
            [new BatchRow("1", "transfer", "c", "work", "skipped", "close-first")], []);

        await Add(plan: plan, profiles: [new("agy", "g", "G")]);

        Assert.Single((await Ok("queue.list", new { })).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task ARenameWaitsAndThenRunsItsOwnBridgeCall()
    {
        await Add(Rename());
        var waiting = (await Ok("queue.list", new { })).GetProperty("items")[0];
        Assert.Equal(("t", "waiting"), (waiting.GetProperty("title").GetString(), waiting.GetProperty("state").GetString()));
        Assert.Empty(ran);

        Close();
        var item = await Ended();

        Assert.Equal("done", item.GetProperty("state").GetString());
        Assert.Equal("done", item.GetProperty("rename").GetProperty("rows")[0].GetProperty("status").GetString());
        Assert.IsType<ChatsRenameRequest>(Assert.Single(ran));
        Assert.Contains(posted, e => e.GetProperty("event").GetString() == "queue.changed");
    }

    [Fact]
    public async Task AQueuedPlanNeverClosesAnAppAndAsksAgainForWhatWasClosedFirst()
    {
        var plan = new BatchPlan([new ChatStep("1", "move", ["c"]), new ChatStep("2", "transfer", ["d"], TargetProfileId: "work", TargetHarness: "claude")],
            [new BatchRow("1", "move", "c", "work", "would-do"), new BatchRow("2", "transfer", "d", "work", "skipped", "close-first"),
             new BatchRow("1", "move", "e", "work", "skipped", "row-gone")], ["work"]);
        await Add(plan: plan);
        Close();
        var item = await Ended();

        var sent = Assert.IsType<ChatsApplyRequest>(Assert.Single(ran)).Plan;
        Assert.Empty(sent.WillRestart);
        Assert.Equal(["would-do", "would-do", "skipped"], sent.Rows.Select(r => r.Status));
        Assert.Equal("failed", item.GetProperty("state").GetString());
        Assert.Equal(3, item.GetProperty("plan").GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task AStorageActionIsSentWithTheTimeItWasQueued()
    {
        var before = DateTime.UtcNow.AddSeconds(-2);
        await Add(storage: new { action = "delete", chats = new[] { new StorageChatPick("claude", "work", "local_1", "x") } });
        Close();
        await Ended();

        var sent = Assert.IsType<StorageQueuedApplyRequest>(Assert.Single(ran));
        Assert.Equal("delete", sent.Action);
        Assert.InRange(sent.Since, before, DateTime.UtcNow.AddSeconds(2));
    }

    [Fact]
    public async Task TheWriteGateDecidesAQueuedRunAsItDoesThePage()
    {
        await Add(Rename());
        oldRunning = true;
        Close();
        var item = await Ended();

        Assert.Equal(("failed", "Close the old switcher to make changes."),
            (item.GetProperty("state").GetString(), item.GetProperty("text").GetString()));
        Assert.Empty(ran);
    }

    [Fact]
    public async Task AWriteMadeWhileAQueuedOneRunsWaitsAndSaysSo()
    {
        hold = new TaskCompletionSource();
        await Add(Rename());
        Close();
        for (var i = 0; i < 6000 && ran.IsEmpty; i++) await Task.Delay(10);

        await Ok("chats.pipeline.apply", new { plan = new BatchPlan([], [], []) });
        for (var i = 0; i < 6000 && !posted.Any(e => e.GetProperty("event").GetString() == "job.progress"); i++) await Task.Delay(10);
        var progress = posted.First(e => e.GetProperty("event").GetString() == "job.progress");
        Assert.Equal("Waiting for a queued action", progress.GetProperty("data").GetProperty("text").GetString());
        Assert.Single(ran);

        hold.SetResult();
        for (var i = 0; i < 6000 && ran.Count < 2; i++) await Task.Delay(10);
        Assert.Equal(2, ran.Count);
    }

    [Fact]
    public async Task ACancelledItemIsGoneAndAnEmptyRequestIsRefused()
    {
        var id = (await Add(Rename())).GetProperty("id").GetString()!;

        Assert.True((await Ok("queue.cancel", new { id })).GetProperty("cancelled").GetBoolean());
        Assert.Equal(0, (await Ok("queue.list", new { })).GetProperty("items").GetArrayLength());
        Assert.False((await Send("queue.add", new { title = "t", profiles = new[] { Work } })).GetProperty("ok").GetBoolean());
    }
}
