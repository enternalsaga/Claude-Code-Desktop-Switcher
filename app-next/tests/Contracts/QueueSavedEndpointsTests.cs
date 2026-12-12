using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>UI-44: the saved queue through the bridge. The file lives in a temp folder.</summary>
public sealed class QueueSavedEndpointsTests : IDisposable
{
    private static readonly QueueProfile Work = new("claude", "work", "Work");
    private readonly TempFolder tmp = new();
    private readonly ConcurrentQueue<object> ran = new();
    private volatile bool open = true;

    private QueueStore Store => new(Path.Combine(tmp.Path, "queue.json"));

    public void Dispose() => tmp.Dispose();

    private RunQueue? last;

    // the app closes: the earlier run's queue never starts anything again (as when Windows ends the session), so that a
    // profile closing right after cannot let it run before the file is read by the next start
    private void Quit() => last?.Pause();

    // one run of the app: its own dispatcher and queue over the same file
    private Dispatcher Start()
    {
        var calls = new Dispatcher(new WriteGate(() => false), _ => { });
        calls.HandleJob<StorageQueuedApplyRequest, StorageApplyView>((r, _, _) =>
        {
            ran.Enqueue(r);
            return Task.FromResult(new StorageApplyView([new("claude:x", "x", "done", "")], false));
        });
        calls.Handle<StorageQueuedProfilesRequest, QueueProfiles>(_ => Task.FromResult(new QueueProfiles([Work])));
        calls.Handle<ChatsRelocateProfilesRequest, QueueProfiles>(_ => Task.FromResult(new QueueProfiles([Work])));
        calls.Handle<ChatsRelocateRequest, ChatsRelocateResult>(r =>
        {
            ran.Enqueue(r);
            return Task.FromResult(new ChatsRelocateResult(r.Items.Select(i => new RelocateResult(i.ProfileId, i.ChatId, "done")).ToList()));
        });
        last = QueueEndpoints.Register(calls, _ => open ? new IdleResult(false, [7], "running") : new IdleResult(true, [], ""),
            _ => new TaskCompletionSource().Task, (_, _) => Task.CompletedTask, Store);
        return calls;
    }

    private static async Task<JsonElement> Ok(Dispatcher calls, string method, object? parameters = null)
    {
        var reply = JsonDocument.Parse((await calls.DispatchAsync(JsonSerializer.Serialize(new { id = 1, method, @params = parameters ?? new { } }, BridgeJson.Options)))!).RootElement.Clone();
        Assert.True(reply.GetProperty("ok").GetBoolean(), reply.ToString());
        return reply.GetProperty("result");
    }

    private static object Storage() => new
    {
        title = "Delete 1 chat", profiles = Array.Empty<QueueProfile>(), rename = (object?)null, plan = (object?)null,
        storage = new { action = "delete", chats = new[] { new StorageChatPick("claude", "work", "local_1", "x") } },
    };

    [Fact]
    public async Task WhatWaitedIsOfferedAtTheNextStartAndNothingRunsUntilTheAnswer()
    {
        await Ok(Start(), "queue.add", Storage());
        Quit();
        open = false; // closed meanwhile, and the app was gone

        var next = Start();
        var pending = await Ok(next, "queue.pending");
        await Task.Delay(300);

        var item = Assert.Single(pending.GetProperty("items").EnumerateArray());
        Assert.Equal("Delete 1 chat", item.GetProperty("title").GetString());
        Assert.Equal("work", item.GetProperty("profiles")[0].GetProperty("id").GetString());
        Assert.Empty(ran);
        Assert.Equal(0, (await Ok(next, "queue.list")).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task RunQueuesItAgainWithTheTimeItWasFirstQueuedAndTheFileDropsIt()
    {
        await Ok(Start(), "queue.add", Storage());
        var first = Assert.Single(Store.Load().Items).QueuedAt;
        await Task.Delay(1100); // the original time must not be the new one, to the second
        Quit();
        open = false;
        var next = Start();

        var id = (await Ok(next, "queue.pending")).GetProperty("items")[0].GetProperty("id").GetString();
        var done = await Ok(next, "queue.resume", new { id });
        for (var i = 0; i < 6000 && ran.IsEmpty; i++) await Task.Delay(10);

        Assert.Equal(1, done.GetProperty("queued").GetInt32());
        var sent = Assert.IsType<StorageQueuedApplyRequest>(Assert.Single(ran));
        Assert.Equal(first, sent.Since);
        Assert.Empty((await Ok(next, "queue.pending")).GetProperty("items").EnumerateArray());
        Assert.False(File.Exists(Store.Path));
    }

    // UI-47B: the folder and the chats of a relocate survive the restart
    [Fact]
    public async Task ASavedRelocateKeepsItsFolderAndItemsAndRunsThemAgain()
    {
        await Ok(Start(), "queue.add", new
        {
            title = "Relocate 2 chats", profiles = Array.Empty<QueueProfile>(),
            relocate = new QueueRelocate("claude", [new RelocateItem("work", "local_1"), new RelocateItem("work", "local_2")], @"D:\right here"),
        });
        Quit();
        open = false;
        var next = Start();

        var id = (await Ok(next, "queue.pending")).GetProperty("items")[0].GetProperty("id").GetString();
        await Ok(next, "queue.resume", new { id });
        for (var i = 0; i < 6000 && ran.IsEmpty; i++) await Task.Delay(10);

        var sent = Assert.IsType<ChatsRelocateRequest>(Assert.Single(ran));
        Assert.Equal(@"D:\right here", sent.Folder);
        Assert.Equal(["local_1", "local_2"], sent.Items.Select(i => i.ChatId));
    }

    [Fact]
    public async Task RunOfAnItemWhoseProfileIsStillOpenWaitsAndStaysSaved()
    {
        await Ok(Start(), "queue.add", Storage());
        var next = Start();

        await Ok(next, "queue.resume", new { id = (string?)null });

        Assert.Equal("waiting", (await Ok(next, "queue.list")).GetProperty("items")[0].GetProperty("state").GetString());
        Assert.Single(Store.Load().Items);
        Assert.Empty(ran);
    }

    [Fact]
    public async Task DiscardRemovesItFromTheFileAndNothingRuns()
    {
        await Ok(Start(), "queue.add", Storage());
        Quit();
        open = false;
        var next = Start();

        var dropped = await Ok(next, "queue.discard", new { id = (string?)null });
        await Task.Delay(200);

        Assert.Equal(1, dropped.GetProperty("count").GetInt32());
        Assert.False(File.Exists(Store.Path));
        Assert.Empty(ran);
    }

    [Fact]
    public async Task ASavedItemThatCannotBeReadIsDroppedWithAMessageAndTheRestStaysOffered()
    {
        await Ok(Start(), "queue.add", Storage());
        var kept = Store.Load().Items;
        Store.Save([.. kept, new("bad", "Broken", [Work], DateTime.UtcNow, JsonDocument.Parse("{\"title\":5}").RootElement.Deserialize<System.Text.Json.Nodes.JsonNode>()!)]);
        Quit();
        open = false;
        var next = Start();

        var result = await Ok(next, "queue.resume", new { id = "bad" });

        Assert.Equal(0, result.GetProperty("queued").GetInt32());
        Assert.Contains("Broken", result.GetProperty("refused")[0].GetString());
        Assert.Equal(["Delete 1 chat"], Store.Load().Items.Select(i => i.Title));
    }
}
