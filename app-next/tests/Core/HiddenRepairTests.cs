using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-57B: one step repairs every chat of a profile hidden by the old link, each under the chat that link
/// names.</summary>
public sealed class HiddenRepairTests : IDisposable
{
    private const string Loop = "A chat cannot go under itself or under one of its own child sessions.";
    private readonly ChatPipelineFixture f = new();

    public void Dispose() => f.Dispose();

    private Task<BatchPlan> PlanAsync() => f.Pipeline.BatchPlanAsync([new ChatStep("r", "repair-hidden", [], ProfileId: "A")]);

    private void Add(string chat, string members)
    {
        var file = f.Record("A", chat);
        File.WriteAllText(file, File.ReadAllText(file)[..^1] + members + "}");
    }

    // a link as Claude Desktop makes it, with a taskId
    private void StartedByDesktop(string chat, string by) =>
        Add(chat, $",\"spawnedFrom\":{{\"sessionId\":\"{by}\",\"sideSession\":true,\"taskId\":\"task_1\"}}");

    private IEnumerable<string> RecordsChangedSince(SortedDictionary<string, string> before) => f.Files()
        .Where(p => !before.TryGetValue(p.Key, out var text) || text != p.Value)
        .Select(p => Path.GetFileNameWithoutExtension(p.Key)).Where(name => name.StartsWith("local_", StringComparison.Ordinal))
        .Order(StringComparer.Ordinal);

    [Fact]
    public async Task EveryHiddenChatOfTheProfileIsPutUnderTheChatItsOldLinkNames()
    {
        var made = f.Chat("A", "made", 90);
        var shelved = f.Chat("A", "shelved", 80, made);
        Add(shelved, ",\"isArchived\":true");
        var under = f.Chat("A", "under", 70, shelved);
        var orphan = f.Chat("A", "orphan", 60, "local_gone");
        var one = f.Chat("A", "one", 50);
        var two = f.Chat("A", "two", 40);
        StartedByDesktop(one, two);
        StartedByDesktop(two, one);
        var below = f.Chat("A", "below", 30, one);
        // this old link is itself a side of a loop
        var ring = f.Chat("A", "ring", 20, "local_back");
        var back = f.Chat("A", "back", 10);
        StartedByDesktop(back, ring);
        var before = f.Files();

        var plan = await PlanAsync();

        const string cycle = "Its parent one and two name each other as parent: choose which goes under which";
        Assert.Equal(new[]
        {
            (below, "would-do", cycle), (orphan, "skipped", "parent-gone"), (ring, "skipped", Loop),
            (shelved, "would-do", ""), (under, "would-do", ""),
        }, plan.Rows.OrderBy(r => r.ChatId, StringComparer.Ordinal).Select(r => (r.ChatId, r.Status, r.Reason)));
        Assert.All(plan.Rows, r => Assert.Equal("reparent", r.Kind));

        var result = await f.Pipeline.BatchApplyAsync(plan);

        Assert.Equal(3, result.Rows.Count(r => r.Status == "done"));
        Assert.Equal([below, shelved, under], RecordsChangedSince(before));
        var record = File.ReadAllText(f.Record("A", shelved));
        Assert.Contains(",\"isArchived\":true,\"displayParentSessionId\":\"" + made + "\"}", record);
        Assert.DoesNotContain("spawnedFrom", record);
        Assert.Equal((one, shelved), (f.ParentOf("A", below), f.ParentOf("A", under)));
    }

    [Fact]
    public async Task AChatPlacedSinceStaysWhereItWasPut()
    {
        var made = f.Chat("A", "made", 30);
        var other = f.Chat("A", "other", 20);
        var chat = f.Chat("A", "chat", 10, made);
        Add(chat, $",\"lineageDetached\":true,\"lineageDetachedBy\":\"user\",\"displayParentSessionId\":\"{other}\"");

        await f.Pipeline.BatchApplyAsync(await PlanAsync());

        Assert.DoesNotContain("spawnedFrom", File.ReadAllText(f.Record("A", chat)));
        Assert.Equal(other, f.ParentOf("A", chat));
    }

    [Fact]
    public async Task ADetachedChatIsRepairedAtTheTopLevel()
    {
        var chat = f.Chat("A", "chat", 10, f.Chat("A", "made", 30));
        Add(chat, ",\"lineageDetached\":true,\"lineageDetachedBy\":\"user\"");

        var result = await f.Pipeline.BatchApplyAsync(await PlanAsync());

        Assert.Equal(("done", ""), (Assert.Single(result.Rows).Status, result.Rows[0].Result));
        var record = File.ReadAllText(f.Record("A", chat));
        Assert.DoesNotContain("spawnedFrom", record);
        Assert.DoesNotContain("displayParentSessionId", record);
        Assert.Equal("", f.ParentOf("A", chat));
    }

    [Fact]
    public async Task AProfileWithNoHiddenChatHasNothingToRepair()
    {
        var made = f.Chat("A", "made", 30);
        var fine = f.Chat("A", "fine", 20);
        StartedByDesktop(fine, made);
        f.Open.Add("A");

        var plan = await PlanAsync();

        Assert.Empty(plan.Rows);
        Assert.Empty(plan.WillRestart);
    }

    [Fact]
    public async Task ARecordIsBackedUpBeforeItIsRewritten()
    {
        var chat = f.Chat("A", "chat", 10, f.Chat("A", "made", 30));
        var original = File.ReadAllText(f.Record("A", chat));

        await f.Pipeline.BatchApplyAsync(await PlanAsync());

        var copy = Assert.Single(Directory.GetFiles(Path.Combine(f.Temp.Path, "switcher", "backups"), "*" + chat + ".json", SearchOption.AllDirectories));
        Assert.Equal(original, File.ReadAllText(copy));
        Assert.NotEqual(original, File.ReadAllText(f.Record("A", chat)));
    }

    [Fact]
    public async Task NothingIsWrittenWhileTheProfileStaysOpen()
    {
        f.Chat("A", "chat", 10, f.Chat("A", "made", 30));
        f.Open.Add("A");
        f.WillNotQuit.Add("A");
        var before = f.Files();

        var plan = await PlanAsync();
        var result = await f.Pipeline.BatchApplyAsync(plan);

        Assert.Equal(["A"], plan.WillRestart);
        Assert.Equal("did-not-quit", Assert.Single(result.Rows).Reason);
        Assert.Equal(before, f.Files());
    }
}
