using System.Text.Json;
using Switcher.Core;

namespace Switcher.Tests.Contracts;

/// <summary>The mirror methods over a temp folder and fake chats: no real transcript, app or config is touched.</summary>
public sealed class MirrorEndpointsTests : IDisposable
{
    private readonly string temp = Directory.CreateTempSubdirectory("switcher-mirror-").FullName;
    private readonly Dispatcher calls;
    private readonly List<string> opened = [];
    private bool oldRunning;

    public MirrorEndpointsTests()
    {
        calls = new Dispatcher(new WriteGate(() => oldRunning), _ => { });
        MirrorEndpoints.Register(calls, () => new MirrorServices(
            At("live-mirror"), new WriteGate(() => oldRunning), Find,
            () => new MirrorService(At("live-mirror"), MirrorReaders.Default()), id => id == "Default", opened.Add, Tick: null));
    }

    public void Dispose() => Directory.Delete(temp, true);

    private string At(string relative) => Path.Combine(temp, relative);

    // every chat id but "gone" has a one-message Antigravity transcript
    private MirrorChat? Find(string harness, string profileId, string chatId)
    {
        if (chatId == "gone") return null;
        var log = At($@"data\brain\{chatId}\.system_generated\logs\transcript.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        File.WriteAllText(log, """{"type":"USER_INPUT","content":"hello"}""" + "\n");
        return new MirrorChat("antigravity", chatId, "A chat", temp, "app", DataDir: At("data"));
    }

    private async Task<JsonElement> Send(string method, object parameters) => JsonDocument.Parse((await calls.DispatchAsync(
        JsonSerializer.Serialize(new { id = 1, method, @params = parameters })))!).RootElement;

    private async Task<JsonElement> Result(string method, object parameters) => (await Send(method, parameters)).GetProperty("result");

    private Task<JsonElement> Pin(string chatId) => Result("mirror.pin", new { harness = "agy", profileId = "app", chatId });

    private async Task<JsonElement[]> Pins() => (await Result("mirror.status", new { })).GetProperty("pins").EnumerateArray().ToArray();

    [Fact]
    public async Task PinsAreLimitedShownInTheColumnAndRemoved()
    {
        Assert.Empty(await Pins());
        Assert.True((await Result("mirror.chat", new { harness = "agy", profileId = "app", chatId = "c1" })).GetProperty("canPin").GetBoolean());
        Assert.False((await Result("mirror.chat", new { harness = "agy", profileId = "app", chatId = "gone" })).GetProperty("canPin").GetBoolean());

        for (var i = 1; i <= 5; i++) Assert.Equal("done", (await Pin($"c{i}")).GetProperty("status").GetString());
        Assert.Contains("already pinned", (await Pin("c1")).GetProperty("reason").GetString());
        Assert.Contains("5 chats are already pinned", (await Pin("c6")).GetProperty("reason").GetString());
        Assert.Contains("no transcript", (await Pin("gone")).GetProperty("reason").GetString());

        var pins = await Pins();
        Assert.Equal(5, pins.Length);
        Assert.Equal("agy", pins[0].GetProperty("harness").GetString());
        Assert.StartsWith("Live", pins[0].GetProperty("text").GetString());
        var state = await Result("mirror.chat", new { harness = "agy", profileId = "app", chatId = "c1" });
        Assert.True(state.GetProperty("pinned").GetBoolean() && state.GetProperty("canOpen").GetBoolean());

        await Result("mirror.open", new { harness = "agy", chatId = "c1" });
        Assert.EndsWith(".md", Assert.Single(opened));

        await Result("mirror.unpin", new { harness = "agy", chatId = "c1" });
        Assert.Equal(4, (await Pins()).Length);
    }

    [Fact]
    public async Task ReflectDeepLinksIntoTheDefaultCodexAndHandsTheRestThePrompt()
    {
        await Pin("c1");
        Task<JsonElement> Reflect(string targetHarness, string targetProfileId) =>
            Result("mirror.reflect", new { harness = "agy", chatId = "c1", targetHarness, targetProfileId });

        Assert.Equal("deeplink", (await Reflect("codex", "Default")).GetProperty("mode").GetString());
        Assert.StartsWith("codex://threads/new?prompt=", Assert.Single(opened));

        var other = await Reflect("codex", "work");
        Assert.Equal("clipboard", other.GetProperty("mode").GetString());
        Assert.Contains("read_session_tail", other.GetProperty("prompt").GetString());

        Assert.Contains("open that folder first", (await Reflect("agy", "ide")).GetProperty("prompt").GetString());
        Assert.Single(opened);
    }

    [Fact]
    public void ACodexChatIsFoundByItsIdInTheThreadsTable()
    {
        var home = At("codex");
        Directory.CreateDirectory(home);
        var rollout = At("rollout.jsonl");
        File.WriteAllText(rollout, "{}\n");
        Switcher.Tests.Core.CodexFixture.Execute(Path.Combine(home, "state_5.sqlite"),
            "create table threads (id text primary key, name text, title text, cwd text, rollout_path text); " +
            $@"insert into threads values('t1', '', 'First words', '\\?\C:\work', '{rollout}')");
        var profile = new CodexProfile("Default", "Default", true, home, null, null);

        var chat = MirrorServices.CodexChat(profile, "t1")!;

        Assert.Equal(("codex", "First words", @"C:\work", rollout), (chat.Harness, chat.Title, chat.Cwd, chat.RolloutPath));
        Assert.Equal(rollout, MirrorPins.Source(chat));
        Assert.Null(MirrorServices.CodexChat(profile, "t2"));
    }

    [Fact]
    public async Task WhileTheOldSwitcherRunsNothingIsWritten()
    {
        await Pin("c1");
        var file = At(@"live-mirror\pins.json");
        var before = File.ReadAllText(file);

        oldRunning = true;
        Assert.False((await Send("mirror.pin", new { harness = "agy", profileId = "app", chatId = "c2" })).GetProperty("ok").GetBoolean());
        Assert.False((await Send("mirror.unpin", new { harness = "agy", chatId = "c1" })).GetProperty("ok").GetBoolean());
        Assert.Equal("Live", Assert.Single(await Pins()).GetProperty("text").GetString());
        Assert.Equal(before, File.ReadAllText(file));
        Assert.Empty(opened);
        // opening the file writes nothing, so it is not refused
        Assert.Equal("done", (await Result("mirror.open", new { harness = "agy", chatId = "c1" })).GetProperty("status").GetString());
        Assert.Single(opened);
    }
}
