using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>Every folder is a temp one; the recycle bin, the running apps and the summary tool are doubles.</summary>
public sealed class StorageWriteEndpointsTests : IDisposable
{
    private const string Id = "11111111-2222-3333-4444-555555555555";
    private const string Key = "claude:" + Id;
    private static readonly string[] None = [];
    private readonly TempFolder temp = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;
    private readonly SettingsStore settings;
    private readonly string transcript;
    private readonly string archive;
    private readonly List<string> recycled = [];
    private readonly List<string> prompts = [];
    private readonly List<string> opened = [];
    private StorageRunning running = new();
    private DateTimeOffset now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private bool oldRunning;
    private readonly bool driveReady = false;
    private string otherMachine = "";
    private readonly HeldScan held = new();

    public StorageWriteEndpointsTests()
    {
        transcript = temp.Write($@"claude\projects\D--p\{Id}.jsonl",
            """{"type":"user","cwd":"D:\\work\\proj","timestamp":"2026-12-01T00:00:00Z","message":{"role":"user","content":"keep me safe"}}""" + "\n");
        File.SetLastWriteTimeUtc(transcript, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        archive = Path.Combine(temp.Path, "archive");
        settings = new SettingsStore(Path.Combine(temp.Path, "settings.json"));
        calls = new Dispatcher(new WriteGate(() => oldRunning), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        StorageWriteEndpoints.Register(calls, () => new StorageWriteContext(
            Roots,
            Path.Combine(temp.Path, "switcher", "storage-cache.json"), Path.Combine(temp.Path, "switcher", "work"), settings,
            () => new StorageMachine(_ => false, _ => new StorageVolume(DriveType.Fixed, false, 0, 100_000),
                path => { recycled.Add(path); File.Delete(path); }, Clock: () => now),
            () => running,
            () => ArchiveTargetSetting.Get(settings) is { } t ? new StorageStore(new LocalArchiveStore(t.Path, "this", () => now), "this", t.Kind) : null,
            Archives, () => driveReady, () => ["claude"],
            (_, prompt, _, _) => { prompts.Add(prompt); return "## Summary\nShort."; },
            _ => new Dictionary<string, string>(), opened.Add) { Held = held });
    }

    public void Dispose() => temp.Dispose();

    private IEnumerable<StorageArchiveList> Archives()
    {
        if (ArchiveTargetSetting.Get(settings) is not { Kind: "local" } t) yield break;
        yield return new("Local archives", _ => otherMachine.Length > 0 ? otherMachine : "local",
            () => new LocalArchiveStore(t.Path, "this").List(), () => new LocalArchiveStore(t.Path, "this"));
    }

    private StorageRoots Roots() => StorageInventory.Roots(Path.Combine(temp.Path, "claude"), [], [], []);

    // what the page's Scan button leaves behind for the actions
    private void Scan(bool stopped = false) => held.Keep(StorageInventory.Get(Roots()) with { Cancelled = stopped });

    private async Task<JsonElement> Send(string method, object parameters) => JsonDocument.Parse((await calls.DispatchAsync(JsonSerializer.Serialize(
        new { id = 1, method, @params = parameters })))!).RootElement;

    private async Task<JsonElement> Job(string method, object parameters)
    {
        var reply = await Send(method, parameters);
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

    private Task<JsonElement> Plan(string action, params string[] include)
    {
        Scan();
        return Job("storage.plan", new { action, keys = new[] { Key }, include });
    }

    private Task<(string Status, string Reason)> Apply(string action, params string[] include)
    {
        Scan();
        return ApplyHeld(action, include);
    }

    private async Task<(string Status, string Reason)> ApplyHeld(string action, params string[] include)
    {
        var result = Assert.Single((await Job("storage.apply", new { action, keys = new[] { Key }, include })).GetProperty("results").EnumerateArray());
        return (result.GetProperty("status").GetString()!, result.GetProperty("reason").GetString()!);
    }

    private void UseArchiveFolder() => ArchiveTargetSetting.Set(settings, "local", archive);

    private async Task<object> ArchivedRow(string action)
    {
        var row = new LocalArchiveStore(archive, "this").List().Single();
        await Task.Yield();
        return new { action, source = otherMachine.Length > 0 ? otherMachine : "local", key = row.Key, archivedAt = row.ArchivedAt };
    }

    [Fact]
    public async Task ThePlanAsksForAFolderBeforeTheFirstArchiveAndWritesNothing()
    {
        var plan = await Plan("archive");

        Assert.True(plan.GetProperty("needsTarget").GetBoolean());
        Assert.Contains("Archive 1 session", plan.GetProperty("text").GetString());
        Assert.True(File.Exists(transcript));
        Assert.False(Directory.Exists(archive));
    }

    [Fact]
    public async Task ASessionIsArchivedThenRestoredThenItsArchiveDeleted()
    {
        var set = await Send("storage.target.set", new { kind = "local", path = archive });
        Assert.Equal(archive, set.GetProperty("result").GetProperty("text").GetString());

        Assert.Equal("done", (await Apply("archive")).Status);
        Assert.False(File.Exists(transcript));

        var restored = await Job("storage.archived.apply", await ArchivedRow("restore"));
        Assert.Equal("done", restored.GetProperty("results")[0].GetProperty("status").GetString());
        Assert.True(File.Exists(transcript));

        // a restored archive of a local folder leaves the index, so archive again to have one to delete
        File.SetLastWriteTimeUtc(transcript, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        now = now.AddHours(1);
        Assert.Equal("done", (await Apply("archive")).Status);

        await Job("storage.archived.apply", await ArchivedRow("delete-archive"));
        Assert.Empty(new LocalArchiveStore(archive, "this").List());
        // the zip of the restored archive stays on disk; only its row left the index
        Assert.Single(Directory.GetFiles(archive, "*.zip", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task OnlyItsOwnMachineDeletesAnArchive()
    {
        UseArchiveFolder();
        await Apply("archive");
        otherMachine = "LAPTOP-2";

        var plan = await Job("storage.archived.plan", await ArchivedRow("delete-archive"));
        Assert.Equal(0, plan.GetProperty("rows").GetArrayLength());
        var reply = await Send("storage.archived.apply", await ArchivedRow("delete-archive"));
        Assert.True(reply.GetProperty("ok").GetBoolean());
        while (posted.TryTake(out var message, TimeSpan.FromSeconds(30)))
            if (message.GetProperty("event").GetString() == "job.done")
            {
                Assert.False(message.GetProperty("data").GetProperty("ok").GetBoolean());
                break;
            }
        Assert.Single(new LocalArchiveStore(archive, "this").List());
    }

    [Fact]
    public async Task DeleteSendsTheSessionToTheRecycleBin()
    {
        var plan = await Plan("delete");
        Assert.False(plan.GetProperty("needsTarget").GetBoolean());

        Assert.Equal("done", (await Apply("delete")).Status);
        Assert.Contains(transcript, recycled);
    }

    // the page's "recent" is a hint from the scan: apply looks again, whatever the plan said
    [Theory]
    [InlineData("archive")]
    [InlineData("delete")]
    [InlineData("trim")]
    [InlineData("summarize")]
    public async Task ApplyChecksTheSessionAgain(string action)
    {
        UseArchiveFolder();
        File.SetLastWriteTimeUtc(transcript, now.UtcDateTime.AddMinutes(-5));

        var (status, reason) = await Apply(action);

        // trim refuses this transcript for having nothing to cut before it asks the guard
        Assert.Equal("skipped", status);
        Assert.NotEmpty(reason);
        Assert.True(File.Exists(transcript));
        Assert.Empty(prompts);
    }

    [Fact]
    public async Task IncludeAnywayLetsARecentSessionThroughButNeverALiveOne()
    {
        File.SetLastWriteTimeUtc(transcript, now.UtcDateTime.AddMinutes(-5));
        running = new(CliCwds: [@"D:\work\proj"]);
        Assert.Equal("skipped", (await Apply("delete", Key)).Status);
        Assert.True(File.Exists(transcript));

        running = new();
        Assert.Equal("skipped", (await Apply("delete")).Status);
        Assert.Equal("done", (await Apply("delete", Key)).Status);
    }

    [Fact]
    public async Task SummarizeStatesTheProviderAndRunsOnlyOnApply()
    {
        UseArchiveFolder();

        var plan = await Plan("summarize");
        Assert.Contains("Anthropic", plan.GetProperty("text").GetString());
        Assert.Empty(prompts);

        Assert.Equal("done", (await Apply("summarize")).Status);
        Assert.Contains("keep me safe", Assert.Single(prompts));
        Assert.True(File.Exists(transcript));
    }

    [Fact]
    public async Task AnUnknownKeyIsSkippedNotGuessed()
    {
        Scan();
        var result = await Job("storage.apply", new { action = "delete", keys = new[] { "claude:gone" }, include = None });

        Assert.Equal("skipped", result.GetProperty("results")[0].GetProperty("status").GetString());
        Assert.True(File.Exists(transcript));
    }

    [Fact]
    public async Task ApplyAsksWhatRunsAgainAfterAPlan()
    {
        File.SetLastWriteTimeUtc(transcript, now.UtcDateTime.AddDays(-3));
        var plan = await Plan("delete", Key);
        Assert.Equal(Key, Assert.Single(plan.GetProperty("rows").EnumerateArray()).GetProperty("key").GetString());

        running = new(CliCwds: [@"D:\work\proj"]);

        Assert.Equal("skipped", (await ApplyHeld("delete", Key)).Status);
        Assert.True(File.Exists(transcript));
    }

    [Theory]
    [InlineData("storage.plan")]
    [InlineData("storage.apply")]
    public async Task WithoutAScanNothingIsLookedForAndTheUserIsAskedToScan(string method)
    {
        await Send(method, new { action = "delete", keys = new[] { Key }, include = None });

        while (posted.TryTake(out var message, TimeSpan.FromSeconds(30)))
            if (message.GetProperty("event").GetString() == "job.done")
            {
                var data = message.GetProperty("data");
                Assert.False(data.GetProperty("ok").GetBoolean());
                Assert.Contains("Scan first", data.ToString());
                Assert.True(File.Exists(transcript));
                return;
            }
        Assert.Fail("no job.done");
    }

    // a session made after the scan: a walk of every folder would find it, the held scan does not have it
    [Theory]
    [InlineData("clear")]
    [InlineData("delete")]
    [InlineData("archive")]
    [InlineData("trim")]
    public async Task APlanTakesTheRowFromTheHeldScan(string action)
    {
        const string Later = "99999999-2222-3333-4444-555555555555";
        Scan();
        temp.Write($@"claude\projects\D--p\{Later}.jsonl", "{}\n");

        var plan = await Job("storage.plan", new { action, keys = new[] { Key, "claude:" + Later }, include = None });

        var blocked = plan.GetProperty("blocked").EnumerateArray().ToDictionary(b => b.GetProperty("key").GetString()!, b => b.GetProperty("reason").GetString()!);
        Assert.Equal(StorageInventory.NoLongerThere, blocked["claude:" + Later]);
        Assert.NotEqual(StorageInventory.NoLongerThere, blocked.GetValueOrDefault(Key));
        Assert.NotEqual(StorageInventory.ChangedSinceScan, blocked.GetValueOrDefault(Key));
    }

    [Fact]
    public async Task ARowThatChangedSinceTheScanIsRefusedAndKept()
    {
        Scan();
        File.AppendAllText(transcript, "{}\n");

        Assert.Equal(("skipped", StorageInventory.ChangedSinceScan), await ApplyHeld("delete", Key));
        Assert.True(File.Exists(transcript));
        // not measured again for the user: that is the next Scan's
        Assert.Equal(("skipped", StorageInventory.ChangedSinceScan), await ApplyHeld("delete", Key));
    }

    [Fact]
    public async Task ARemovedRowLeavesTheHeldScan()
    {
        Assert.Equal("done", (await Apply("delete")).Status);

        Assert.Empty(held.Last!.Sessions);
    }

    [Fact]
    public async Task ThePlanSaysWhenItsScanWasStopped()
    {
        Scan(stopped: true);

        var plan = await Job("storage.plan", new { action = "delete", keys = new[] { Key }, include = None });

        Assert.Contains("from a scan that was stopped", plan.GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("storage.apply")]
    [InlineData("storage.archived.apply")]
    [InlineData("storage.target.set")]
    public async Task EveryWriteIsRefusedWhileTheOldSwitcherRuns(string method)
    {
        oldRunning = true;

        var reply = await Send(method, new { action = "delete", keys = new[] { Key }, include = None, source = "local", key = Key, archivedAt = "", kind = "local", path = archive });

        Assert.False(reply.GetProperty("ok").GetBoolean());
        Assert.Equal("old-switcher-running", reply.GetProperty("error").GetProperty("code").GetString());
        Assert.True(File.Exists(transcript));
    }

    [Theory]
    [InlineData("drive", "")]
    [InlineData("local", "relative")]
    public async Task ABadTargetIsRefused(string kind, string path)
    {
        var reply = await Send("storage.target.set", new { kind, path });

        Assert.False(reply.GetProperty("ok").GetBoolean());
        Assert.Null(ArchiveTargetSetting.Get(settings));
    }
}
