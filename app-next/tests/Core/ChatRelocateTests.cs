using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-47: a Claude chat whose folder is gone is pointed at another one: the records only, every profile or none.</summary>
public sealed class ChatRelocateTests : IDisposable
{
    private readonly ChatPipelineFixture f = new();
    private string gone => Path.Combine(f.Temp.Path, "moved-away", "proj");
    private string there => Directory.CreateDirectory(Path.Combine(f.Temp.Path, "right-here")).FullName;

    public void Dispose() => f.Dispose();

    private static string Json(string path) => path.Replace("\\", "\\\\");

    // a record with the folder in the places Claude Desktop keeps it
    private string Write(string profile, string id, string cwd, string? cli = null)
    {
        var file = f.Record(profile, id);
        var cliId = cli ?? ChatPipelineFixture.CliOf("one");
        File.WriteAllText(file, $"{{\"sessionId\":\"{id}\",\"cliSessionId\":\"{cliId}\",\"title\":\"one\",\"cwd\":\"{Json(cwd)}\",\"originCwd\":\"{Json(cwd)}\"," +
            $"\"gitAnchorsFolderRealpath\":\"{Json(cwd)}\",\"realPath\":\"{Json(cwd)}\"," +
            $"\"folders\":[{{\"cwd\":\"{Json(cwd)}\",\"realPath\":\"{Json(cwd)}\",\"note\":\"{Json(cwd)}\\\\sub\"}}],\"lastActivityAt\":1000}}");
        return file;
    }

    private RelocateResult One(string profile, string id, string folder, params string[] cliFolders) =>
        Assert.Single(f.Pipeline.Relocate([new RelocateItem(profile, id)], folder, cliFolders));

    private string Chat(string profile = "A", string cwd = "")
    {
        var id = f.Chat(profile, "one", 1000);
        Write(profile, id, cwd.Length > 0 ? cwd : gone);
        return id;
    }

    [Fact]
    public void The_folder_fields_of_the_record_are_replaced_and_the_note_and_the_transcript_are_not()
    {
        var id = Chat();
        var transcript = Directory.GetFiles(Path.Combine(f.Home, "projects"), "*.jsonl", SearchOption.AllDirectories);
        var transcriptBefore = transcript.Select(File.ReadAllBytes).ToList();
        var before = File.ReadAllText(f.Record("A", id));

        var row = One("A", id, there);

        Assert.Equal("done", row.Status);
        var text = File.ReadAllText(f.Record("A", id));
        Assert.Equal(before.Replace($"\"{Json(gone)}\"", $"\"{Json(there)}\""), text);
        Assert.Contains($"\"note\":\"{Json(gone)}\\\\sub\"", text);
        var head = ChatHead.Read(f.Record("A", id))!;
        Assert.Equal(there, head.FirstValue("cwd"));
        Assert.Equal(there, head.FirstValue("originCwd"));
        Assert.Equal(transcriptBefore, transcript.Select(File.ReadAllBytes).ToList());
        // the pipeline's backup of what was replaced
        Assert.Contains(Directory.GetFiles(Path.Combine(f.Temp.Path, "switcher"), "*", SearchOption.AllDirectories), b => File.ReadAllText(b) == before);
    }

    [Fact]
    public void Every_profile_that_lists_the_session_gets_the_same_folder_or_none_does()
    {
        var id = Chat("A");
        Write("B", id, gone);
        var names = f.Pipeline.RelocateProfiles([new RelocateItem("A", id)]).Select(p => p.Id).Order().ToList();
        Assert.Equal(["A", "B"], names);

        Assert.Equal("done", One("A", id, there).Status);
        Assert.Equal(there, ChatHead.Read(f.Record("B", id))!.FirstValue("cwd"));
    }

    [Fact]
    public void A_profile_that_is_open_refuses_the_whole_chat_and_names_it()
    {
        var id = Chat("A");
        Write("B", id, gone);
        f.Open.Add("B");
        var before = f.Files();

        var row = One("A", id, there);

        Assert.Equal(("skipped", "profile-running"), (row.Status, row.Reason));
        Assert.Equal(["B"], row.WaitFor!);
        Assert.Equal(before, f.Files());
    }

    [Fact]
    public void A_record_that_cannot_be_replaced_takes_the_others_back()
    {
        var id = Chat("A");
        // the folder spelled with a JSON escape is not found by an exact text match: the record cannot be said to keep the new folder
        File.WriteAllText(f.Record("B", id), File.ReadAllText(f.Record("A", id)).Replace("\"cwd\":\"" + Json(gone) + "\"", "\"cwd\":\"" + Json(gone).Replace("m", "\\u006d") + "\""));
        var before = f.Files();

        var row = One("A", id, there);

        Assert.Equal("failed", row.Status);
        // the backups the transaction made stay; every file that was there is as it was
        var after = f.Files();
        Assert.All(before, kv => Assert.Equal(kv.Value, after[kv.Key]));
    }

    [Fact]
    public void What_cannot_be_relocated_is_refused_and_nothing_is_written()
    {
        var id = Chat();
        var exists = f.Chat("A", "two", 1000);
        Write("A", exists, there, ChatPipelineFixture.CliOf("two"));
        var before = f.Files();

        Assert.Equal("folder-missing", One("A", id, Path.Combine(f.Temp.Path, "nowhere")).Reason);
        Assert.Equal("folder-missing", One("A", id, "relative").Reason);
        Assert.Equal(ChatPipeline.CliKeepsFolder, One("", ChatPipelineFixture.CliOf("one"), there).Reason);
        Assert.Equal("folder-exists", One("A", exists, there).Reason);
        Assert.Equal("no-profile", One("Z", id, there).Reason);
        Assert.Equal("row-gone", One("A", "local_nothing", there).Reason);
        Assert.Contains("CLI is running", One("A", id, there, gone).Reason);
        Assert.Contains("CLI is running", One("A", id, there, there).Reason);
        Assert.Contains("could not be read", One("A", id, there, "*").Reason);
        using (new FileStream(f.Record("A", id), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal("file-in-use", One("A", id, there).Reason);
        Assert.Equal(before, f.Files());
    }
}
