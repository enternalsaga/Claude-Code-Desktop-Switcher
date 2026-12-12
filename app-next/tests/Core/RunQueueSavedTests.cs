using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-44: the queue kept in a file. Every test works in its own temp folder.</summary>
public sealed class RunQueueSavedTests : IDisposable
{
    private static readonly QueueProfile Work = new("claude", "work", "Work");
    private readonly TempFolder tmp = new();
    private readonly ConcurrentDictionary<string, int> open = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource> processes = new();
    private readonly List<string> ran = [];
    private readonly WriteLock writes = new();

    private string File_ => Path.Combine(tmp.Path, "data", "queue.json");

    private QueueStore Store => new(File_);

    private RunQueue Make() => new(
        p => open.TryGetValue(p.Id, out var pid) ? new IdleResult(false, [pid], "running") : new IdleResult(true, [], ""),
        pid => processes.GetOrAdd(pid, _ => new TaskCompletionSource()).Task,
        (_, _) => Task.CompletedTask, writes, Store);

    private void Close(string profile)
    {
        var pid = open[profile];
        open.TryRemove(profile, out _);
        processes.GetOrAdd(pid, _ => new TaskCompletionSource()).SetResult();
    }

    private Func<CancellationToken, Task<QueueOutcome>> Say(string name) => _ =>
    {
        lock (ran) ran.Add(name);
        return Task.FromResult(new QueueOutcome(true, name));
    };

    private static JsonNode Payload(string kind) => new JsonObject { [kind] = new JsonObject { ["chats"] = new JsonArray("c1", "c2") } };

    private static Task Until(Func<bool> done) => TestWait.Until(done);

    public void Dispose() => tmp.Dispose();

    [Fact]
    public void EveryKindOfPayloadComeBackFromTheFileWithTheirOwnQueuedTime()
    {
        var at = new DateTime(2026, 12, 1, 8, 30, 15, DateTimeKind.Utc).AddTicks(1234);
        var items = new[] { "plan", "rename", "storage", "relocate" }
            .Select((kind, i) => new SavedQueueItem($"id{i}", $"t {kind}", [Work, new("codex", "home", "Home")], at.AddMinutes(i), Payload(kind))).ToList();

        Store.Save(items);
        var (loaded, note) = Store.Load();

        Assert.Null(note);
        Assert.Equal(items.Select(i => (i.Id, i.Title, i.QueuedAt)), loaded.Select(i => (i.Id, i.Title, i.QueuedAt)));
        Assert.Equal(items.Select(i => i.Payload.ToJsonString()), loaded.Select(i => i.Payload.ToJsonString()));
        Assert.Equal([Work, new("codex", "home", "Home")], loaded[1].Profiles);
    }

    [Fact]
    public void ASaveSwapsInWholeAndLeavesNoTempFileAndAnEmptyListRemovesTheFile()
    {
        var store = Store;
        store.Save([new("a", "first", [Work], DateTime.UtcNow, Payload("plan"))]);
        store.Save([new("b", "second", [Work], DateTime.UtcNow, Payload("rename"))]);

        Assert.Equal(["b"], store.Load().Items.Select(i => i.Id));
        Assert.Equal([File_], Directory.GetFiles(Path.GetDirectoryName(File_)!));

        store.Save([]);
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public async Task AWaitingItemIsInTheFileUntilItStartsOrIsCancelled()
    {
        open["work"] = 7;
        var queue = Make();
        var kept = queue.Add("kept", [Work], Say("kept"), Payload("plan"));
        var gone = queue.Add("gone", [Work], Say("gone"), Payload("storage"));
        Assert.Equal(["kept", "gone"], Store.Load().Items.Select(i => i.Title));

        queue.Cancel(gone);
        Assert.Equal(["kept"], Store.Load().Items.Select(i => i.Title));

        Close("work");
        await Until(() => queue.Items.Single().State == "done");
        Assert.False(File.Exists(File_));
        Assert.Equal(kept, queue.Items.Single().Id);
    }

    [Fact]
    public async Task ItemsWithNoPayloadAreNotKept()
    {
        var queue = Make();
        queue.Add("plain", [Work], Say("plain"));
        await Until(() => queue.Items.Single().State == "done");

        Assert.False(File.Exists(File_));
    }

    [Fact]
    public async Task TheStartOfALaterRunOffersWhatWaitedAndRunsNothingUntilAnswered()
    {
        open["work"] = 7;
        var at = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        var first = Make();
        first.Add("old", [Work], Say("old"), Payload("rename"), queuedAt: at);
        first.Pause(); // Windows ends the session; the profile closes with it
        Close("work");
        await Task.Delay(100);
        Assert.Empty(ran);
        // the first process is gone with its queue, as at a restart; the file stays
        Assert.Single(Store.Load().Items);

        var next = Make();
        var offered = next.Pending.Single();
        await Task.Delay(100);

        Assert.Equal(("old", at), (offered.Title, offered.QueuedAt));
        Assert.Empty(next.Items);
        Assert.Single(Store.Load().Items);
    }

    [Fact]
    public void DiscardTakesItOutOfTheFileAndAnItemAddedBeforeTheAnswerDoesNotLoseTheOthers()
    {
        open["work"] = 7;
        Store.Save([new("a", "a", [Work], DateTime.UtcNow, Payload("plan")), new("b", "b", [Work], DateTime.UtcNow, Payload("plan"))]);
        var queue = Make();

        queue.Add("new", [Work], Say("new"), Payload("rename")); // before the dialog was answered
        Assert.Equal(["a", "b", "new"], Store.Load().Items.Select(i => i.Title));

        Assert.Equal(1, queue.Discard("a"));
        Assert.Equal(["b", "new"], Store.Load().Items.Select(i => i.Title));
        Assert.Equal(1, queue.Discard("b"));
        Assert.Equal(["new"], Store.Load().Items.Select(i => i.Title));
    }

    [Fact]
    public async Task ARunWithTheSessionEndingNeverStartsAndTheFileKeepsTheItem()
    {
        open["work"] = 7;
        var queue = Make();
        queue.Add("later", [Work], Say("later"), Payload("plan"));

        queue.Pause();
        Close("work"); // closed by the shutdown
        await Task.Delay(300);

        Assert.Empty(ran);
        Assert.Equal("waiting", queue.Items.Single().State);
        Assert.Equal(["later"], Store.Load().Items.Select(i => i.Title));
        // an item added after the pause does not start either, even with its profile closed
        queue.Add("after", [Work], Say("after"), Payload("plan"));
        await Task.Delay(300);
        Assert.Empty(ran);
    }

    [Theory]
    [InlineData("{ this is not json")]
    [InlineData("{\"version\":99,\"items\":[]}")]
    [InlineData("{\"version\":1,\"items\":[{\"id\":\"a\"}]}")]
    public void AFileThatCannotBeReadIsMovedAsideAndNeverActedOn(string text)
    {
        tmp.Write(Path.Combine("data", "queue.json"), text);
        var queue = Make();

        Assert.Empty(queue.Pending);

        Assert.NotNull(queue.Note);
        Assert.False(File.Exists(File_));
        var aside = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(File_)!));
        Assert.Contains("unreadable", aside);
        Assert.Equal(text, File.ReadAllText(aside));
    }
}
