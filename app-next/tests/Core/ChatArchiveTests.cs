using System.Text.Json;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The archive step and "merge into the newer", on the pipeline fixture's temp profiles.</summary>
public sealed class ChatArchiveTests : IDisposable
{
    private readonly ChatPipelineFixture f = new();

    public void Dispose() => f.Dispose();

    private static JsonElement Golden(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "ChatWrites", name + ".json"))).RootElement;

    private static ChatStep Archive(string step, params string[] ids) => new(step, "archive", ids, ProfileId: "A");

    private static ChatStep Newer(params string[] ids) => new("m", "merge", ids, ProfileId: "A", Mode: "newer", Title: "unused", ParentId: "unused");

    private async Task<BatchResult> Run(params ChatStep[] steps) => await f.Pipeline.BatchApplyAsync(await f.Pipeline.BatchPlanAsync(steps));

    private bool Listed(string id) => File.Exists(f.Record("A", id));

    private bool HasTranscript(string name) => File.Exists(Path.Combine(f.Home, "projects", "D--p", ChatPipelineFixture.CliOf(name) + ".jsonl"));

    [Fact(DisplayName = "archive step")]
    public async Task ArchiveStep()
    {
        var one = f.Chat("A", "one", 10);
        var kid = f.Chat("A", "kid", 20, parent: one);
        f.Open.Add("A");

        var none = await f.Make(null).BatchPlanAsync([Archive("s", one)]);
        Assert.Equal("needs-archive-target", Assert.Single(none.Rows).Reason);

        var plan = await f.Pipeline.BatchPlanAsync([Archive("s", one, "local_gone")]);
        Assert.Equal([("would-do", ""), ("skipped", "row-gone")], plan.Rows.Select(r => (r.Status, r.Reason)));
        Assert.Equal(["A"], plan.WillRestart);
        Assert.True(Listed(one));

        var done = await f.Pipeline.BatchApplyAsync(plan);
        Assert.Equal("done", done.Rows[0].Status);
        Assert.False(Listed(one));
        Assert.False(HasTranscript("one"));
        Assert.Equal(one, f.ParentOf("A", kid));   // a child is not reparented
        Assert.Equal(["stop A", "launch A"], f.Events);
        Assert.Single(Directory.GetFiles(f.Archive, "*.harchive.zip", SearchOption.AllDirectories));
    }

    [Fact(DisplayName = "archive leaves a used transcript")]
    public async Task ArchiveLeavesAUsedTranscript()
    {
        // the golden fixture: what Invoke-ChatArchive leaves of the same chats
        var golden = Golden("archive");
        foreach (var chat in golden.GetProperty("chats").EnumerateArray())
        {
            var name = chat.GetProperty("name").GetString()!;
            var parent = chat.GetProperty("parent").GetString();
            f.Chat(chat.GetProperty("profile").GetString() == "p1" ? "A" : "B", name, chat.GetProperty("activity").GetInt64(),
                parent is null ? null : "local_" + parent);
        }
        var ids = golden.GetProperty("ids").EnumerateArray().Select(i => i.GetString()!).ToArray();

        var done = await Run(Archive("s", ids));

        Assert.Equal(golden.GetProperty("rows").EnumerateArray().Select(r => (r.GetProperty("id").GetString(), r.GetProperty("ok").GetBoolean())),
            done.Rows.Select(r => ((string?)r.ChatId, r.Status == "done")));
        Assert.Equal(golden.GetProperty("records").EnumerateArray().Select(r => r.GetString()!),
            Directory.GetFiles(f.Store("A"), "*.json").Select(p => Path.GetFileNameWithoutExtension(p)).Order(StringComparer.Ordinal));
        foreach (var name in new[] { "old", "new", "kid", "shared" })
        {
            var cli = golden.GetProperty("clis").GetProperty(name).GetString()!;
            var kept = golden.GetProperty("transcripts").EnumerateArray().Any(t => t.GetString() == cli);
            Assert.Equal((name, kept), (name, HasTranscript(name)));
        }
    }

    [Fact]
    public async Task A_chat_that_cannot_be_archived_fails_alone_and_stops_the_batch()
    {
        var (locked, free, other) = (f.Chat("A", "locked", 10), f.Chat("A", "free", 20), f.Chat("A", "other", 30));
        using (new FileStream(f.Record("A", locked), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var done = await Run(Archive("s1", locked, free), Archive("s2", other));
            Assert.Equal(["failed", "done", "not-run"], done.Rows.Select(r => r.Status));
        }
        Assert.True(Listed(locked) && Listed(other));
        Assert.False(Listed(free));
    }

    [Fact]
    public async Task Newer_matches_PowerShell()
    {
        foreach (var @case in Golden("newer").EnumerateArray())
        {
            using var g = new ChatPipelineFixture();
            foreach (var chat in @case.GetProperty("chats").EnumerateArray())
            {
                var parent = chat.GetProperty("parent").GetString()!;
                g.Chat("A", chat.GetProperty("name").GetString()!, chat.GetProperty("activity").GetInt64(), parent.Length == 0 ? null : "local_" + parent);
            }
            string Id(JsonElement e) => "local_" + e.GetString();
            var chosen = @case.GetProperty("chosen").EnumerateArray().Select(Id).ToArray();

            var done = await g.Pipeline.BatchApplyAsync(await g.Pipeline.BatchPlanAsync([Newer(chosen)]));

            var keep = Id(@case.GetProperty("keep"));
            var older = @case.GetProperty("older").EnumerateArray().Select(Id).Order().ToList();
            Assert.All(done.Rows, r => Assert.Equal(("done", keep), (r.Status, r.Result)));
            Assert.Equal(older, chosen.Where(id => !File.Exists(g.Record("A", id))).Order());
            var moves = @case.GetProperty("moves").EnumerateArray().ToList();
            Assert.Equal(moves.Select(m => Id(m.GetProperty("id"))).Order(), done.Rows.Where(r => r.Kind == "reattach").Select(r => r.ChatId).Order());
            foreach (var move in moves)
            {
                var parent = move.GetProperty("parent").GetString()!;
                Assert.Equal(parent.Length == 0 ? "" : "local_" + parent, g.ParentOf("A", Id(move.GetProperty("id"))));
            }
        }
    }

    [Fact(DisplayName = "newer keeps the newest and reattaches")]
    public async Task NewerKeepsTheNewestAndReattaches()
    {
        var (old, keep) = (f.Chat("A", "old", 10), f.Chat("A", "keep", 20));
        var kid = f.Chat("A", "kid", 5, parent: old);
        var before = File.ReadAllText(f.Record("A", keep));

        var done = await Run(Newer(old, keep));

        Assert.Equal([("merge", old), ("merge", keep), ("reattach", kid)], done.Rows.Select(r => (r.Kind, r.ChatId)));
        Assert.False(Listed(old));
        Assert.Equal(keep, f.ParentOf("A", kid));
        Assert.Equal(before, File.ReadAllText(f.Record("A", keep)));
        Assert.Single(Directory.GetFiles(Path.Combine(f.Home, "projects", "D--p"), "*.jsonl"), p => p.Contains(ChatPipelineFixture.CliOf("keep")));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(f.Home, "projects"), "*.jsonl", SearchOption.AllDirectories).Length);

        var alone = await f.Pipeline.BatchPlanAsync([Newer(keep)]);
        Assert.Equal("merge-incomplete", Assert.Single(alone.Rows).Reason);
    }

    [Fact(DisplayName = "newer keep under an archived chat takes its place")]
    public async Task NewerKeepUnderAnArchivedChatTakesItsPlace()
    {
        var top = f.Chat("A", "top", 5);
        var old = f.Chat("A", "old", 10, parent: top);
        var between = f.Chat("A", "between", 11, parent: old);
        var keep = f.Chat("A", "keep", 20, parent: between);

        await Run(Newer(keep, old));

        Assert.Equal((top, keep), (f.ParentOf("A", keep), f.ParentOf("A", between)));
    }

    [Fact(DisplayName = "archive then a later step on it is superseded")]
    public async Task ArchiveThenALaterStepOnItIsSuperseded()
    {
        var (one, two) = (f.Chat("A", "one", 10), f.Chat("A", "two", 20));

        var plan = await f.Pipeline.BatchPlanAsync([Archive("s1", one), new("s2", "reparent", [one], ProfileId: "A", ParentId: two),
            Newer(one, two), Archive("s3", one)]);

        Assert.Equal([("s1", "would-do", ""), ("s2", "superseded", "archived"), ("m", "superseded", "archived"), ("m", "skipped", "merge-incomplete"),
            ("s3", "superseded", "archived")], plan.Rows.Select(r => (r.StepId, r.Status, r.Reason)));
    }
}
