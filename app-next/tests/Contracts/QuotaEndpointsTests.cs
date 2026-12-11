using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>quota.refresh over temp folders: no real profile is read, and nothing starts or calls anything.</summary>
public sealed class QuotaEndpointsTests : IDisposable
{
    private readonly TempFolder tmp = new();
    private readonly QuotaWatch watch = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;

    public QuotaEndpointsTests()
    {
        calls = new Dispatcher(new WriteGate(() => true), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        QuotaEndpoints.Register(calls, Find, watch);
    }

    public void Dispose()
    {
        watch.Dispose();
        tmp.Dispose();
    }

    private bool running = true;

    private (QuotaProfile, bool)? Find(string harness, string id) => id != "work" ? null : harness == "claude"
        ? (new QuotaProfile(id, UsageDirs: [Path.Combine(tmp.Path, "missing"), Folder]), running)
        : (new QuotaProfile(id, CodexHome: Path.Combine(tmp.Path, "codex")), running);

    private string Folder => Directory.CreateDirectory(Path.Combine(tmp.Path, "claude")).FullName;

    private void History(int minutesOld, int fiveHour)
    {
        var t = DateTimeOffset.UtcNow.AddMinutes(-minutesOld).ToUnixTimeMilliseconds();
        var file = Path.Combine(Folder, "plan-usage-history.json");
        File.WriteAllText(file + ".tmp", $$$"""{"version":2,"samples":[{"t":{{{t}}},"org":"o","u":{"fh":{{{fiveHour}}},"sd":40}}]}""");
        File.Move(file + ".tmp", file, overwrite: true);
    }

    private async Task<JsonElement> Refresh(string profileKey) => JsonDocument.Parse((await calls.DispatchAsync(
        JsonSerializer.Serialize(new { id = 1, method = "quota.refresh", @params = new { profileKey } })))!).RootElement;

    private static double FiveHour(JsonElement quota) => quota.GetProperty("fiveHour").GetProperty("usedPercent").GetDouble();

    [Fact]
    public async Task AStaleReadingAsksForTheTrayAndTheNextSampleIsPushed()
    {
        History(minutesOld: 60, fiveHour: 10);

        // reading is not a write: the old switcher running does not refuse it
        var answer = (await Refresh("claude|work")).GetProperty("result");

        Assert.True(answer.GetProperty("trayHint").GetBoolean());
        Assert.Equal(10, FiveHour(answer.GetProperty("quota")));
        Assert.Equal(1, watch.Armed);

        History(minutesOld: 0, fiveHour: 25);

        Assert.True(posted.TryTake(out var message, TimeSpan.FromSeconds(5)), "no quota.changed");
        Assert.Equal("quota.changed", message.GetProperty("event").GetString());
        Assert.Equal("claude|work", message.GetProperty("data").GetProperty("profileKey").GetString());
        Assert.Equal(25, FiveHour(message.GetProperty("data").GetProperty("quota")));
        Assert.False(posted.TryTake(out _, TimeSpan.FromMilliseconds(300)), "pushed twice");
        Assert.Equal(0, watch.Armed);
    }

    [Fact]
    public async Task AFreshReadingNeedsNoTray()
    {
        History(minutesOld: 1, fiveHour: 12);

        var answer = (await Refresh("claude|work")).GetProperty("result");

        Assert.False(answer.GetProperty("trayHint").GetBoolean());
        Assert.Equal(12, FiveHour(answer.GetProperty("quota")));
    }

    [Fact]
    public async Task AProfileWithoutASampleYetAsksForTheTray()
    {
        var answer = (await Refresh("claude|work")).GetProperty("result");

        Assert.True(answer.GetProperty("trayHint").GetBoolean());
        History(minutesOld: 0, fiveHour: 5);
        Assert.True(posted.TryTake(out var message, TimeSpan.FromSeconds(5)), "no quota.changed");
        Assert.Equal(5, FiveHour(message.GetProperty("data").GetProperty("quota")));
    }

    [Fact]
    public async Task AProfileThatIsNotRunningSaysSoAndIsNotWatched()
    {
        History(minutesOld: 60, fiveHour: 10);
        running = false;

        var answer = (await Refresh("claude|work")).GetProperty("result");

        Assert.False(answer.GetProperty("running").GetBoolean());
        Assert.True(answer.GetProperty("trayHint").GetBoolean());
        Assert.Equal(0, watch.Armed);
    }

    [Fact]
    public async Task CodexIsReadAgainWithoutAHintOrAWatch()
    {
        var answer = (await Refresh("codex|work")).GetProperty("result");

        Assert.False(answer.GetProperty("trayHint").GetBoolean());
        Assert.Equal("codex", answer.GetProperty("quota").GetProperty("harness").GetString());
        Assert.Equal(0, watch.Armed);
    }

    [Theory]
    [InlineData("claude|nobody")]
    [InlineData("agy|work")]
    [InlineData("work")]
    public async Task AnUnknownProfileIsRefused(string profileKey)
    {
        Assert.False((await Refresh(profileKey)).GetProperty("ok").GetBoolean());
        Assert.Equal(0, watch.Armed);
    }
}
