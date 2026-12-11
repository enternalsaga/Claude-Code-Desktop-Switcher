using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-33: where each Storage session was made. Temp folders only.</summary>
public sealed class StorageSourceTests : IDisposable
{
    private const string Listed = "00000000-0000-4000-8000-000000000001", Earlier = "00000000-0000-4000-8000-000000000002",
        Command = "00000000-0000-4000-8000-000000000003", NoRow = "00000000-0000-4000-8000-000000000004";
    private readonly TempFolder tmp = new();

    public void Dispose() => tmp.Dispose();

    private string In(params string[] parts) => Path.Combine([tmp.Path, .. parts]);

    private StorageRoots Roots(IReadOnlyList<StorageHome>? codex = null, IReadOnlyList<StorageHome>? agy = null) =>
        new(In("projects"), [new("Work", "Work", In("sessions"), false, In("data"))], codex ?? [], agy ?? []);

    private Dictionary<string, string> Sources(StorageRoots roots) => StorageInventory.Get(roots).Sessions.ToDictionary(s => s.Id, s => s.Source);

    private void Transcript(string id) => tmp.Write($@"projects\D--p\{id}.jsonl", "{}\n");

    private void Record(string name, string json) => tmp.Write($@"sessions\acc\org\{name}.json", json);

    [Fact]
    public void ClaudeIsDesktopWhenARecordListsItNowOrBeforeAResume()
    {
        foreach (var id in (string[])[Listed, Earlier, Command]) Transcript(id);
        Record("local_1", $$"""{"cliSessionId":"{{Listed}}","priorCliSessionIds":["{{Earlier}}"]}""");

        var sources = Sources(Roots());

        Assert.Equal("Desktop", sources[Listed]);
        Assert.Equal("CLI", sources[Command]);
        Assert.False(sources.ContainsKey(Earlier)); // joined to its chat

        // a record that cannot be read stops the join, and the earlier transcript is still a Desktop one
        Record("local_2", "{ half");
        Assert.Equal("Desktop", Sources(Roots())[Earlier]);
    }

    [Fact]
    public void CodexIsTheThreadsOwnSource()
    {
        var home = Directory.CreateDirectory(In("codex")).FullName;
        CodexFixture.Execute(Path.Combine(home, "state_5.sqlite"),
            "create table threads (id text primary key, cwd text, title text, name text, archived integer, created_at integer, updated_at integer, updated_at_ms integer, source text); " +
            $"insert into threads (id, source) values ('{Listed}', 'vscode'); " +
            $$$"""insert into threads (id, source) values ('{{{Earlier}}}', '{"subagent":{}}'); insert into threads (id, source) values ('{{{Command}}}', '');""");
        tmp.Write($@"codex\sessions\rollout-2026-01-01T00-00-00-{NoRow}.jsonl", "{}\n");

        var sources = Sources(Roots(codex: [new("Default", "Default", home)]));

        Assert.Equal("VS Code", sources[Listed]);
        Assert.Equal("Other", sources[Earlier]);
        Assert.Equal("Other", sources[Command]);
        Assert.Equal("Other", sources[NoRow]);
    }

    // "CLI" is spelled as Claude's, so the filter has one entry for both
    [Theory]
    [InlineData("cli", "CLI")]
    [InlineData("vscode", "VS Code")]
    [InlineData("exec", "Exec")]
    [InlineData("other", "Other")]
    [InlineData("""{"subagent":{}}""", "Other")]
    [InlineData(null, "Other")]
    [InlineData("appServer", "AppServer")]
    public void ACodexSourceHasOneSpelling(string? source, string name) => Assert.Equal(name, CodexChats.SourceName(source));

    [Fact]
    public void AntigravityIsTheAppOrTheIde()
    {
        tmp.Write(@"app\conversations\one.pb", "x");
        tmp.Write(@"ide\conversations\two.pb", "x");
        tmp.Write(@"own\conversations\three.pb", "x");

        var sources = Sources(Roots(agy: [new("app", "Antigravity", In("app")), new("ide", "Antigravity IDE", In("ide"), "ide"), new("Work", "Work", In("own"), "app")]));

        Assert.Equal("App", sources["one"]);
        Assert.Equal("IDE", sources["two"]);
        Assert.Equal("App", sources["three"]);
    }
}
