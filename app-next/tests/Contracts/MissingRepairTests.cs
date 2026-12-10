using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>missing.repair over the repair of a temp folder: no real profile is read or written.</summary>
public sealed class MissingRepairTests : IDisposable
{
    private readonly ChatPipelineFixture f = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;
    private readonly string lost;
    private bool oldRunning;

    public MissingRepairTests()
    {
        calls = new Dispatcher(new WriteGate(() => oldRunning), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        MissingEndpoints.Register(calls,
            (id, progress, cancel) => MissingChats.FindClaude(id, f.Root(id), new[] { f.Root("A"), f.Root("B") }, f.Home, ct: cancel),
            () => new ChatRepair(
                () => new[] { "A", "B" }.Select(id => new ChatProfile(id, id, Path.Combine(f.Temp.Path, id), f.Root(id), f.Store(id))).ToList(),
                f.Home, new SafeWriter(Path.Combine(f.Temp.Path, "switcher")), f));
        f.Chat("A", "kept", 10);
        File.Delete(f.Record("A", f.Chat("A", "lost", 20)));
        lost = Path.Combine(f.Home, "projects", "D--p", ChatPipelineFixture.CliOf("lost") + ".jsonl");
    }

    public void Dispose() => f.Dispose();

    private async Task<JsonElement> Send(params string[] paths) => JsonDocument.Parse((await calls.DispatchAsync(JsonSerializer.Serialize(
        new { id = 1, method = "missing.repair", @params = new { profileId = "A", paths } })))!).RootElement;

    private JsonElement Done()
    {
        while (posted.TryTake(out var message, TimeSpan.FromSeconds(10)))
            if (message.GetProperty("event").GetString() == "job.done") return message.GetProperty("data").GetProperty("result");
        throw new TimeoutException("no job.done");
    }

    private int Records() => Directory.GetFiles(f.Store("A"), "local_*.json").Length;

    [Fact]
    public async Task RepairCreatesTheRecordOfAPickedTranscriptOnly()
    {
        await Send();
        Assert.Equal(0, Done().GetProperty("rows").GetArrayLength());
        Assert.Equal(1, Records());

        await Send(lost, Path.Combine(f.Temp.Path, "not-a-transcript.jsonl"));
        var rows = Done().GetProperty("rows");
        Assert.Equal(1, rows.GetArrayLength());
        Assert.Equal("done", rows[0].GetProperty("status").GetString());
        Assert.Equal(2, Records());
    }

    [Fact]
    public async Task ARunningProfileAndTheOldSwitcherBothRefuse()
    {
        f.Open.Add("A");
        await Send(lost);
        Assert.Equal("profile-running", Done().GetProperty("refused").GetString());

        f.Open.Clear();
        oldRunning = true;
        Assert.False((await Send(lost)).GetProperty("ok").GetBoolean());
        Assert.Equal(1, Records());
    }
}
