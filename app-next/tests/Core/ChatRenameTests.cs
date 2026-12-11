using System.Text;
using Switcher.Core;

namespace Switcher.Tests.Core;

public sealed class ChatRenameTests : IDisposable
{
    private readonly ChatPipelineFixture f = new();

    public void Dispose() => f.Dispose();

    private string TranscriptOf(string name) => Path.Combine(f.Home, "projects", "D--p", ChatPipelineFixture.CliOf(name) + ".jsonl");

    private RenameResult One(string profile, string id, string title, params string[] cliFolders) =>
        Assert.Single(f.Pipeline.Rename([new RenameItem(profile, id, title)], cliFolders));

    private static string TitleLine(string name, string title) =>
        $"{{\"type\":\"custom-title\",\"customTitle\":\"{title}\",\"sessionId\":\"{ChatPipelineFixture.CliOf(name)}\"}}\n";

    [Fact]
    public void A_rename_writes_the_title_fields_and_leaves_the_other_bytes()
    {
        var id = f.Chat("A", "one", 1000);
        var before = File.ReadAllText(f.Record("A", id));
        var from = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        Assert.Equal("done", One("A", id, "New name").Status);

        var head = ChatHead.Read(f.Record("A", id))!;
        Assert.Equal("New name", head.FirstValue("title"));
        Assert.Equal("user", head.FirstValue("titleSource"));
        Assert.True(head.Number("titleSetAtMs") >= from);
        Assert.Equal(["one"], head.PreviousTitles);
        Assert.StartsWith(before[..before.IndexOf("\"title\"", StringComparison.Ordinal)], File.ReadAllText(f.Record("A", id)));
        Assert.Contains("\"lastActivityAt\":1000", File.ReadAllText(f.Record("A", id)));
        // the pipeline's backup of what was replaced
        Assert.Contains(Directory.GetFiles(Path.Combine(f.Temp.Path, "switcher"), "*", SearchOption.AllDirectories), b => File.ReadAllText(b) == before);
    }

    [Fact]
    public void Renaming_back_keeps_each_old_title_once_and_never_the_current_one()
    {
        var id = f.Chat("A", "one", 1000);
        One("A", id, "two");
        One("A", id, "one");
        Assert.Equal(["two"], ChatHead.Read(f.Record("A", id))!.PreviousTitles);
    }

    [Fact]
    public void The_transcript_only_gets_a_line_appended()
    {
        var id = f.Chat("A", "one", 1000);
        var before = File.ReadAllBytes(TranscriptOf("one"));

        One("A", id, "New name");

        var after = File.ReadAllBytes(TranscriptOf("one"));
        Assert.Equal(before, after[..before.Length]);
        Assert.Equal(TitleLine("one", "New name"), Encoding.UTF8.GetString(after[before.Length..]));
    }

    [Fact]
    public void A_command_line_row_is_the_appended_line_alone_also_after_a_cut_last_line()
    {
        f.Chat("A", "cli", 1000);
        File.Delete(f.Record("A", "local_cli"));
        File.AppendAllText(TranscriptOf("cli"), "{\"type\":\"user\"}");
        var before = File.ReadAllText(TranscriptOf("cli"));

        Assert.Equal("done", One("", ChatPipelineFixture.CliOf("cli"), "From the terminal").Status);

        Assert.Equal(before + "\n" + TitleLine("cli", "From the terminal"), File.ReadAllText(TranscriptOf("cli")));
        Assert.Equal("From the terminal", StorageMetaReader.Transcript(TranscriptOf("cli")).Title);
        var again = f.Files();
        Assert.Equal("unchanged", One("", ChatPipelineFixture.CliOf("cli"), "From the terminal").Reason);
        Assert.Equal(again, f.Files());
    }

    [Fact]
    public void A_running_profile_is_refused()
    {
        var id = f.Chat("A", "one", 1000);
        f.Open.Add("A");
        var before = f.Files();

        var row = One("A", id, "New name");

        Assert.Equal(("skipped", "profile-running"), (row.Status, row.Reason));
        Assert.Equal(["A"], row.WaitFor!);
        Assert.Equal(before, f.Files());
        Assert.Empty(f.Events);
    }

    [Fact]
    public void A_transcript_that_a_running_profile_also_lists_is_refused()
    {
        var id = f.Chat("A", "one", 1000);
        File.Copy(f.Record("A", id), f.Record("B", id));
        f.Open.Add("B");
        var before = f.Files();

        var row = One("A", id, "New name");

        Assert.Equal("transcript-in-use", row.Reason);
        Assert.Equal(["B"], row.WaitFor!);
        Assert.Equal(before, f.Files());
    }

    // asked whatever runs: these are the profiles whose being open would keep the row, now or later
    [Fact]
    public void A_rename_waits_for_its_profile_and_every_other_that_lists_the_transcript()
    {
        var id = f.Chat("A", "one", 1000);
        File.Copy(f.Record("A", id), f.Record("B", id));

        var profiles = f.Pipeline.RenameProfiles([new RenameItem("A", id, "two")]);

        Assert.Equal([("claude", "A"), ("claude", "B")], profiles.Select(p => (p.Harness, p.Id)).Order());
    }

    [Fact]
    public void A_running_profile_with_another_refusal_behind_it_is_not_offered_to_wait()
    {
        var id = f.Chat("A", "one", 1000);
        f.Open.Add("A");

        var row = One("A", id, "New name", "*");

        Assert.Contains("Claude CLI", row.Reason);
        Assert.Null(row.WaitFor);
    }

    [Theory]
    [InlineData(@"D:\p")]
    [InlineData("*")]
    public void A_command_line_tool_in_the_folder_refuses_both_kinds_of_row(string folder)
    {
        var id = f.Chat("A", "one", 1000);
        var cli = f.Chat("A", "two", 1000);
        File.Delete(f.Record("A", cli));
        File.AppendAllText(TranscriptOf("two"), "{\"type\":\"user\",\"cwd\":\"D:\\\\p\"}\n");
        var before = f.Files();

        var rows = f.Pipeline.Rename([new RenameItem("A", id, "x"), new RenameItem("", ChatPipelineFixture.CliOf("two"), "y")], [folder]);

        Assert.All(rows, r => Assert.Equal("skipped", r.Status));
        Assert.All(rows, r => Assert.Contains("Claude", r.Reason));
        Assert.Equal(before, f.Files());
    }

    [Fact]
    public void An_empty_unchanged_or_gone_row_is_skipped_and_the_others_are_written()
    {
        var one = f.Chat("A", "one", 1000);
        var two = f.Chat("A", "two", 1000);

        var rows = f.Pipeline.Rename(
        [
            new RenameItem("A", one, "  "), new RenameItem("A", one, "one"), new RenameItem("A", "local_none", "x"),
            new RenameItem("C", one, "x"), new RenameItem("", "..", "x"), new RenameItem("A", two, "  renamed\r\ntwice "),
        ], []);

        Assert.Equal(["empty", "unchanged", "row-gone", "no-profile", "row-gone", ""], rows.Select(r => r.Reason));
        Assert.Equal("one", ChatHead.Read(f.Record("A", one))!.FirstValue("title"));
        Assert.Equal("renamed twice", ChatHead.Read(f.Record("A", two))!.FirstValue("title"));
    }
}
