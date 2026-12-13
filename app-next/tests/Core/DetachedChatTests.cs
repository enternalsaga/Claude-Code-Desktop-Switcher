using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>A chat the owner moved to the top level keeps its spawnedFrom and says lineageDetached (UI-52).</summary>
public sealed class DetachedChatTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("switcher-detached-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private void Record(string id, string cwd, int activity, string extra = "")
    {
        var org = Directory.CreateDirectory(Path.Combine(root, "acc", "org")).FullName;
        File.WriteAllText(Path.Combine(org, id + ".json"),
            $"{{\"sessionId\":\"{id}\",\"title\":\"{id}\",\"cwd\":\"{cwd.Replace("\\", "\\\\")}\",\"lastActivityAt\":{activity}{extra}}}");
    }

    private static string SpawnedBy(string id) => $",\"spawnedFrom\":{{\"sessionId\":\"{id}\",\"sideSession\":true}}";

    // "Nest under": a placement for the sidebar, beside the lineage and before it. An unlisted one says nothing
    [Theory]
    [InlineData("local_nest", false, "local_nest")]
    [InlineData("local_nest", true, "local_nest")]
    [InlineData("local_gone", false, "local_made")]
    [InlineData("local_gone", true, null)]
    public void WhereTheOwnerPutAChatIsWhereItIsDrawn(string display, bool detached, string? expected)
    {
        Record("local_made", @"D:\code\one", 900);
        Record("local_nest", @"D:\code\two", 800);
        Record("local_chat", @"D:\code\three", 700, SpawnedBy("local_made") + $",\"displayParentSessionId\":\"{display}\""
            + (detached ? ",\"lineageDetached\":true" : ""));
        var chats = ClaudeChats.List(root);

        var rows = ChatTree.Rows(chats);

        var at = rows.FindIndex(r => r.Chat.ChatId == "local_chat");
        Assert.Equal(expected, rows[at].Depth == 0 ? null : rows.Take(at).Last(r => r.Depth < rows[at].Depth).Chat.ChatId);
        Assert.Equal(expected is not null, ChatTree.SubtreeIds(chats, [expected ?? "local_made"]).Contains("local_chat"));
        // the lineage that writes, Drive and export read is not the placement
        Assert.Equal(detached ? "" : "local_made", ChatTree.ParentId(chats.Single(c => c.ChatId == "local_chat")));
    }

    // an explicit parent wins: it is written as the user's placement, and Desktop's own link stays byte for byte (UI-57)
    [Theory]
    [InlineData(""","lineageDetached":true,"lineageDetachedBy":"user","displayParentSessionId":"local_nest" """)]
    [InlineData("")]
    public void SettingAParentPlacesASideChatAndKeepsItsLink(string placed)
    {
        const string link = ""","spawnedFrom":{"sessionId":"local_old","sideSession":true,"title":"Old","taskId":"task_1"}""";
        var record = $$"""{"sessionId":"local_chat","title":"t \"q\""{{link}}{{placed.TrimEnd()}},"nested":{"lineageDetached":true},"last":1}""";

        var written = ChatParentText.Set(record, "local_new", "New");

        Assert.Equal($$"""{"sessionId":"local_chat","title":"t \"q\""{{link}},"nested":{"lineageDetached":true},"last":1,"lineageDetached":true,"lineageDetachedBy":"user","displayParentSessionId":"local_new"}""", written);
    }

    // "to top" is Claude Desktop's own detach: the placement goes, the link that started the chat stays and is not followed
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ToTopEndsANesting(bool spawned)
    {
        using var f = new ChatPipelineFixture();
        var made = f.Chat("A", "made", 30);
        var nest = f.Chat("A", "nest", 20);
        var chat = f.Chat("A", "chat", 10, spawned ? made : null);
        var file = f.Record("A", chat);
        // the link Desktop makes has a taskId
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"sideSession\":true", "\"sideSession\":true,\"taskId\":\"task_1\"")[..^1]
            + $",\"displayParentSessionId\":\"{nest}\"}}");

        var plan = await f.Pipeline.BatchPlanAsync([new ChatStep("1", "reparent", [chat], ProfileId: "A", ParentId: "")]);
        var result = await f.Pipeline.BatchApplyAsync(plan);

        Assert.Equal("done", Assert.Single(result.Rows).Status);
        var record = File.ReadAllText(file);
        Assert.DoesNotContain("displayParentSessionId", record);
        Assert.Equal(spawned, record.Contains($"\"spawnedFrom\":{{\"sessionId\":\"{made}\""));
        Assert.Equal(spawned, record.Contains("\"lineageDetached\":true,\"lineageDetachedBy\":\"user\""));
    }

    // Claude Desktop follows a fork link before spawnedFrom, so one that names another chat would undo the chosen parent
    [Theory]
    [InlineData("local_source", false)]
    [InlineData("local_new", true)]
    public void SettingAParentKeepsOnlyAForkLinkToThatParent(string forkedFrom, bool kept)
    {
        var fork = $",\"forkedFromSessionId\":\"{forkedFrom}\"";
        var record = $$"""{"sessionId":"local_chat"{{fork}},"spawnedFrom":{"sessionId":"local_old"},"last":1}""";

        var written = ChatParentText.Set(record, "local_new", "New");

        Assert.Equal($$"""{"sessionId":"local_chat"{{(kept ? fork : "")}},"spawnedFrom":{"sessionId":"local_old"},"last":1,"displayParentSessionId":"local_new"}""", written);
    }

    [Fact]
    public void ADetachedChatIsATopChatOfItsOwnProject()
    {
        Record("local_arcade", @"D:\code\arcade", 900);
        Record("local_other", @"D:\code\comp", 800, SpawnedBy("local_arcade") + ",\"lineageDetached\":true,\"lineageDetachedBy\":\"user\"");
        Record("local_forked", @"D:\code\comp", 700, ",\"forkedFromSessionId\":\"local_arcade\",\"lineageDetached\":true");
        Record("local_child", @"D:\code\comp", 600, SpawnedBy("local_other"));
        // another folder alone does not take a chat out of its parent, and false is not detached
        Record("local_stays", @"D:\code\comp", 500, SpawnedBy("local_arcade") + ",\"lineageDetached\":false");

        var rows = ChatTree.Rows(ClaudeChats.List(root).OrderByDescending(c => c.Activity).ToList())
            .Select(r => (r.Chat.ChatId, r.Depth, Project: Path.GetFileName(r.Group)));

        Assert.Equal(
        [
            ("local_arcade", 0, "arcade"), ("local_stays", 1, "arcade"),
            ("local_other", 0, "comp"), ("local_child", 1, "comp"), ("local_forked", 0, "comp"),
        ], rows);
    }
}
