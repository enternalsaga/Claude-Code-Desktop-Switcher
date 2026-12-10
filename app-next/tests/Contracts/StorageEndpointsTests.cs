using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

public sealed class StorageEndpointsTests : IDisposable
{
    private const string Id = "11111111-2222-3333-4444-555555555555";
    private readonly TempFolder temp = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;
    private readonly string transcript;
    private DateTimeOffset now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private ArchiveTargetSetting? target;
    private List<StorageArchiveList> archives = [];

    public StorageEndpointsTests()
    {
        transcript = temp.Write($@"claude\projects\D--p\{Id}.jsonl",
            """{"type":"user","cwd":"D:\\work\\proj","timestamp":"2026-12-01T00:00:00Z","message":{"role":"user","content":"measure me"}}""" + "\n");
        File.SetLastWriteTimeUtc(transcript, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        calls = new Dispatcher(new WriteGate(() => false), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        StorageEndpoints.Register(calls, () => new StorageContext(
            () => StorageInventory.Roots(Path.Combine(temp.Path, "claude"), [], [], []),
            Path.Combine(temp.Path, "switcher", "storage-cache.json"), () => target, () => archives, () => now));
    }

    public void Dispose() => temp.Dispose();

    private async Task<JsonElement> Send(string method) => JsonDocument.Parse((await calls.DispatchAsync(JsonSerializer.Serialize(
        new { id = 1, method, @params = new { } })))!).RootElement;

    private async Task<JsonElement> Run(string method)
    {
        await Send(method);
        while (posted.TryTake(out var message, TimeSpan.FromSeconds(10)))
            if (message.GetProperty("event").GetString() == "job.done") return message.GetProperty("data").GetProperty("result");
        throw new TimeoutException("no job.done");
    }

    [Fact]
    public async Task ScanListsTheSessionsAndKeepsItsCache()
    {
        var view = await Run("storage.scan");

        var session = Assert.Single(view.GetProperty("sessions").EnumerateArray());
        Assert.Equal("claude", session.GetProperty("harness").GetString());
        Assert.Equal("proj", session.GetProperty("folder").GetString());
        Assert.Equal("idle", session.GetProperty("state").GetString());
        Assert.Equal(0, session.GetProperty("profiles").GetArrayLength());
        Assert.True(session.GetProperty("bytes").GetInt64() > 0);
        var cli = view.GetProperty("profiles").EnumerateArray().Last();
        Assert.Equal("CLI / no profile", cli.GetProperty("name").GetString());
        Assert.Equal(1, cli.GetProperty("sessions").GetInt32());
        Assert.True(File.Exists(Path.Combine(temp.Path, "switcher", "storage-cache.json")));
    }

    [Fact]
    public async Task ASessionWrittenInTheLastHalfHourIsRecent()
    {
        now = new DateTimeOffset(File.GetLastWriteTimeUtc(transcript), TimeSpan.Zero).AddMinutes(10);

        var view = await Run("storage.scan");

        Assert.Equal("recent", view.GetProperty("sessions")[0].GetProperty("state").GetString());
    }

    [Fact]
    public async Task ArchivedRowsOfEveryStoreAreListedNewestFirstAndABrokenStoreIsANote()
    {
        static ArchiveRow Row(string key, string at) => new(key, "claude", "", 100, 40, null, at, "m", "", "", "");
        archives =
        [
            new("Local archives", _ => "local", () => [Row("claude:old", "2026-11-01T00:00:00Z")]),
            new("Broken", _ => "x", () => throw new StorageException("the index cannot be read")),
            new("Drive archives", _ => "drive", () => [Row("claude:new", "2026-12-01T00:00:00Z")]),
        ];

        var view = await Run("storage.archived");

        var rows = view.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(["claude:new", "claude:old"], rows.Select(r => r.GetProperty("key").GetString()));
        Assert.Equal("claude:new", rows[0].GetProperty("title").GetString());
        Assert.Equal(60, rows[0].GetProperty("saved").GetInt64());
        Assert.Equal("Broken: the index cannot be read", view.GetProperty("notes")[0].GetString());
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("drive", "", "Google Drive (encrypted)")]
    [InlineData("local", @"D:\Archive", @"D:\Archive")]
    public async Task TheArchiveTargetReadsAsText(string? kind, string? path, string? text)
    {
        target = kind is null ? null : new ArchiveTargetSetting(kind, path!);

        var reply = await Send("storage.target");

        Assert.Equal(text, reply.GetProperty("result").GetProperty("text").GetString());
    }
}
