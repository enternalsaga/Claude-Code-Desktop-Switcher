using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>Open folder, Reveal file and Export Markdown over temp folders, with a fake Explorer.</summary>
public sealed class ChatFileTests : IDisposable
{
    private const string Id = "abcdef12-3456-7890-abcd-ef1234567890";

    private readonly TempFolder tmp = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly List<(string, string)> started = [];
    private readonly Dictionary<string, ChatFile> chats = [];
    private readonly Dispatcher calls;

    public ChatFileTests()
    {
        calls = new Dispatcher(new WriteGate(() => true), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        ChatFileEndpoints.Register(calls, () => new ChatFileServices((_, _, chatId) => chats.GetValueOrDefault(chatId),
            (program, arguments) => started.Add((program, arguments))));
    }

    public void Dispose() => tmp.Dispose();

    private async Task<JsonElement> Send(string method, object args) => JsonDocument.Parse((await calls.DispatchAsync(
        JsonSerializer.Serialize(new { id = 1, method, @params = args })))!).RootElement.GetProperty("result");

    private static object At(string chatId) => new { harness = "claude", profileId = "Default", chatId };

    private ChatFile ClaudeChat(string folder)
    {
        string Line(object o) => JsonSerializer.Serialize(o) + "\n";
        tmp.Write($@"projects\D--p\{Id}.jsonl",
            Line(new { type = "user", timestamp = "2026-12-01T08:00:00Z", message = new { role = "user", content = "Fix the build" } }) +
            Line(new { type = "assistant", message = new { role = "assistant", content = new object[]
            {
                new { type = "thinking", thinking = "private thought" },
                new { type = "text", text = "Looking." },
                new { type = "tool_use", id = "t1", name = "Bash", input = new { command = "dotnet\nbuild" } },
            } } }) +
            Line(new { type = "user", message = new { role = "user", content = new object[]
            {
                new { type = "tool_result", tool_use_id = "t1", content = "SECRET-OUTPUT" },
            } } }));
        var listed = new ListedChat("local_x", "Fix: the <build>?", folder, 1_764_580_000_000, null, null, "Default", Id);
        return ChatFileEndpoints.Claude(listed, "Default", Path.Combine(tmp.Path, "projects"));
    }

    private async Task<JsonElement> Export(string folder, params string[] ids)
    {
        await Send("chatFile.export", new { harness = "claude", chats = ids.Select(id => new { profileId = "Default", chatId = id }), folder });
        while (posted.TryTake(out var message, TimeSpan.FromSeconds(10)))
            if (message.GetProperty("event").GetString() == "job.done") return message.GetProperty("data").GetProperty("result").GetProperty("rows");
        throw new TimeoutException("no job.done");
    }

    [Fact]
    public async Task ExportWritesWhatWasSaidAndNeverWritesOver()
    {
        chats["local_x"] = ClaudeChat(tmp.Path);
        var folder = Directory.CreateDirectory(Path.Combine(tmp.Path, "out")).FullName;
        var source = File.ReadAllBytes(chats["local_x"].Path!);

        var rows = await Export(folder, "local_x", "local_x", "missing");

        Assert.Equal(["done", "done", "failed"], rows.EnumerateArray().Select(r => r.GetProperty("status").GetString()));
        var first = rows[0].GetProperty("file").GetString()!;
        Assert.Equal("Fix the build-abcdef12.md", Path.GetFileName(first));
        Assert.Equal("Fix the build-abcdef12 (2).md", Path.GetFileName(rows[1].GetProperty("file").GetString()!));
        var text = File.ReadAllText(first);
        Assert.StartsWith("# Fix: the <build>?\n\n- Harness: Claude\n- Profile: Default\n", text);
        Assert.Contains($"- Folder: {tmp.Path}\n", text);
        Assert.Contains("- Created: ", text);
        Assert.Contains("- Last active: ", text);
        Assert.Contains("## User\n\nFix the build\n\n## Assistant\n\nLooking.\n\n- tool `Bash`: dotnet build\n", text);
        Assert.DoesNotContain("private thought", text);
        Assert.DoesNotContain("SECRET-OUTPUT", text);
        Assert.Equal(source, File.ReadAllBytes(chats["local_x"].Path!));
    }

    [Fact]
    public async Task CodexRolloutsAndAntigravityTranscriptsExportToo()
    {
        var rollout = Path.Combine(tmp.Path, "rollout.jsonl");
        File.WriteAllText(rollout, JsonSerializer.Serialize(new { type = "response_item",
            payload = new { type = "message", role = "user", content = new[] { new { type = "input_text", text = "hello codex" } } } }));
        tmp.Write($@"agy\brain\{Id}\.system_generated\logs\transcript.jsonl",
            JsonSerializer.Serialize(new { type = "USER_INPUT", content = "hello agy" }));
        tmp.Write($@"agy\conversations\{Id}.pb", "x");
        chats["c"] = ChatFileEndpoints.Codex(new ListedChat("c", "c", null, 0, null, null), "P", rollout);
        chats["a"] = ChatFileEndpoints.Antigravity(new ListedChat(Id, "a", null, 0, null, null), "P", Path.Combine(tmp.Path, "agy"));
        chats["old"] = ChatFileEndpoints.Antigravity(new ListedChat("none", "old", null, 0, null, null), "P", Path.Combine(tmp.Path, "agy"));
        var folder = Directory.CreateDirectory(Path.Combine(tmp.Path, "out")).FullName;

        var rows = await Export(folder, "c", "a", "old");

        Assert.Contains("hello codex", File.ReadAllText(rows[0].GetProperty("file").GetString()!));
        Assert.Contains("hello agy", File.ReadAllText(rows[1].GetProperty("file").GetString()!));
        Assert.Equal("failed", rows[2].GetProperty("status").GetString());
    }

    [Fact]
    public async Task ExplorerIsAskedForTheFolderAndForTheFile()
    {
        chats["local_x"] = ClaudeChat(tmp.Path);
        chats["gone"] = ClaudeChat(Path.Combine(tmp.Path, "not-there"));

        var info = await Send("chatFile.info", At("local_x"));
        Assert.Equal(Id, info.GetProperty("sessionId").GetString());
        Assert.Equal(JsonValueKind.Null, info.GetProperty("folderWhy").ValueKind);
        Assert.Equal("done", (await Send("chatFile.openFolder", At("local_x"))).GetProperty("status").GetString());
        Assert.Equal("done", (await Send("chatFile.reveal", At("local_x"))).GetProperty("status").GetString());
        Assert.Equal([("explorer.exe", $"\"{tmp.Path}\""), ("explorer.exe", $"/select,\"{chats["local_x"].Path}\"")], started);

        started.Clear();
        Assert.Equal("The folder no longer exists.", (await Send("chatFile.info", At("gone"))).GetProperty("folderWhy").GetString());
        Assert.Equal("failed", (await Send("chatFile.openFolder", At("gone"))).GetProperty("status").GetString());
        Assert.Equal("failed", (await Send("chatFile.reveal", At("unknown"))).GetProperty("status").GetString());
        Assert.Empty(started);
    }
}
