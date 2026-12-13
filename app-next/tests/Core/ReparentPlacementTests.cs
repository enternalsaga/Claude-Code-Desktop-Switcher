using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-57: a re-parent is written as Claude Desktop writes the user's own placement (detach, "Nest under"), and the
/// reader gives back the parent that was asked for.</summary>
public sealed class ReparentPlacementTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("switcher-placement-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private const string Side = ",\"spawnedFrom\":{\"sessionId\":\"local_o\",\"sideSession\":true,\"title\":\"O\",\"taskId\":\"t1\"}";
    // the link an older SessionJanus wrote: no taskId
    private const string Ours = ",\"spawnedFrom\":{\"sessionId\":\"local_o\",\"sideSession\":true,\"title\":\"O\"}";
    private const string Task = ",\"spawnedFrom\":{\"sessionId\":\"local_o\"}";
    private const string Detached = ",\"lineageDetached\":true,\"lineageDetachedBy\":\"user\"";
    private const string ForkOfX = ",\"forkedFromSessionId\":\"local_x\"";
    private const string ForkOfP = ",\"forkedFromSessionId\":\"local_p\"";

    private static string Placed(string under) => $",\"displayParentSessionId\":\"{under}\"";

    private static string Chat(string links) => $"{{\"sessionId\":\"local_chat\",\"title\":\"chat\",\"lastActivityAt\":1{links},\"last\":1}}";

    // the written record keeps every other byte, and what is added goes to the end
    private static string Written(string kept, string added) => Chat(kept)[..^1] + added + "}";

    public static TheoryData<string, string, string, string> Placements => new()
    {
        // links before, the parent asked for, links that stay, what is added
        { Side, "local_p", Side, Detached + Placed("local_p") },
        { Side + Detached + Placed("local_x"), "local_p", Side, Detached + Placed("local_p") },
        { "", "local_p", "", Placed("local_p") },
        { Task, "local_p", Task, Placed("local_p") },
        { ForkOfX, "local_p", "", Placed("local_p") },
        { ForkOfP, "local_p", ForkOfP, Placed("local_p") },
        { Side + ForkOfX, "local_p", Side, Detached + Placed("local_p") },
        { Side + Detached + Placed("local_p"), "local_o", Side, "" },
        { Side + ForkOfX + Detached, "local_o", Side, "" },
        { Side, "", Side, Detached },
        { Side + Detached + Placed("local_p"), "", Side, Detached },
        { ForkOfX + Placed("local_p"), "", ForkOfX, Detached },
        { Task, "", Task, Detached },
        { Placed("local_p"), "", "", "" },
        { "", "", "", "" },
        // our old link hides the chat in Claude Desktop whatever else the record says: it goes, and the placement alone stays
        { Ours, "local_p", "", Placed("local_p") },
        { Ours, "local_o", "", Placed("local_o") },
        { Ours + Detached + Placed("local_p"), "local_o", "", Placed("local_o") },
        { Ours + ForkOfX + Detached, "local_p", "", Placed("local_p") },
        { Ours + ForkOfP, "local_p", ForkOfP, Placed("local_p") },
        { Ours, "", "", "" },
        { Ours + Detached + Placed("local_p"), "", "", "" },
        { Ours + ForkOfX, "", ForkOfX, Detached },
    };

    [Theory]
    [MemberData(nameof(Placements))]
    public void TheRecordSaysWhereTheUserPutTheChat(string before, string parent, string kept, string added) =>
        Assert.Equal(Written(kept, added), ChatParentText.Set(Chat(before), parent, "title"));

    [Theory]
    [MemberData(nameof(Placements))]
    public void TheReaderGivesTheParentThatWasAskedFor(string before, string parent, string kept, string added)
    {
        _ = (kept, added);
        foreach (var id in new[] { "local_o", "local_p", "local_x" }) Save(id, $"{{\"sessionId\":\"{id}\",\"lastActivityAt\":9}}");
        Save("local_chat", ChatParentText.Set(Chat(before), parent, "title"));

        Assert.Equal(parent, ParentOf("local_chat"));
    }

    [Fact]
    public void APlacedChatUnderAPlacedChatIsTwoLevelsDeep()
    {
        Save("local_o", "{\"sessionId\":\"local_o\",\"lastActivityAt\":9}");
        Save("local_p", ChatParentText.Set("{\"sessionId\":\"local_p\",\"lastActivityAt\":5}", "local_o", "O"));
        Save("local_chat", ChatParentText.Set(Chat(Side), "local_p", "P"));

        Assert.Equal(("local_o", "local_p"), (ParentOf("local_p"), ParentOf("local_chat")));
    }

    // somebody else writes the opposite link after the run has planned, just before the step is written
    [Fact]
    public async Task ALoopOpenedSinceThePlanIsRefusedWhenTheStepRuns()
    {
        using var f = new ChatPipelineFixture();
        var one = f.Chat("A", "one", 20);
        var two = f.Chat("A", "two", 10);
        var plan = await f.Pipeline.BatchPlanAsync([new ChatStep("1", "reparent", [two], ProfileId: "A", ParentId: one)]);
        SortedDictionary<string, string>? before = null;
        var other = new Before(() =>
        {
            File.WriteAllText(f.Record("A", one), ChatParentText.Set(File.ReadAllText(f.Record("A", one)), two, "two"));
            before = f.Files();
        });

        var result = await f.Pipeline.BatchApplyAsync(plan, other);

        var row = Assert.Single(result.Rows);
        Assert.Equal(("skipped", "A chat cannot go under itself or under one of its own child sessions."), (row.Status, row.Reason));
        Assert.Equal(before, f.Files());
    }

    // told of a step on the writing thread, before the step runs
    private sealed class Before(Action act) : IProgress<CoreProgress>
    {
        public void Report(CoreProgress value) => act();
    }

    // a side chat moved under another one, then asked for again: it reads as already there
    [Fact]
    public async Task AChatAlreadyWhereItWasPlacedIsUnchanged()
    {
        using var f = new ChatPipelineFixture();
        var made = f.Chat("A", "made", 30);
        var other = f.Chat("A", "other", 20);
        var chat = f.Chat("A", "chat", 10, made);
        ChatStep Under(string parent) => new("1", "reparent", [chat], ProfileId: "A", ParentId: parent);

        foreach (var parent in new[] { other, "", made })
        {
            await f.Pipeline.BatchApplyAsync(await f.Pipeline.BatchPlanAsync([Under(parent)]));
            var again = await f.Pipeline.BatchPlanAsync([Under(parent)]);

            Assert.Equal("unchanged", Assert.Single(again.Rows).Reason);
        }
    }

    // 7aca4992: Claude Desktop does not show it at all, so it must stay a chat that can be moved
    [Fact]
    public async Task AChatWithTheOldWritersLinkIsMovedAndReadsBackThere()
    {
        using var f = new ChatPipelineFixture();
        var made = f.Chat("A", "made", 30);
        var other = f.Chat("A", "other", 20);
        var hidden = f.Chat("A", "hidden", 10, made);

        var plan = await f.Pipeline.BatchPlanAsync([new ChatStep("1", "reparent", [hidden], ProfileId: "A", ParentId: other)]);
        var result = await f.Pipeline.BatchApplyAsync(plan);

        Assert.Equal("done", Assert.Single(result.Rows).Status);
        var rows = ChatTree.Rows(ClaudeChats.List(f.Root("A")));
        var at = rows.FindIndex(r => r.Chat.ChatId == hidden);
        Assert.Equal(other, rows.Take(at).Last(r => r.Depth < rows[at].Depth).Chat.ChatId);
    }

    // the repair of a hidden chat: re-parented where its old link already points
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AHiddenChatIsRepairedInPlace(bool underItsMaker)
    {
        using var f = new ChatPipelineFixture();
        // to the top level: its maker is not listed, so it already reads as a top chat
        var made = underItsMaker ? f.Chat("A", "made", 30) : "local_gone";
        var chat = f.Chat("A", "chat", 10, made);
        var parent = underItsMaker ? made : "";
        Assert.True(Listed().HiddenInDesktop);

        var plan = await f.Pipeline.BatchPlanAsync([new ChatStep("1", "reparent", [chat], ProfileId: "A", ParentId: parent)]);
        Assert.Equal("would-do", Assert.Single(plan.Rows).Status);
        await f.Pipeline.BatchApplyAsync(plan);

        var written = File.ReadAllText(f.Record("A", chat));
        Assert.DoesNotContain("spawnedFrom", written);
        Assert.DoesNotContain("lineageDetached", written);
        Assert.Equal(underItsMaker ? made : null, ChatHead.Read(f.Record("A", chat))!.FirstValue("displayParentSessionId"));
        Assert.False(Listed().HiddenInDesktop);
        var again = await f.Pipeline.BatchPlanAsync([new ChatStep("1", "reparent", [chat], ProfileId: "A", ParentId: parent)]);
        Assert.Equal("unchanged", Assert.Single(again.Rows).Reason);

        ListedChat Listed() => ClaudeChats.List(f.Root("A")).Single(c => c.ChatId == "local_chat");
    }

    private void Save(string id, string record) =>
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "acc", "org")).FullName, id + ".json"), record);

    private string ParentOf(string id)
    {
        var rows = ChatTree.Rows(ClaudeChats.List(root));
        var at = rows.FindIndex(r => r.Chat.ChatId == id);
        return rows[at].Depth == 0 ? "" : rows.Take(at).Last(r => r.Depth < rows[at].Depth).Chat.ChatId;
    }
}
