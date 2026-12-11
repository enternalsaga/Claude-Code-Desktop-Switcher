using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>UI-42A: the actions of the chat list. Every folder is a temp one; the recycle bin and the running apps are doubles.</summary>
public sealed class StorageChatsEndpointsTests : IDisposable
{
    private const string Cli = "99999999-2222-3333-4444-555555555555", Other = "88888888-2222-3333-4444-555555555555",
        Earlier = "77777777-2222-3333-4444-555555555555";
    private const string Key = "claude:" + Cli, OtherKey = "claude:" + Other;
    private const string Changed = "This session changed since the scan. Refresh and try again.";
    private const string Gone = "This session is no longer there. Refresh and try again.";
    private static readonly string[] None = [];
    private static readonly object Mine = new { harness = "claude", profileId = "Work", chatId = "local_1", title = "watch" };
    private static readonly object Theirs = new { harness = "claude", profileId = "", chatId = Other, title = "alone" };
    private readonly TempFolder temp = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;
    private readonly SettingsStore settings;
    private readonly HeldScan held = new(), chats = new();
    private readonly string transcript;
    private StorageRunning running = new();
    private DateTimeOffset now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private bool oldRunning;

    public StorageChatsEndpointsTests()
    {
        transcript = Transcript(Cli);
        Transcript(Other);
        Record(Cli);
        settings = new SettingsStore(Path.Combine(temp.Path, "settings.json"));
        calls = new Dispatcher(new WriteGate(() => oldRunning), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        StorageWriteEndpoints.Register(calls, () => new StorageWriteContext(
            Roots, Path.Combine(temp.Path, "switcher", "storage-cache.json"), Path.Combine(temp.Path, "switcher", "work"), settings,
            () => new StorageMachine(_ => false, _ => new StorageVolume(DriveType.Fixed, false, 0, 100_000), File.Delete, Clock: () => now),
            () => running, () => null, () => [], () => false, () => [], (_, _, _, _) => "", _ => new Dictionary<string, string>(), _ => { })
        { Held = held, Chats = chats });
    }

    public void Dispose() => temp.Dispose();

    private StorageRoots Roots() => new(Path.Combine(temp.Path, "projects"),
        [new("Work", "Work", Path.Combine(temp.Path, "work"), false), new("Home", "Home", Path.Combine(temp.Path, "home"), false)], [],
        [new StorageHome("ag", "Agy", Path.Combine(temp.Path, "agy"))]);

    [Fact]
    public async Task ArchivingAnAntigravityChatWarnsThatTheAppKeepsListingIt()
    {
        var db = temp.Write($@"agy\conversations\{Other}.db", "x");
        File.SetLastWriteTimeUtc(db, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        var row = new { harness = "agy", profileId = "ag", chatId = Other, title = "talk" };
        const string Warning = "Antigravity keeps listing an archived chat as \"Conversation unavailable\" until it is restored.";

        var archive = await Plan("archive", row);
        var delete = await Plan("delete", row);

        Assert.Single(Keys(archive, "rows"));
        Assert.Contains(Warning, archive.GetProperty("text").GetString());
        Assert.DoesNotContain(Warning, delete.GetProperty("text").GetString());
    }

    private string Transcript(string id, string slug = "D--p")
    {
        var path = temp.Write($@"projects\{slug}\{id}.jsonl", """{"type":"user","cwd":"D:\\work\\proj","message":{"role":"user","content":"hi"}}""" + "\n");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        return path;
    }

    private void Record(string cli, string prior = "", string name = "local_1", string profile = "work")
    {
        var path = temp.Write($@"{profile}\acc\org\{name}.json",
            $$"""{"cliSessionId":"{{cli}}","title":"watch","cwd":"D:\\work\\proj","priorCliSessionIds":[{{prior}}]}""");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
    }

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

    private Task<JsonElement> Plan(string action, params object[] rows) => Job("storage.chats.plan", new { action, chats = rows, include = None });

    private async Task<Dictionary<string, (string Status, string Reason)>> Apply(string action, params string[] keys) =>
        (await Job("storage.chats.apply", new { action, keys, include = None })).GetProperty("results").EnumerateArray().ToDictionary(
            r => r.GetProperty("key").GetString()!, r => (r.GetProperty("status").GetString()!, r.GetProperty("reason").GetString()!));

    private static string[] Keys(JsonElement plan, string list) =>
        plan.GetProperty(list).EnumerateArray().Select(r => r.GetProperty("key").GetString()!).ToArray();

    [Theory]
    [InlineData("delete", "none")]
    [InlineData("clear", "none")]
    [InlineData("archive", "none")]
    [InlineData("summarize", "none")]
    [InlineData("delete", "cli")]
    [InlineData("clear", "cli")]
    [InlineData("delete", "app")]
    [InlineData("archive", "app")]
    [InlineData("delete", "recent")]
    [InlineData("trim", "recent")]
    public async Task ThePlanIsTheOneStorageWouldMake(string action, string why)
    {
        if (why == "cli") running = new(CliCwds: [@"D:\work\proj"]);
        if (why == "app") running = new(Claude: ["Work"]);
        if (why == "recent") File.SetLastWriteTimeUtc(transcript, now.UtcDateTime.AddMinutes(-5));
        held.Keep(StorageInventory.Get(Roots()));

        var storage = await Job("storage.plan", new { action, keys = new[] { Key }, include = None });
        var chat = await Plan(action, Mine);

        Assert.Equal(storage.GetRawText(), chat.GetRawText());
        if (why != "none") Assert.Equal([Key], Keys(chat, "blocked"));
    }

    [Fact]
    public async Task AChatRowIsDeletedWithoutAScanAndStorageLearnsIt()
    {
        var plan = await Plan("delete", Mine);
        Assert.Equal([Key], Keys(plan, "rows"));
        Assert.Null(held.Last);
        held.Keep(StorageInventory.Get(Roots()));

        Assert.Equal("done", (await Apply("delete", Key))[Key].Status);

        Assert.False(File.Exists(transcript));
        Assert.DoesNotContain(held.Last!.Sessions, s => s.Key == Key);
        Assert.Empty(chats.Last!.Sessions);
    }

    [Theory]
    [InlineData("part")]
    [InlineData("new file")]
    [InlineData("prior id")]
    [InlineData("cliSessionId")]
    public async Task WhatChangedBetweenTheConfirmAndTheApplyRefusesTheRow(string change)
    {
        await Plan("delete", Mine);

        if (change == "part") File.AppendAllText(transcript, "{}\n");
        if (change == "new file") Transcript(Cli, "D--second");
        if (change == "prior id") Record(Cli, $"\"{Earlier}\"");
        if (change == "cliSessionId") Record(Earlier);

        Assert.Equal(("skipped", Changed), (await Apply("delete", Key))[Key]);
        Assert.True(File.Exists(transcript));
    }

    [Fact]
    public async Task ALaterPlanDoesNotDropAnEarlierOne()
    {
        await Plan("delete", Mine);
        await Plan("delete", Theirs);

        var results = await Apply("delete", Key);

        Assert.Equal("done", results[Key].Status);
        Assert.False(File.Exists(transcript));
    }

    [Fact]
    public async Task ALaterPlanOfAnotherChatDoesNotAcceptWhatChangedInThisOne()
    {
        await Plan("delete", Mine);
        Record(Cli, $"\"{Earlier}\"");
        await Plan("delete", Theirs);

        Assert.Equal(("skipped", Changed), (await Apply("delete", Key))[Key]);
    }

    [Fact]
    public async Task ARowThatIsGoneIsNamedInThePlanAndTheApply()
    {
        var plan = await Plan("delete", new { harness = "claude", profileId = "Work", chatId = "local_9", title = "Old one" }, Mine);

        var blocked = Assert.Single(plan.GetProperty("blocked").EnumerateArray());
        Assert.Equal(("Old one", Gone), (blocked.GetProperty("title").GetString(), blocked.GetProperty("reason").GetString()));
        Assert.Contains("- Old one: " + Gone, plan.GetProperty("text").GetString());
        Assert.Equal(("skipped", Gone), (await Apply("delete", "claude:local_9"))["claude:local_9"]);
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("archive")]
    [InlineData("clear")]
    public async Task TheConfirmNamesEveryProfileThatSharesTheChat(string action)
    {
        Record(Cli, name: "local_2", profile: "home");

        var plan = await Plan(action, Mine);

        Assert.Contains("Profiles affected: Home, Work.", plan.GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("clear")]
    [InlineData("summarize")]
    public async Task WhenEveryRowIsRefusedTheConfirmSaysOnlyWhy(string action)
    {
        running = new(Claude: ["Work"]);

        var plan = await Plan(action, Mine);

        Assert.Equal("Nothing can be done", plan.GetProperty("title").GetString());
        Assert.Empty(Keys(plan, "rows"));
        var reason = Assert.Single(plan.GetProperty("blocked").EnumerateArray()).GetProperty("reason").GetString()!;
        // clear lists its refused rows itself
        Assert.Equal(action == "clear" ? "" : "Left out:\n- watch: " + reason, plan.GetProperty("text").GetString());
        Assert.False(plan.GetProperty("needsTarget").GetBoolean());
    }

    [Fact]
    public async Task ApplyIsRefusedWhileTheOldSwitcherRuns()
    {
        await Plan("delete", Mine);
        oldRunning = true;

        var reply = await calls.DispatchAsync(JsonSerializer.Serialize(new { id = 1, method = "storage.chats.apply", @params = new { action = "delete", keys = new[] { Key }, include = None } }));

        Assert.Contains("old-switcher-running", reply);
        Assert.True(File.Exists(transcript));
    }
}
