using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

public sealed class AntigravityChatsTests : IDisposable
{
    private readonly AntigravityFixture fx = new();
    public void Dispose() => fx.Dispose();

    // the golden files keep the PowerShell shape: role, text, ts and a tool only where there is one
    private static JsonArray Shape(IEnumerable<TranscriptEntry> entries) => new(entries.Select(e => (JsonNode)ClaudeExport.Json(e)).ToArray());

    private static void Same(JsonNode expected, JsonNode actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"expected {expected.ToJsonString()}\ngot      {actual.ToJsonString()}");

    [Fact]
    public void Protobuf_gives_the_same_leaves()
    {
        foreach (var item in AntigravityFixture.Golden("proto").AsArray())
        {
            var leaves = AgyProto.Leaves(Convert.FromHexString(item!["hex"]!.ToString()));
            var expected = item["leaves"] as JsonArray;
            Assert.Equal(expected is null, leaves is null);
            Assert.Equal(expected?.Select(l => (l!["path"]!.ToString(), l["text"]!.ToString())) ?? [], leaves?.Select(l => (l.Path, l.Text)) ?? []);
        }
    }

    [Fact]
    public void A_database_reads_as_the_same_entries()
    {
        var golden = AntigravityFixture.Golden("database");
        var database = fx.At(@"db\conv.db");
        AntigravityFixture.Database(database, golden["sql"]!);
        Same(golden["entries"]!, Shape(AgyProto.Entries(database)));
    }

    [Fact]
    public void The_transcript_reads_as_the_same_entries()
    {
        var golden = AntigravityFixture.Golden("transcript");
        var read = AgyTranscript.Read(Path.Combine(AppContext.BaseDirectory, "RepoFixtures", "xharness", "agy-transcript.jsonl"));
        Same(golden["entries"]!, Shape(read.Entries));
        Assert.Equal((int)golden["skipped"]!, read.Skipped);
    }

    [Fact]
    public void Arguments_user_text_and_workspaces_match()
    {
        foreach (var item in AntigravityFixture.Golden("toolArgs").AsArray())
            Assert.Equal(item!["arg"]!.ToString(), AgyTranscript.ToolArgOfJson(item["json"]!.ToString()));
        foreach (var item in AntigravityFixture.Golden("userTexts").AsArray())
            Assert.Equal(item!["text"]!.ToString(), AgyTranscript.UserText(item["content"]!.ToString()));
        foreach (var item in AntigravityFixture.Golden("workspaces").AsArray())
            Assert.Equal(item!["path"]?.ToString(), AgyChats.FirstWorkspace(item["uris"]!.ToString()));
    }

    [Fact]
    public void The_chat_list_matches()
    {
        var golden = AntigravityFixture.Golden("chats");
        var data = fx.At("antigravity");
        var written = DateTime.Parse(golden["written"]!.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        foreach (var file in golden["files"]!.AsArray())
            File.SetLastWriteTimeUtc(fx.Temp.Write(Path.Combine("antigravity", "conversations", file!.ToString()), "x"), written);
        foreach (var (name, text) in golden["brain"]!.AsObject()) fx.Temp.Write(Path.Combine("antigravity", "brain", name.Replace('/', '\\')), text!.ToString());
        AntigravityFixture.Database(Path.Combine(data, "conversation_summaries.db"), golden["sql"]!);

        var list = AgyChats.List(fx.Profile(dataDir: data));
        var actual = JsonSerializer.SerializeToNode(list.Select(c => new { c.ChatId, c.Title, c.Cwd, c.Activity, c.Parent, c.Format }), JsonSerializerOptions.Web)!;
        // Departure from PowerShell (S19): a chat nothing names is "Untitled chat", never titled by its id
        var expected = golden["list"]!.DeepClone();
        var unnamed = expected.AsArray().Single(c => (string?)c!["title"] == (string?)c["chatId"])!;
        unnamed["title"] = "Untitled chat";
        Same(expected, actual);
    }

    [Fact]
    public void A_missing_or_broken_summaries_database_falls_back_to_the_files()
    {
        var ide = fx.Profile("ide");
        Assert.Empty(AgyChats.List(ide));
        fx.Temp.Write(@"home\.gemini\antigravity-ide\conversations\ddd.db", "x");
        fx.Temp.Write(@"home\.gemini\antigravity-ide\brain\ddd\walkthrough.md", "# IDE walkthrough");
        Assert.Equal("IDE walkthrough", Assert.Single(AgyChats.List(ide)).Title);

        fx.Temp.Write(@"home\.gemini\antigravity-ide\conversation_summaries.db", "not a database");
        var log = new List<string>();
        Assert.Equal("ddd", Assert.Single(AgyChats.List(ide, log.Add)).ChatId);
        Assert.NotEmpty(log);
    }

    private sealed class Opens(List<string> exes, bool shows) : IAgySystem
    {
        public void Start(string exe, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?> env, bool shell) => exes.Add(exe);
        public bool ShowWindow(int pid) => shows;
    }

    [Fact]
    public void Installs_are_found_and_a_running_app_is_focused_instead_of_started()
    {
        Assert.Empty(fx.Profiles.Get());
        fx.Temp.Write(@"Programs\Antigravity\Antigravity.exe", "fake");
        fx.Temp.Write(@"Programs\Antigravity IDE\Antigravity IDE.exe", "fake");
        var found = fx.Profiles.Get();
        Assert.Equal(["app", "ide"], found.Select(p => p.Id));
        Assert.Equal(fx.At(@"home\.gemini\antigravity-ide"), found[1].DataDir);
        Assert.All(found, p => Assert.Null(p.Pid));

        var started = new List<string>();
        fx.Processes.Add(new ProcessInfo(200, 1, $"\"{fx.AppExe}\"", fx.AppExe));
        var app = fx.Profiles.Get()[0];
        Assert.Equal(200, app.Pid);
        Assert.Equal("focused", new AgyApp(fx.Profiles, new Opens(started, true), fx.Guard).Start(app));
        Assert.Empty(started);
        // running without a window: started again, the single-instance app forwards it
        Assert.Equal("started", new AgyApp(fx.Profiles, new Opens(started, false), fx.Guard).Start(app));
        Assert.Equal([fx.AppExe], started);
    }
}
