using System.Globalization;
using System.Text.Json;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The chats read side against what the PowerShell app answers (tests\Golden\Chats). The inputs come from the same files.</summary>
public class ChatsGoldenTests
{
    private static JsonElement Golden(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "Chats", name + ".json")));
        return doc.RootElement.Clone();
    }

    private static string? Text(JsonElement o, string name) => o.GetProperty(name).GetString();
    private static string[] Texts(JsonElement o, string name) => o.GetProperty(name).EnumerateArray().Select(e => e.GetString()!).ToArray();
    private static string[] Sorted(IEnumerable<string> ids) => ids.OrderBy(i => i, StringComparer.OrdinalIgnoreCase).ToArray();

    [Fact]
    public void TheTreeAndItsSets()
    {
        var golden = Golden("tree");
        var nodes = golden.GetProperty("nodes").EnumerateArray()
            .Select(n => new { chatId = Text(n, "chatId")!, spawnedFrom = Text(n, "spawnedFrom"), parent = Text(n, "parent"), cwd = Text(n, "cwd") }).ToList();
        var chats = nodes.Select(n => new ListedChat(n.chatId, "t", n.cwd, 0, n.parent, n.spawnedFrom)).ToList();
        var trees = golden.GetProperty("trees").EnumerateArray().Select(t =>
        {
            var collapsed = Texts(t, "collapsed");
            var rows = ChatTree.Rows(chats, new HashSet<string>(collapsed))
                .Select(r => new { id = r.Chat.ChatId, depth = r.Depth, hasChildren = r.HasChildren, collapsed = r.Collapsed, group = r.Group });
            return new { collapsed, rows };
        }).ToList();
        var sets = golden.GetProperty("sets").EnumerateArray().Select(s => Text(s, "id")!)
            .Select(id => new { id, subtree = Sorted(ChatTree.SubtreeIds(chats, [id])), group = Sorted(ChatTree.GroupIds(chats, id)) }).ToList();
        var headers = golden.GetProperty("headers").EnumerateArray().Select(h => Text(h, "cwd")!)
            .Select(cwd => new { cwd, text = ChatTree.GroupHeader(cwd, 3) }).ToList();
        ParityAssert.Golden("Chats", "tree", new { nodes, trees, sets, headers });
    }

    [Fact]
    public void ProjectKeys()
    {
        var actual = Golden("projects").EnumerateArray().Select(c => Text(c, "record")!)
            .Select(record => new { record, key = ChatReader.Parse("local_x", System.Text.Encoding.UTF8.GetBytes(record), DateTime.UnixEpoch, "a", "o").ProjectKey }).ToList();
        ParityAssert.Golden("Chats", "projects", actual);

        // two folders with one leaf name stay apart; every scratch workspace is the one "no folder" entry
        var keys = actual.Select(a => a.key).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Assert.Contains(@"D:\a\proj", keys);
        Assert.Contains(@"E:\b\proj", keys);
        Assert.Single(keys, k => k.Length == 0);
    }

    [Fact]
    public void TheStatusTable()
    {
        var catalog = ChatStatuses.Index([new("claude:c1", "b1", null, "OTHER-PC"), new("claude:c2", "b2", null, "PC-C"), new("claude:c1", "second", null, "PC-B")]);
        var actual = Golden("statuses").EnumerateArray().Select(c =>
        {
            var chatId = Text(c, "chatId")!;
            var entry = Text(c, "entry")!;
            var activity = c.GetProperty("activity") is { ValueKind: JsonValueKind.Number } a ? a.GetDouble() : (double?)null;
            var state = new Dictionary<string, SyncEntry>(StringComparer.OrdinalIgnoreCase);
            if (entry != "none") state["claude:c1"] = new(entry == "other-bundle" ? "old" : "B1", entry == "other-profile" ? "Work" : "default", 5000);
            var chat = new ListedChat(chatId, "t", null, activity, null, null, "Default");
            var status = ChatStatuses.Of(chat, "claude", catalog, state);
            var row = status.Row is null ? null : ChatStatuses.OfCatalogRow(status.Row, chat, state);
            return new { chatId, activity, entry, sync = status.Sync, bundleId = status.Row?.BundleId, from = status.FromMachine, row };
        }).ToList();
        ParityAssert.Golden("Chats", "statuses", actual);
    }

    [Fact]
    public void SuggestedPathRoots()
    {
        var actual = Golden("roots").EnumerateArray().Select(c =>
        {
            var cwds = Texts(c, "cwds");
            var existing = c.GetProperty("existing").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
            var suggested = PathRoots.Suggest(cwds, existing).Select(r => new { name = r.Name, path = r.Path });
            return new { cwds, existing, suggested };
        }).ToList();
        ParityAssert.Golden("Chats", "roots", actual);
    }

    [Fact]
    public void TimesTranscriptsAndSentences()
    {
        var when = Golden("when").EnumerateArray().Select(c =>
        {
            DateTime Local(string name) => DateTime.Parse(Text(c, name)!, CultureInfo.InvariantCulture);
            var ms = new DateTimeOffset(DateTime.SpecifyKind(Local("local"), DateTimeKind.Local)).ToUnixTimeMilliseconds();
            return new { local = Text(c, "local"), now = Text(c, "now"), text = ChatStatuses.FormatWhen(ms, Local("now")) };
        }).ToList();
        ParityAssert.Golden("Chats", "when", when);

        var transcripts = Golden("transcripts").EnumerateArray().Select(c => Text(c, "file")!).Select(file =>
        {
            var f = Transcript.Facts(Path.Combine(AppContext.BaseDirectory, "RepoFixtures", "rebuild", file));
            // the placeholder title is made from the file name, which is the fixture's here
            return new { file, cwd = f.Cwd, createdAt = f.CreatedAt, title = f.Title, titleFound = f.TitleFound };
        }).ToList();
        ParityAssert.Golden("Chats", "transcripts", transcripts);

        var sentences = Golden("sentences").EnumerateArray().Select(c => Text(c, "text")!)
            .Select(text => new { text, sentence = Transcript.Sentence(text) }).ToList();
        ParityAssert.Golden("Chats", "sentences", sentences);
    }

    [Fact]
    public void WorkingSessionsOfAProfile()
    {
        using var temp = new TempFolder();
        var golden = Golden("working");
        var now = DateTime.UtcNow;
        var nowMs = new DateTimeOffset(now).ToUnixTimeMilliseconds();
        var records = golden.GetProperty("records").EnumerateArray().Select(r => new
        {
            name = Text(r, "name")!, folder = Text(r, "folder")!, minutes = r.GetProperty("minutes").GetInt32(), edge = r.GetProperty("edge").GetInt64(),
            open = r.GetProperty("open") is { ValueKind: JsonValueKind.Number } o ? o.GetInt64() : (long?)null,
        }).ToList();
        var root = Path.Combine(temp.Path, "claude-code-sessions");
        foreach (var r in records)
        {
            var open = r.open is long ago ? (nowMs - ago).ToString(CultureInfo.InvariantCulture) : "null";
            var file = temp.Write(Path.Combine("claude-code-sessions", r.folder, $"local_{r.name}.json"),
                $"{{\"title\":\"T {r.name}\",\"originCwd\":\"C:\\\\work\\\\p\",\"cliSessionId\":\"cli-{r.name}\",\"lastTurnEdgeAt\":{nowMs - r.edge},\"turnOpenAt\":{open}}}");
            File.SetLastWriteTimeUtc(file, now.AddMinutes(-r.minutes));
        }
        var cases = golden.GetProperty("cases").EnumerateArray().Select(c =>
        {
            var exclude = Texts(c, "exclude");
            var found = WorkingSessions.Find(root, exclude).OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
                .Select(s => new { id = s.Id, title = s.Title, cwd = s.Cwd, cliSessionId = s.CliSessionId });
            return new { exclude, found };
        }).ToList();
        ParityAssert.Golden("Chats", "working", new { records, cases });
    }

    [Fact]
    public void MissingClaudeChats()
    {
        using var temp = new TempFolder();
        var golden = Golden("missing");
        var sources = Texts(golden, "sources");
        var claudeHome = Path.Combine(temp.Path, "claude");
        var projects = Directory.CreateDirectory(Path.Combine(claudeHome, "projects", "C--work")).FullName;
        for (var i = 0; i < sources.Length; i++)
        {
            var file = Path.Combine(projects, $"00000000-0000-4000-8000-00000000000{i + 1}.jsonl");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "RepoFixtures", "rebuild", sources[i]), file);
            File.SetLastWriteTimeUtc(file, new DateTime(2026, 12, 5, 10, i, 0, DateTimeKind.Utc));
        }
        File.WriteAllText(Path.Combine(projects, "notes.jsonl"), "{}");
        var records = golden.GetProperty("records").EnumerateArray().Select(r => new { file = Text(r, "file")!, text = Text(r, "text")! }).ToList();
        foreach (var r in records) temp.Write(r.file, r.text);
        string own = Path.Combine(temp.Path, "own"), other = Path.Combine(temp.Path, "other");

        var cases = golden.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("includeListedElsewhere").GetBoolean()).Select(elsewhere => new
        {
            includeListedElsewhere = elsewhere,
            items = MissingChats.FindClaude("Default", own, [own, other], claudeHome, elsewhere)
                .Select(i => new { id = i.Id, reason = i.Reason, fixable = i.Fixable, title = i.Title, lastActivity = i.LastActivity, path = i.Path.Replace(temp.Path, "~") }),
        }).ToList();
        ParityAssert.Golden("Chats", "missing", new { sources, records, cases });
    }
}
