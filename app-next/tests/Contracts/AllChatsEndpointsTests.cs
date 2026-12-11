using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>The merged lists over temp folders: no real profile, chat or app is touched.</summary>
public sealed class AllChatsEndpointsTests : IDisposable
{
    private const string Listed = "11111111-1111-1111-1111-111111111111";
    private const string Earlier = "22222222-2222-2222-2222-222222222222";
    private const string Typed = "33333333-3333-3333-3333-333333333333";

    private readonly TempFolder tmp = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;
    private IReadOnlyList<ChatSource> sources = [];

    public AllChatsEndpointsTests()
    {
        calls = new Dispatcher(new WriteGate(() => true), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        AllChatsEndpoints.Register(calls, _ => sources);
    }

    public void Dispose() => tmp.Dispose();

    private async Task<JsonElement> Send(string method) => JsonDocument.Parse((await calls.DispatchAsync(
        JsonSerializer.Serialize(new { id = 1, method, @params = new { harness = "claude" } })))!).RootElement.GetProperty("result");

    private async Task<JsonElement> Refresh()
    {
        await Send("allChats.refresh");
        while (posted.TryTake(out var message, TimeSpan.FromSeconds(10)))
            if (message.GetProperty("event").GetString() == "job.done") return message.GetProperty("data").GetProperty("result");
        throw new TimeoutException("no job.done");
    }

    private static List<(string, string, string)> Rows(JsonElement result) => result.GetProperty("chats").EnumerateArray()
        .Select(c => (c.GetProperty("id").GetString()!, c.GetProperty("profileName").GetString()!, c.GetProperty("source").GetString()!))
        .ToList();

    private void Record(string profileRoot, string cli, string title, string? prior = null) => tmp.Write(
        $@"{profileRoot}\account\org\local_{cli}.json",
        JsonSerializer.Serialize(new { sessionId = "local_" + cli, cliSessionId = cli, title, cwd = @"D:\p", lastActivityAt = 2000,
            priorCliSessionIds = prior is null ? [] : new[] { prior } }));

    private void Transcript(string cli, string text) => tmp.Write($@"projects\D--p\{cli}.jsonl", JsonSerializer.Serialize(
        new { type = "user", cwd = @"D:\p", timestamp = "2026-12-01T00:00:00Z", message = new { role = "user", content = text } }) + "\n");

    [Fact]
    public async Task ClaudeJoinsEveryProfileAndTheCommandLineChats()
    {
        Record(@"local\Claude\claude-code-sessions", Listed, "Both have it", Earlier);
        Record(@"local\Claude-Data\Work\claude-code-sessions", Listed, "Both have it");
        foreach (var id in new[] { Listed, Earlier, Typed }) Transcript(id, "hello from " + id[..2]);
        var settings = new SettingsStore(Path.Combine(tmp.Path, "settings.json"));
        var paths = new ProfilePaths(Path.Combine(tmp.Path, "local"), Path.Combine(tmp.Path, @"local\Claude"), false);
        Directory.CreateDirectory(paths.ProfilePath("Work"));
        var profiles = new ProfilesList(paths, settings, () => new Dictionary<string, int>());
        foreach (var p in profiles.Get(skipStatus: true))
            if (p.Id != "Default") Record(Path.GetRelativePath(tmp.Path, profiles.SessionRoot(p)), Listed, "Both have it");
        sources = AllChatsEndpoints.Claude(profiles, Path.Combine(tmp.Path, "projects"), new ScanCache());

        var result = await Refresh();

        var rows = Rows(result);
        // one row per profile, none for what a record lists now or listed before a resume
        Assert.Equal([("local_" + Listed, "Default", "Desktop"), ("local_" + Listed, "Work", "Desktop"), (Typed, "", "CLI")],
            rows.OrderBy(r => r.Item2.Length == 0).ThenBy(r => r.Item2));
        var project = Assert.Single(result.GetProperty("projects").EnumerateArray());
        Assert.Equal(rows.Count, project.GetProperty("count").GetInt32());
        Assert.Equal(0, result.GetProperty("unread").GetArrayLength());

        // the lists that were read are there at once the next time
        var kept = await Send("allChats.list");
        Assert.Equal(rows, Rows(kept));
        Assert.True(kept.GetProperty("fromCache").GetBoolean());
    }

    [Fact]
    public async Task ATreeStaysWholeAndAProfileThatCannotBeReadIsNamed()
    {
        ListedChat Chat(string id, double at, string? parent = null) => new(id, id, @"D:\p", at, parent, null, Source: "cli");
        var good = ChatSnapshot.Of([Chat("old", 1), Chat("child", 5, "old")], DateTime.UtcNow);
        var other = ChatSnapshot.Of([Chat("new", 9)], DateTime.UtcNow);
        sources =
        [
            new("a", "A", () => good, _ => good, c => c.Source!),
            new("b", "B", () => other, _ => other, c => c.Source!),
            new("c", "C", () => null, _ => throw new IOException("locked"), _ => "cli"),
        ];

        var result = await Refresh();

        Assert.Equal(["new", "old", "child"], Rows(result).Select(r => r.Item1));
        Assert.Equal([0, 0, 1], result.GetProperty("chats").EnumerateArray().Select(c => c.GetProperty("depth").GetInt32()));
        Assert.Equal(["C"], result.GetProperty("unread").EnumerateArray().Select(u => u.GetString()));
    }

    [Fact]
    public async Task CodexAndAntigravityRowsSayWhereEachChatWasMade()
    {
        using var codex = new CodexFixture();
        var home = codex.ChatHome();
        var snapshotSources = new[] { new ChatSource("fx", "Fixture", () => null, _ => CodexEndpoints.ReadProfile(home),
            c => c.Source ?? "other") };
        sources = snapshotSources;
        var rows = Rows(await Refresh());
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.NotEqual("", r.Item3));

        tmp.Write(@"Programs\Antigravity IDE\Antigravity IDE.exe", "");
        tmp.Write(@"user\.gemini\antigravity-ide\conversations\44444444-4444-4444-4444-444444444444.pb", "x");
        var agy = new AgyProfiles(Path.Combine(tmp.Path, "Programs"), Path.Combine(tmp.Path, "user"), _ => null, _ => "1");
        sources = AllChatsEndpoints.Antigravity(agy);
        Assert.Equal([("44444444-4444-4444-4444-444444444444", "Antigravity IDE", "IDE")], Rows(await Refresh()));
    }
}
