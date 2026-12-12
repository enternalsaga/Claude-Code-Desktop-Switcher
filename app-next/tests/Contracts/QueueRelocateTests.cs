using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>UI-47B: a relocate waits for its profiles to close and then runs the button's own call, with every guard asked again.</summary>
public sealed class QueueRelocateTests : IDisposable
{
    private readonly ChatPipelineFixture f = new();
    private readonly Dispatcher calls = new(new WriteGate(() => false), _ => { });
    private readonly TaskCompletionSource closed = new();
    private readonly ConcurrentQueue<object> codexRan = new();

    public QueueRelocateTests()
    {
        ChatOpsEndpoints.Register(calls, () => f.Pipeline, () => []);
        calls.Handle<CodexChatsRelocateRequest, CodexRelocateResult>(r =>
        {
            codexRan.Enqueue(r);
            return Task.FromResult(new CodexRelocateResult(r.Items.Select(i => new CodexRelocateRow(i.ProfileId, i.ChatId, "done")).ToList()));
        });
        QueueEndpoints.Register(calls, p => f.Check(Path.Combine(f.Temp.Path, p.Id)), _ => closed.Task, (_, _) => Task.CompletedTask);
    }

    public void Dispose() => f.Dispose();

    private string Gone => Path.Combine(f.Temp.Path, "moved-away", "proj");
    private string Here => Directory.CreateDirectory(Path.Combine(f.Temp.Path, "right-here")).FullName;

    private async Task<JsonElement> Ok(string method, object parameters)
    {
        var reply = JsonDocument.Parse((await calls.DispatchAsync(JsonSerializer.Serialize(new { id = 1, method, @params = parameters }, BridgeJson.Options)))!).RootElement.Clone();
        Assert.True(reply.GetProperty("ok").GetBoolean(), reply.ToString());
        return reply.GetProperty("result");
    }

    // the same chat in A and in B, its folder gone
    private string TwoRecords()
    {
        var id = f.Chat("A", "one", 1000);
        var text = File.ReadAllText(f.Record("A", id)).Replace("D:\\\\p", Gone.Replace("\\", "\\\\"));
        File.WriteAllText(f.Record("A", id), text);
        File.WriteAllText(f.Record("B", id), text);
        return id;
    }

    private Task<JsonElement> Add(string harness, IEnumerable<RelocateItem> items, string folder) =>
        Ok("queue.add", new { title = "Relocate", profiles = Array.Empty<QueueProfile>(), relocate = new QueueRelocate(harness, items.ToList(), folder) });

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

    [Fact]
    public async Task TheHostWorksOutWhatARelocateWaitsFor_ClaudeAcrossTwoProfilesAndCodexAsOne()
    {
        var id = TwoRecords();
        f.Open.UnionWith(["A", "B"]);

        await Add("claude", [new RelocateItem("A", id)], Here);
        await Add("codex", [new RelocateItem("h", "t1"), new RelocateItem("h", "t2")], Here);

        var items = (await Ok("queue.list", new { })).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["A", "B"], items[0].GetProperty("profiles").EnumerateArray().Select(p => p.GetProperty("id").GetString()).Order());
        var codex = Assert.Single(items[1].GetProperty("profiles").EnumerateArray());
        Assert.Equal(("codex", "h"), (codex.GetProperty("harness").GetString(), codex.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task ARelocateWaitsThenWritesEveryRecordWhenTheProfilesHaveClosed()
    {
        var id = TwoRecords();
        f.Open.UnionWith(["A", "B"]);
        var folder = Here;
        await Add("claude", [new RelocateItem("A", id)], folder);
        Assert.Equal(Gone, ChatHead.Read(f.Record("A", id))!.FirstValue("cwd"));

        f.Open.Clear();
        closed.SetResult();
        var item = await Ended();

        Assert.Equal("done", item.GetProperty("state").GetString());
        Assert.Equal("done", item.GetProperty("relocate").GetProperty("rows")[0].GetProperty("status").GetString());
        Assert.Equal(folder, ChatHead.Read(f.Record("A", id))!.FirstValue("cwd"));
        Assert.Equal(folder, ChatHead.Read(f.Record("B", id))!.FirstValue("cwd"));
    }

    [Fact]
    public async Task AQueuedRelocateOfALivingChatKeepsItsOldFolderForUndo()
    {
        var id = TwoRecords();
        Directory.CreateDirectory(Gone);
        f.Open.Add("A");
        await Add("claude", [new RelocateItem("A", id)], Here);

        f.Open.Clear();
        closed.SetResult();
        var item = await Ended();

        Assert.Equal("done", item.GetProperty("state").GetString());
        Assert.Equal(Gone, item.GetProperty("relocate").GetProperty("rows")[0].GetProperty("oldFolder").GetString());
    }

    [Fact]
    public async Task AFolderThatBecameTheChatsOwnBeforeTheRunIsRefused()
    {
        var id = TwoRecords();
        f.Open.Add("A");
        await Add("claude", [new RelocateItem("A", id)], Here);

        // moved there by hand while the item waited
        File.WriteAllText(f.Record("A", id), File.ReadAllText(f.Record("A", id)).Replace(Gone.Replace("\\", "\\\\"), Here.Replace("\\", "\\\\")));
        File.WriteAllText(f.Record("B", id), File.ReadAllText(f.Record("A", id)));
        f.Open.Clear();
        closed.SetResult();
        var item = await Ended();

        Assert.Equal("failed", item.GetProperty("state").GetString());
        var row = item.GetProperty("relocate").GetProperty("rows")[0];
        Assert.Equal(("skipped", "same-folder"), (row.GetProperty("status").GetString(), row.GetProperty("reason").GetString()));
        Assert.Equal(Here, ChatHead.Read(f.Record("A", id))!.FirstValue("cwd"));
    }

    [Fact]
    public async Task ACodexRelocateRunsTheCodexCallWithItsFolder()
    {
        f.Open.Add("h");
        var folder = Here;
        await Add("codex", [new RelocateItem("h", "t1")], folder);

        f.Open.Clear();
        closed.SetResult();
        var item = await Ended();

        Assert.Equal("done", item.GetProperty("state").GetString());
        var ran = Assert.IsType<CodexChatsRelocateRequest>(Assert.Single(codexRan));
        Assert.Equal((folder, "t1"), (ran.Folder, ran.Items[0].ChatId));
    }
}
