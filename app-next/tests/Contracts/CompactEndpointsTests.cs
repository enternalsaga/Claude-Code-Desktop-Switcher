using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>UI-50B: compaction through the bridge. Real WOF calls on files of a temp folder only.</summary>
public sealed class CompactEndpointsTests : IDisposable
{
    private const string Id = "99999999-2222-3333-4444-555555555555", Key = "claude:" + Id;
    private readonly TempFolder temp = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;
    private readonly HeldScan held = new(), chats = new();
    private readonly string transcript;
    private StorageRunning running = new();

    public CompactEndpointsTests()
    {
        transcript = temp.Write($@"projects\D--p\{Id}.jsonl",
            string.Concat(Enumerable.Repeat("""{"type":"user","cwd":"D:\\work\\proj","message":{"role":"user","content":"hi"}}""" + "\n", 3000)));
        File.SetLastWriteTimeUtc(transcript, DateTime.UtcNow.AddDays(-40));
        calls = new Dispatcher(new WriteGate(() => false), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        StorageWriteEndpoints.Register(calls, () => new StorageWriteContext(
            Roots, Path.Combine(temp.Path, "switcher", "storage-cache.json"), Path.Combine(temp.Path, "switcher", "work"),
            new SettingsStore(Path.Combine(temp.Path, "settings.json")),
            () => new StorageMachine(StorageGuard.IsLocked, _ => null, _ => throw new InvalidOperationException("nothing is deleted")),
            () => running, () => null, () => [], () => false, () => [], (_, _, _, _) => "", _ => new Dictionary<string, string>(), _ => { })
        { Held = held, Chats = chats });
    }

    public void Dispose() => temp.Dispose();

    private StorageRoots Roots() => new(Path.Combine(temp.Path, "projects"), [], [], []);

    private void Scan() => held.Keep(StorageInventory.Get(Roots()));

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

    private static string[] Strings(JsonElement e, string name) => e.GetProperty(name).EnumerateArray().Select(x => x.GetString()!).ToArray();

    [Fact]
    public async Task TheScannedChatIsPreviewedCompactedAndUncompacted()
    {
        Scan();
        var logical = new FileInfo(transcript).Length;

        var plan = await Job("storage.compact.plan", new { keys = new[] { Key, "claude:gone" }, compress = true });
        Assert.Equal([Key], Strings(plan, "keys"));
        Assert.Equal(2, plan.GetProperty("chats").GetInt32());
        Assert.Equal(logical, plan.GetProperty("logicalBytes").GetInt64());
        Assert.Equal("claude:gone", Assert.Single(plan.GetProperty("skipped").EnumerateArray()).GetProperty("path").GetString());
        Assert.False(StorageCompact.IsCompacted(transcript));
        Assert.Empty(Strings(await Job("storage.compact.state", new { keys = new[] { Key } }), "compacted"));

        var run = await Job("storage.compact.apply", new { keys = new[] { Key }, compress = true, chats = false });
        Assert.True(run.GetProperty("afterBytes").GetInt64() < run.GetProperty("beforeBytes").GetInt64());
        Assert.True(StorageCompact.IsCompacted(transcript));
        Assert.Equal([Key], Strings(await Job("storage.compact.state", new { keys = new[] { Key } }), "compacted"));

        await Job("storage.compact.apply", new { keys = new[] { Key }, compress = false, chats = false });
        Assert.False(StorageCompact.IsCompacted(transcript));
    }

    [Fact]
    public async Task AChatOfAListNeedsNoScanAndARecentOneIsSkipped()
    {
        var pick = new { harness = "claude", profileId = "", chatId = Id, title = "alone" };
        File.SetLastWriteTimeUtc(transcript, DateTime.UtcNow.AddDays(-2));

        var plan = await Job("storage.chats.compact.plan", new { chats = new[] { pick }, compress = true });
        Assert.Empty(Strings(plan, "keys"));
        Assert.Equal(1, plan.GetProperty("recent").GetInt32());

        File.SetLastWriteTimeUtc(transcript, DateTime.UtcNow.AddDays(-40));
        plan = await Job("storage.chats.compact.plan", new { chats = new[] { pick }, compress = true });
        await Job("storage.compact.apply", new { keys = Strings(plan, "keys"), compress = true, chats = true });
        Assert.True(StorageCompact.IsCompacted(transcript));
    }
}
