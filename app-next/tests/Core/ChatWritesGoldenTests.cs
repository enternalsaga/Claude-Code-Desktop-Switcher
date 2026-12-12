using System.Text;
using System.Text.Json;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Chat writes byte for byte against the PowerShell app (tests\Golden\ChatWrites).</summary>
public class ChatWritesGoldenTests
{
    private static JsonElement Golden(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "ChatWrites", name + ".json")));
        return doc.RootElement.Clone();
    }

    private static string? Text(JsonElement o, string name) => o.GetProperty(name).GetString();

    [Fact(DisplayName = "one chat copied by PowerShell and by Core gives byte-identical records")]
    public void CopiedRecords()
    {
        const string src = "aaaaaaaa-0000-0000-0000-000000000001", srcOrg = "bbbbbbbb-0000-0000-0000-000000000001";
        const string dst = "aaaaaaaa-0000-0000-0000-000000000002", dstOrg = "bbbbbbbb-0000-0000-0000-000000000002";
        var record = Golden("record").GetString()!;
        foreach (var c in Golden("copies").EnumerateArray())
        {
            using var temp = new TempFolder();
            temp.Write($@"from\{src}\{srcOrg}\local_one.json", record);
            var store = Directory.CreateDirectory(Path.Combine(temp.Path, "to", dst, dstOrg)).FullName;
            if (Text(c, "before") is { } before) temp.Write($@"to\{dst}\{dstOrg}\local_one.json", before);
            var writer = new SafeWriter(Path.Combine(temp.Path, "home"));
            var txn = writer.Begin("copy-chat");

            var result = ChatCopy.Copy(Path.Combine(temp.Path, "from", src, srcOrg, "local_one.json"), store, writer, txn);
            writer.Complete(txn);

            Assert.Equal(Text(c, "result"), result);
            Assert.Equal(Encoding.UTF8.GetBytes(Text(c, "after")!), File.ReadAllBytes(Path.Combine(store, "local_one.json")));
        }
    }

    [Fact]
    public void ParentLinks()
    {
        foreach (var c in Golden("parents").EnumerateArray())
        {
            var (parent, expected) = (Text(c, "parent")!, Text(c, "text")!);
            // the one departure from PowerShell (UI-52): a fork link to another chat goes, Desktop would follow it instead
            if (parent.Length > 0 && parent != "local_f") expected = expected.Replace("\"forkedFromSessionId\":\"local_f\",", "");
            Assert.Equal(expected, ChatParentText.Set(Text(c, "json")!, parent, Text(c, "title")!));
        }
    }

    [Fact]
    public void JoinedTranscriptsAndTheMergedRecord()
    {
        var join = Golden("join");
        var session = Text(join, "session")!;
        var chats = join.GetProperty("inputs").EnumerateArray()
            .Select(c => (IReadOnlyList<ChatLine>)ChatTranscripts.Read(c.EnumerateArray().Select(l => l.GetString()!))).ToList();

        var lines = ChatTranscripts.Join(chats, session);

        ParityAssert.Golden("ChatWrites", "join", new
        {
            session,
            inputs = join.GetProperty("inputs"),
            lines,
            problems = ChatTranscripts.Problems(lines, session),
        });
        Assert.Equal(Golden("merged").GetString(),
            ChatTranscripts.MergedRecord(Golden("record").GetString()!, "local_new", session, "Đề (merged)", 1234));
    }
}
