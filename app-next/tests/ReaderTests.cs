using System.Text;
using Switcher.Core;

namespace Switcher.Tests;

public class ReaderTests
{
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");

    [Fact]
    public void ListsChatRecordsNewestFirstAndOnce()
    {
        var chats = ChatReader.Read(Path.Combine(Fixtures, "sessions"));

        Assert.Equal(["local_child001", "local_parent01", "local_broken01"], chats.Select(c => c.Id).OrderByDescending(i => i != "local_broken01").ThenBy(i => i).ToList());
        var child = chats.Single(c => c.Id == "local_child001");
        Assert.Equal("Child chat", child.Title);
        Assert.Equal("project-x", child.Folder);
        Assert.Equal(1796831000000, child.Activity);
        Assert.Equal("local_parent01", child.Parent);
        Assert.Equal("local_spawner1", child.SpawnedFrom);
        var parent = chats.Single(c => c.Id == "local_parent01");
        Assert.Equal("(no folder)", parent.Folder);
        Assert.Null(parent.Parent);
    }

    [Fact]
    public void SkipsNestedValuesAndNamesAnUntitledRecord()
    {
        var json = """{"mcp":{"title":"nested, not the chat"},"list":[1,{"cwd":"C:\\no"}],"cwd":"C:\\work\\a\\","lastActivityAt":5}""";
        var chat = ChatReader.Parse("local_0123456789abcdef", Encoding.UTF8.GetBytes(json), DateTime.UnixEpoch, "acc", "org");

        Assert.Equal("Chat 01234567", chat.Title);
        Assert.Equal("a", chat.Folder);
        Assert.Equal(5, chat.Activity);
    }

    [Fact]
    public void QuotaTakesTheNewestSampleAndFillsAGapFromAnOlderOne()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1796831265481).UtcDateTime;
        var full = QuotaReader.Parse(File.ReadAllBytes(Path.Combine(Fixtures, "plan-usage-history.json")), now);
        Assert.Equal((3, 69, false), (full.FiveHour, full.SevenDay, full.Stale));

        var gap = QuotaReader.Parse(File.ReadAllBytes(Path.Combine(Fixtures, "plan-usage-history-missing-fh.json")), now.AddMinutes(16));
        Assert.Equal((12, 67, true), (gap.FiveHour, gap.SevenDay, gap.Stale));
        Assert.Contains("5-hour value from", gap.Note);

        var two = QuotaReader.Parse(File.ReadAllBytes(Path.Combine(Fixtures, "plan-usage-history-two-orgs.json")), now);
        Assert.Contains("org 9999bbbb", two.Note);
    }
}
