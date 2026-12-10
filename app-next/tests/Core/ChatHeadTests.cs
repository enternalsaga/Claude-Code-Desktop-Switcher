using System.Text;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The cases of tests\ChatHead.Tests.ps1.</summary>
public class ChatHeadTests
{
    private const string Record = """
        {"sessionId":"local_a1","title":"Caf\u00e9 \"quoted\" \\ slash\/","cwd":"C:\\work\\p","lastActivityAt":1700000000123,"turnOpenAt":1700000000200.5,"previousTitles":["old one","old \"two\""],"spawnedFrom":{"sessionId":"local_parent","title":"inner title"},"remoteMcpServersConfig":{"title":"NOT THE TITLE","servers":[{"title":"also not","text":"a } ] { [ \" , :"},[1,2,[3]],"x"]},"flag":true,"off":false,"nothing":null,"emptyObj":{},"emptyArr":[],"title2":"after the big part"}
        """;

    [Fact]
    public void ReadsTheTopLevelOnly()
    {
        var head = ChatHead.Parse(Encoding.UTF8.GetBytes(Record.Trim()))!;
        Assert.Equal("Café \"quoted\" \\ slash/", head.FirstValue("title"));
        Assert.Equal(@"C:\work\p", head.FirstValue("cwd"));
        Assert.Equal("after the big part", head.FirstValue("title2"));
        Assert.Equal(1700000000123d, head.Number("lastActivityAt"));
        Assert.Equal(1700000000200.5, head.Number("turnOpenAt"));
        Assert.Equal(true, head.Values["flag"]);
        Assert.Equal(false, head.Values["off"]);
        Assert.True(head.Values.ContainsKey("nothing"));
        Assert.Equal(["old one", "old \"two\""], head.PreviousTitles);
        Assert.Equal("local_parent", head.SpawnedFrom!.FirstValue("sessionId"));
        Assert.False(head.Values.ContainsKey("remoteMcpServersConfig"));
        Assert.False(head.Values.ContainsKey("emptyObj"));
        Assert.False(head.Values.ContainsKey("emptyArr"));
    }

    [Fact]
    public void ReadsABomAndRefusesWhatIsNoObject()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(" {\r\n \"title\" : \"With BOM\" }\r\n")];
        Assert.Equal("With BOM", ChatHead.Parse(bom)!.FirstValue("title"));
        foreach (var bad in new[] { "", "not json", "[1,2]", "{\"title\":\"cut off", "{\"title\":\"x\",}", "{\"a\":1 \"b\":2}" })
            Assert.Null(ChatHead.Parse(Encoding.UTF8.GetBytes(bad)));
    }

    [Fact]
    public void CutsALongStringAndKeepsWhatFollows()
    {
        var head = ChatHead.Parse(Encoding.UTF8.GetBytes("{\"title\":\"Short\",\"log\":\"" + new string('x', 100000) + "\",\"cwd\":\"C:\\\\after\"}"))!;
        Assert.Equal(4096, ((string)head.Values["log"]!).Length);
        Assert.Equal("Short", head.FirstValue("title"));
        Assert.Equal(@"C:\after", head.FirstValue("cwd"));
    }

    [Fact]
    public void IsCachedPerFileAndReadsARecordHeldOpen()
    {
        using var temp = new TempFolder();
        var file = temp.Write("local_a1.json", Record.Trim());
        var head = ChatHead.Read(file)!;
        Assert.Same(head, ChatHead.Read(file));

        File.WriteAllText(file, "{\"title\":\"New title\",\"lastActivityAt\":5}");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-3));
        Assert.Equal("New title", ChatHead.Read(file)!.FirstValue("title"));
        Assert.Null(ChatHead.Read(Path.Combine(temp.Path, "missing.json")));

        var held = temp.Write("open.json", "{\"title\":\"Held open\",\"lastActivityAt\":42}");
        using (new FileStream(held, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            Assert.Equal(42, ChatHead.Read(held)!.Number("lastActivityAt"));
    }
}
