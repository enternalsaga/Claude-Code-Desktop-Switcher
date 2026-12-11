using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>The write endpoints over the pipeline of a temp folder: no real profile, app or launcher is touched.</summary>
public sealed class ChatOpsTests : IDisposable
{
    private readonly ChatPipelineFixture f = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;
    private bool oldRunning;
    private IReadOnlyList<string> cliFolders = [];

    public ChatOpsTests()
    {
        calls = new Dispatcher(new WriteGate(() => oldRunning), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        ChatOpsEndpoints.Register(calls, () => f.Pipeline, () => cliFolders);
    }

    public void Dispose() => f.Dispose();

    private async Task<JsonElement> Send(string method, string parameters) =>
        JsonDocument.Parse((await calls.DispatchAsync($$"""{"id":1,"method":"{{method}}","params":{{parameters}}}"""))!).RootElement;

    private JsonElement Done()
    {
        while (posted.TryTake(out var message, TimeSpan.FromSeconds(10)))
            if (message.GetProperty("event").GetString() == "job.done") return message.GetProperty("data");
        throw new TimeoutException("no job.done");
    }

    private async Task<string> PlanMove(string id)
    {
        await Send("chats.pipeline.plan", $$"""{"steps":[{"stepId":"s1","kind":"move","chatIds":["{{id}}"],"profileId":"A","targetProfileId":"B"}]}""");
        return Done().GetProperty("result").GetRawText();
    }

    [Fact]
    public async Task APlanOnlyReadsAndWorksWhileTheOldSwitcherRuns()
    {
        var id = f.Chat("A", "one", 10);
        var before = f.Files();
        oldRunning = true;

        var row = JsonDocument.Parse(await PlanMove(id)).RootElement.GetProperty("rows")[0];

        Assert.Equal("would-do", row.GetProperty("status").GetString());
        Assert.Equal(before, f.Files());
    }

    [Fact]
    public async Task ApplyRunsTheApprovedPlanAndClosesAndReopensARunningTarget()
    {
        var id = f.Chat("A", "one", 10);
        f.Open.Add("B");
        var plan = await PlanMove(id);

        await Send("chats.pipeline.apply", $$"""{"plan":{{plan}}}""");
        var result = Done().GetProperty("result");

        Assert.Equal("done", result.GetProperty("rows")[0].GetProperty("status").GetString());
        Assert.True(File.Exists(f.Record("B", id)));
        Assert.Equal(["stop B", "launch B"], f.Events);
    }

    [Fact]
    public async Task ARenameReportsEveryRowAndAsksForTheCommandLineFolders()
    {
        var id = f.Chat("A", "one", 10);
        var items = $$"""{"items":[{"profileId":"A","chatId":"{{id}}","title":"New"}]}""";
        cliFolders = ["*"];
        var refused = (await Send("chats.rename", items)).GetProperty("result").GetProperty("rows")[0];
        cliFolders = [];
        var done = (await Send("chats.rename", items)).GetProperty("result").GetProperty("rows")[0];

        Assert.Equal("skipped", refused.GetProperty("status").GetString());
        Assert.Equal("done", done.GetProperty("status").GetString());
        Assert.Equal("New", ChatHead.Read(f.Record("A", id))!.FirstValue("title"));
    }

    [Fact]
    public async Task ARenameIsRefusedWhileTheOldSwitcherRuns()
    {
        oldRunning = true;

        var reply = await Send("chats.rename", """{"items":[]}""");

        Assert.Equal("old-switcher-running", reply.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task ApplyIsRefusedWhileTheOldSwitcherRuns()
    {
        oldRunning = true;

        var reply = await Send("chats.pipeline.apply", """{"plan":{"steps":[],"rows":[],"willRestart":[]}}""");

        Assert.Equal("old-switcher-running", reply.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(f.Events);
    }

    [Fact]
    public async Task AProfileReopenedByApplyGetsTheFollowUpOfALaunch()
    {
        var id = f.Chat("A", "one", 10);
        f.Open.Add("B");
        var started = new List<string>();
        var reopen = new ReopenLauncher(f, () => [new ProfileListItem("B", "B", Path.Combine(f.Temp.Path, "B"), false, null, null)],
            (profile, result) => started.Add($"{profile.Id}:{result.Status}"));
        var pipeline = f.Make(f.Archive, reopen);

        await pipeline.BatchApplyAsync(await pipeline.BatchPlanAsync([new ChatStep("s1", "move", [id], "A", "B")]));

        Assert.Equal(["B:started"], started);
    }

    [Theory]
    [InlineData("""{"kind":"local","path":"D:\\Archive\\"}""", @"D:\Archive")]
    [InlineData("""{"kind":"local","path":"\\\\nas\\chats"}""", @"\\nas\chats")]
    [InlineData("""{"kind":"local","path":"Archive"}""", null)]
    [InlineData("""{"kind":"drive","path":""}""", null)]
    [InlineData("\"D:\\\\Archive\"", null)]
    [InlineData("null", null)]
    public void MergedOriginalsGoToTheLocalArchiveFolderOfTheSettings(string setting, string? folder) =>
        Assert.Equal(folder, ChatOpsEndpoints.ArchiveFolder(JsonNode.Parse(setting)));
}
