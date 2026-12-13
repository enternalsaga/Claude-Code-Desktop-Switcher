using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>UI-48: a chat with a path too long for the Recycle Bin, over the bridge. Every folder and the quarantine root are temp ones.</summary>
public sealed class QuarantineEndpointsTests : IDisposable
{
    private const string Cli = "99999999-2222-3333-4444-555555555555", Key = "claude:" + Cli;
    private readonly TempFolder temp = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;
    private readonly QuarantineStore store;
    private readonly string transcript, deep;
    private StorageRunning running = new();
    private readonly HeldScan held = new(), chats = new();
    private readonly DateTimeOffset now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    public QuarantineEndpointsTests()
    {
        transcript = temp.Write($@"projects\D--p\{Cli}.jsonl", """{"type":"user","cwd":"D:\\p","message":{"role":"user","content":"hi"}}""" + "\n");
        var record = temp.Write(@"work\acc\org\local_1.json", $$"""{"cliSessionId":"{{Cli}}","title":"watch","cwd":"D:\\p","priorCliSessionIds":[]}""");
        var folder = Path.Combine(temp.Path, "projects", "D--p", Cli, new string('d', 120), new string('e', 120));
        Directory.CreateDirectory(folder);
        deep = Path.Combine(folder, "custom-title.json");
        File.WriteAllText(deep, "{}");
        foreach (var file in new[] { transcript, record, deep }) File.SetLastWriteTimeUtc(file, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));

        var root = Path.Combine(temp.Path, "q", QuarantineStore.FolderName);
        store = new QuarantineStore(new(_ => root, () => [root], QuarantineStore.VolumeSerialOf, () => [], () => now, _ => { }));
        calls = new Dispatcher(new WriteGate(() => false), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        StorageWriteEndpoints.Register(calls, () => new StorageWriteContext(
            () => new(Path.Combine(temp.Path, "projects"), [new("Work", "Work", Path.Combine(temp.Path, "work"), false)], [], []),
            Path.Combine(temp.Path, "switcher", "storage-cache.json"), Path.Combine(temp.Path, "switcher", "work"),
            new SettingsStore(Path.Combine(temp.Path, "settings.json")),
            () => new StorageMachine(_ => false, _ => new StorageVolume(DriveType.Fixed, false, 0, 100_000),
                _ => throw new InvalidOperationException("nothing of a long chat goes to the bin"), Clock: () => now) { Quarantine = store },
            () => running, () => null, () => [], () => false, () => [], (_, _, _, _) => "", _ => new Dictionary<string, string>(), _ => { }) { Held = held, Chats = chats });
    }

    public void Dispose() => temp.Dispose();

    private async Task<JsonElement> Call(string method, object parameters)
    {
        var reply = JsonDocument.Parse((await calls.DispatchAsync(JsonSerializer.Serialize(new { id = 1, method, @params = parameters })))!).RootElement;
        Assert.True(reply.GetProperty("ok").GetBoolean(), reply.ToString());
        return reply.GetProperty("result");
    }

    private async Task<JsonElement> Job(string method, object parameters)
    {
        await Call(method, parameters);
        while (posted.TryTake(out var message, TimeSpan.FromSeconds(30)))
            if (message.GetProperty("event").GetString() == "job.done")
            {
                var data = message.GetProperty("data");
                Assert.True(data.GetProperty("ok").GetBoolean(), data.ToString());
                return data.GetProperty("result");
            }
        throw new TimeoutException("no job.done");
    }

    private static readonly object Mine = new { harness = "claude", profileId = "Work", chatId = "local_1", title = "watch" };

    // held by a version that still read Gemini CLI: listed and purged as before, never put back
    [Fact]
    public async Task WhatWasHeldOfGeminiCliCanBePurgedButNotRestored()
    {
        var old = temp.Write(@".gemini\tmp\project\chats\session-1.json", "{}");
        store.Move(store.NewBatch(), "old", "an old chat", [old]);

        var refused = await calls.DispatchAsync(JsonSerializer.Serialize(new { id = 1, method = "storage.quarantine.restore", @params = new { id = "old" } }));

        Assert.Contains("Gemini CLI is no longer supported", refused);
        Assert.False(File.Exists(old));
        var held = Assert.Single((await Call("storage.quarantine.list", new { })).GetProperty("rows").EnumerateArray());
        Assert.Equal("an old chat", held.GetProperty("title").GetString());
        var done = await Job("storage.quarantine.purge", new { confirm = "PURGE" });
        Assert.StartsWith("1 item deleted for good.", done.GetProperty("message").GetString());
    }

    [Fact]
    public async Task DeleteSaysQuarantineThenListsRestoresAndPurges()
    {
        var plan = await Job("storage.chats.plan", new { action = "delete", chats = new[] { Mine }, include = Array.Empty<string>() });
        var row = Assert.Single(plan.GetProperty("rows").EnumerateArray());
        Assert.Equal("Quarantine (purged after 14 days)", row.GetProperty("note").GetString());
        var text = plan.GetProperty("text").GetString()!;
        Assert.Contains("Items are permanently deleted after 14 days unless restored.", text);
        Assert.DoesNotContain("Recoverable from the Recycle Bin", text);
        Assert.True(File.Exists(deep));

        var applied = await Job("storage.chats.apply", new { action = "delete", keys = new[] { Key }, include = Array.Empty<string>() });
        var result = Assert.Single(applied.GetProperty("results").EnumerateArray());
        Assert.Equal(("done", $"Quarantined until {now.AddDays(14).ToLocalTime():yyyy-MM-dd}."),
            (result.GetProperty("status").GetString(), result.GetProperty("reason").GetString()));
        Assert.False(File.Exists(transcript));

        var held = Assert.Single((await Call("storage.quarantine.list", new { })).GetProperty("rows").EnumerateArray());
        Assert.Equal("watch", held.GetProperty("title").GetString());
        var id = held.GetProperty("id").GetString()!;

        // the chat's record is in a profile, so its open app refuses the restore
        running = new(Claude: ["Work"]);
        var refused = await calls.DispatchAsync(JsonSerializer.Serialize(new { id = 1, method = "storage.quarantine.restore", @params = new { id } }));
        Assert.Contains("close Work first", refused);
        running = new();
        await Call("storage.quarantine.restore", new { id });
        Assert.True(File.Exists(transcript) && File.Exists(deep));

        await Job("storage.chats.plan", new { action = "delete", chats = new[] { Mine }, include = Array.Empty<string>() });
        await Job("storage.chats.apply", new { action = "delete", keys = new[] { Key }, include = Array.Empty<string>() });
        var done = await Job("storage.quarantine.purge", new { confirm = "PURGE" });
        Assert.StartsWith("3 items deleted for good.", done.GetProperty("message").GetString());
        Assert.Empty((await Call("storage.quarantine.list", new { })).GetProperty("rows").EnumerateArray());
    }
}
