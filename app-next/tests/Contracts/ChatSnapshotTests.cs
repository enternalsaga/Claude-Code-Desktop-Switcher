using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>What chats.list answers with, built from the chats Core reads.</summary>
public class ChatSnapshotTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 15, 0, 0);

    private static double At(DateTime local) => new DateTimeOffset(local).ToUnixTimeMilliseconds();

    private static ListedChat Chat(string id, string? cwd, DateTime at, string? parent = null) => new(id, "Title " + id, cwd, At(at), parent, null);

    private static ChatsListResult Build(params ListedChat[] chats) => ChatSnapshot.Of(chats, Now.ToUniversalTime()).Result(Now, fromCache: true);

    [Fact]
    public void RowsAreTheTreeOfTheNewestFirstAndAChildBelongsToItsParentsProject()
    {
        var page = Build(
            Chat("old", @"C:\work\b", Now.AddDays(-1)),
            Chat("child", @"C:\work\elsewhere", Now.AddHours(-3), parent: "top"),
            Chat("top", @"C:\work\a", Now.AddHours(-1)));

        Assert.Equal(["top", "child", "old"], page.Chats.Select(c => c.Id));
        Assert.Equal([0, 1, 0], page.Chats.Select(c => c.Depth));
        Assert.True(page.Chats[0].HasChildren);
        Assert.Equal(@"C:\work\a", page.Chats[1].Project);
        Assert.Equal(["14:00", "12:00", "yesterday"], page.Chats.Select(c => c.When));
        Assert.True(page.FromCache);
    }

    // UI-62: what Transfer compares, from the records themselves
    [Fact]
    public void ARowSaysTheTranscriptItOpensTheRowItIsDrawnUnderAndWhetherItIsArchived()
    {
        using var tmp = new TempFolder();
        var org = Directory.CreateDirectory(Path.Combine(tmp.Path, "acc", "org")).FullName;
        void Record(string id, int activity, string extra) => File.WriteAllText(Path.Combine(org, id + ".json"),
            $$"""{"sessionId":"{{id}}","title":"{{id}}","cwd":"C:\\work","lastActivityAt":{{activity}}{{extra}}}""");
        Record("local_top", 900, ""","cliSessionId":"11111111-aaaa","isArchived":true""");
        Record("local_child", 800, ""","cliSessionId":"22222222-bbbb","isArchived":false,"spawnedFrom":{"sessionId":"local_top"}""");
        // its parent is not in this profile: it is drawn at the top
        Record("local_orphan", 700, ""","spawnedFrom":{"sessionId":"local_gone"}""");

        var page = ChatSnapshot.Of(ClaudeChats.List(tmp.Path), Now.ToUniversalTime()).Result(Now, fromCache: true);
        var rows = page.Chats.ToDictionary(c => c.Id, c => (c.Cli, c.ParentId, c.Archived));

        Assert.Equal(("11111111-aaaa", "", true), rows["local_top"]);
        Assert.Equal(("22222222-bbbb", "local_top", false), rows["local_child"]);
        Assert.Equal(((string?)null, "", false), rows["local_orphan"]);
    }

    [Fact]
    public void ProjectsFollowTheGroupsWithOneKeyForAnyCasingAndNoFolderForNone()
    {
        using var tmp = new TempFolder();
        var there = tmp.Path;
        var page = Build(
            Chat("1", there, Now.AddMinutes(-1)),
            Chat("2", there.ToUpperInvariant() + @"\", Now.AddMinutes(-2)),
            Chat("3", null, Now.AddMinutes(-3)),
            Chat("4", @"Q:\gone\project", Now.AddMinutes(-4)));

        Assert.Equal([there, "", @"Q:\gone\project"], page.Projects.Select(p => p.Key));
        Assert.Equal([Path.GetFileName(there), "No folder", "project"], page.Projects.Select(p => p.Name));
        Assert.Equal([2, 1, 1], page.Projects.Select(p => p.Count));
        Assert.Equal([false, false, true], page.Projects.Select(p => p.Missing));
        Assert.Equal([there, there], page.Chats.Take(2).Select(c => c.Project));
    }
}
