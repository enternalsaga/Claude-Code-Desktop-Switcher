using System.Diagnostics;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>UI-50D: "-Export sizes" and "-Open storage".</summary>
public sealed class SizesExportTests : IDisposable
{
    private const string Id = "11111111-2222-3333-4444-555555555555";
    private readonly TempFolder temp = new();
    private readonly string transcript, record, zip, output;
    private readonly DateTimeOffset now = new(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);
    private readonly List<string> log = [];

    public SizesExportTests()
    {
        transcript = temp.Write($@"claude\projects\D--p\{Id}.jsonl",
            """{"type":"user","cwd":"D:\\work","timestamp":"2026-12-01T00:00:00Z","message":{"role":"user","content":"measure me"}}""" + "\n");
        temp.Write($@"claude\projects\D--p\{Id}\tool-results\big.txt", new string('x', 5000));
        record = temp.Write(@"profile\claude-code-sessions\account\org\local_a.json",
            $$"""{"cliSessionId":"{{Id}}","title":"Tệp lớn","lastActivityAt":1795000000000}""");
        zip = temp.Write(@"archives\codex\2026-11\codex_old.a1.harchive.zip", new string('z', 3000));
        temp.Write(@"archives\archive-index.jsonl",
            """{"key":"codex:old","harness":"codex","title":"Old one","bytes":9000,"zipBytes":3000,"lastActivity":1795000000000,"entry":"codex/2026-11/codex_old.a1.harchive.zip"}""" + "\n" +
            """{"key":"claude:gone","harness":"claude","title":"Gone","bytes":1,"entry":"claude/2026-11/gone.harchive.zip"}""" + "\n");
        output = Path.Combine(temp.Path, "sizes.json");
    }

    public void Dispose() => temp.Dispose();

    private StorageContext Context() => new(
        () => new StorageRoots(Path.Combine(temp.Path, "claude", "projects"),
            [new StorageClaudeRoot("Work", "Work", Path.Combine(temp.Path, "profile", "claude-code-sessions"), false, Path.Combine(temp.Path, "profile"))],
            [], []),
        Path.Combine(temp.Path, "switcher", "storage-cache.json"),
        () => new ArchiveTargetSetting("local", Path.Combine(temp.Path, "archives")), () => [], () => now);

    private static List<JsonElement> Items(JsonElement root, string harness, string category) => root.GetProperty("items").EnumerateArray()
        .Where(i => i.GetProperty("harness").GetString() == harness && i.GetProperty("category").GetString() == category).ToList();

    private JsonElement Export(Func<string, bool> remote, StorageRoots? roots = null)
    {
        Func<StorageContext> context = roots is null ? Context : () => Context() with { Roots = () => roots };
        Assert.Equal(0, SizesExport.Run(output, context, remote, log.Add));
        Assert.False(File.Exists(output + ".tmp"));
        return JsonDocument.Parse(File.ReadAllText(output)).RootElement.Clone();
    }

    [Fact]
    public void ItListsChatsAndLocalArchivesWithTheirSizes()
    {
        var root = Export(_ => false);

        Assert.Equal(1, root.GetProperty("schema").GetInt32());
        Assert.Equal(now, DateTimeOffset.Parse(root.GetProperty("generatedAt").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0, root.GetProperty("skippedRemote").GetInt32());
        var items = root.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);

        var chat = items[0];
        Assert.Equal(["harness", "category", "compacted", "profile", "id", "title", "bytes", "diskBytes", "path", "lastActivity"],
            chat.EnumerateObject().Select(p => p.Name));
        Assert.Equal("claude", chat.GetProperty("harness").GetString());
        Assert.Equal("chat", chat.GetProperty("category").GetString());
        Assert.False(chat.GetProperty("compacted").GetBoolean());
        Assert.Equal("Work", chat.GetProperty("profile").GetString());
        Assert.Equal($"claude:{Id}", chat.GetProperty("id").GetString());
        Assert.Equal("Tệp lớn", chat.GetProperty("title").GetString());
        var logical = new FileInfo(transcript).Length + 5000 + new FileInfo(record).Length;
        Assert.Equal(logical, chat.GetProperty("bytes").GetInt64());
        Assert.Equal(logical, chat.GetProperty("diskBytes").GetInt64());
        Assert.Equal(transcript, chat.GetProperty("path").GetString(), ignoreCase: true);
        Assert.Matches(@"\A\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ\z", chat.GetProperty("lastActivity").GetString()!);

        var archive = items[1];
        Assert.Equal("codex", archive.GetProperty("harness").GetString());
        Assert.Equal("archive", archive.GetProperty("category").GetString());
        Assert.Equal("", archive.GetProperty("profile").GetString());
        Assert.Equal("codex_old.a1.harchive.zip", archive.GetProperty("id").GetString());
        Assert.Equal("Old one", archive.GetProperty("title").GetString());
        Assert.Equal(3000, archive.GetProperty("bytes").GetInt64());
        Assert.Equal(3000, archive.GetProperty("diskBytes").GetInt64());
        Assert.Equal(zip, archive.GetProperty("path").GetString(), ignoreCase: true);
        // nothing of the app is written: an export only reads
        Assert.False(Directory.Exists(Path.Combine(temp.Path, "switcher")));
    }

    [Theory]
    [InlineData("archives", 1, "chat")]
    [InlineData(@"claude\projects", 1, "chat|archive")]
    [InlineData("profile", 1, "chat|archive")]
    public void APlaceOnARemoteDriveIsNeverReadAndIsCounted(string far, int skipped, string listed)
    {
        var place = Path.Combine(temp.Path, far);

        var root = Export(path => path.StartsWith(place, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(skipped, root.GetProperty("skippedRemote").GetInt32());
        var items = root.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(listed.Split('|'), items.Select(i => i.GetProperty("category").GetString()));
        Assert.DoesNotContain(items, i => i.GetProperty("path").GetString()!.StartsWith(place, StringComparison.OrdinalIgnoreCase));
    }

    // Codex keeps a row for threads that have no file: they take no disk space
    [Fact]
    public void ACodexThreadThatIsOnlyADatabaseRowIsLeftOut()
    {
        const string kept = "22222222-2222-3333-4444-555555555555", rowOnly = "33333333-2222-3333-4444-555555555555";
        var home = Path.Combine(temp.Path, "codex");
        temp.Write($@"codex\sessions\rollout-2026-12-01-{kept}.jsonl", "{}\n");
        CodexFixture.Execute(Path.Combine(home, "state_5.sqlite"), "create table threads (id text primary key, cwd text, title text, name text, archived integer, created_at integer, updated_at integer, updated_at_ms integer, source text); " +
            $"insert into threads (id, title) values('{kept}', 'Has a file'); insert into threads (id, title) values('{rowOnly}', 'Row only')");

        var items = Items(Export(_ => false, new StorageRoots("", [], [new StorageHome("Default", "Default", home)], [])), "codex", "chat");

        Assert.Equal("Has a file", Assert.Single(items).GetProperty("title").GetString());
    }

    [Fact]
    public void GeminiChatsAndCockpitInstancesAreListedAsWhatTheyAre()
    {
        var gemini = temp.Write(@"gemini\tmp\project\chats\session-1.json",
            """{"sessionId":"s1","messages":[{"type":"user","content":"hello gemini"}]}""");
        temp.Write($@"cockpit\projects\D--p\{Id}.jsonl", """{"type":"user","message":{"role":"user","content":"from cockpit"}}""" + "\n");
        var cockpit = new CockpitInstance("claude", "cockpit:abc", "Cockpit · one", Path.Combine(temp.Path, "cockpit"));
        var roots = StorageInventory.Roots(Path.Combine(temp.Path, "none"), [], [], [], [cockpit], Path.Combine(temp.Path, "gemini", "tmp"));

        var items = Export(_ => false, roots).GetProperty("items").EnumerateArray().Where(i => i.GetProperty("category").GetString() != "archive").ToList();

        Assert.Equal([("claude", "chat"), ("gemini", "gemini")],
            items.Select(i => (i.GetProperty("harness").GetString()!, i.GetProperty("category").GetString()!)));
        Assert.Equal("Cockpit · one", items[0].GetProperty("profile").GetString());
        Assert.Equal(gemini, items[1].GetProperty("path").GetString(), ignoreCase: true);

        // a Gemini folder on a remote drive is not read either
        var far = Path.Combine(temp.Path, "gemini");
        var without = Export(path => path.StartsWith(far, StringComparison.OrdinalIgnoreCase), roots);
        Assert.Empty(Items(without, "gemini", "gemini"));
        Assert.Equal(1, without.GetProperty("skippedRemote").GetInt32());
    }

    [Fact]
    public void ACompactedChatSaysSoAndTakesLessOnDisk()
    {
        File.AppendAllText(transcript, new string('a', 300_000) + "\n");
        using (var compact = Process.Start(new ProcessStartInfo("compact.exe", ["/C", "/EXE:LZX", "/Q", transcript]) { CreateNoWindow = true })!)
            compact.WaitForExit();

        var chat = Items(Export(_ => false), "claude", "chat").Single();

        Assert.True(chat.GetProperty("compacted").GetBoolean());
        Assert.True(chat.GetProperty("diskBytes").GetInt64() < chat.GetProperty("bytes").GetInt64());
    }

    [Fact]
    public void TheInventoryCanLeaveOutTheFolderTotals()
    {
        var roots = Context().Roots();

        Assert.NotEmpty(StorageInventory.Get(roots).Profiles);
        var bare = StorageInventory.Get(roots, folderTotals: false);
        Assert.Empty(bare.Profiles);
        Assert.Single(bare.Sessions);
    }

    [Fact]
    public void AFailureGivesExitOneAndOneLineInTheLog()
    {
        var file = Path.Combine(temp.Path, "no such folder", "sizes.json");

        Assert.Equal(1, SizesExport.Run(file, () => throw new InvalidOperationException("not asked for"), _ => false, log.Add));

        Assert.StartsWith($"-Export sizes {file}: ", Assert.Single(log));
        Assert.DoesNotContain("not asked for", log[0]);
    }

    [Theory]
    [InlineData(@"\\server\share\x", true)]
    [InlineData("", false)]
    public void AUncPathIsRemote(string path, bool remote) => Assert.Equal(remote, SizesExport.OnRemoteDrive(path));

    [Fact]
    public void TheDriveOfTheTempFolderIsLocal() => Assert.False(SizesExport.OnRemoteDrive(temp.Path));

    [Fact]
    public void TheCommandLineTakesExportAndOpen()
    {
        Assert.Equal(@"D:\s.json", HostOptions.Parse(["-Export", "sizes", @"D:\s.json"]).Export);
        Assert.False(HostOptions.Parse(["-Export", "sizes", @"D:\s.json"]).BadExport);
        foreach (var bad in new string[][] { ["-Export"], ["-Export", "sizes"], ["-Export", "chats", "f"], ["-Export", "sizes", "-Tray"] })
            Assert.True(HostOptions.Parse(bad) is { BadExport: true, Export: null }, string.Join(' ', bad));

        Assert.Equal("", HostOptions.Parse(["-Open", "storage"]).Open);
        foreach (var filter in new[] { "chat", "gemini", "archive", "compact" })
            Assert.Equal(filter, HostOptions.Parse(["-open", $"Storage:{filter.ToUpperInvariant()}"]).Open);
        Assert.Equal("", HostOptions.Parse(["-Open", "storage:nonsense"]).Open);
        Assert.Null(HostOptions.Parse(["-Open", "settings"]).Open);
        Assert.Null(HostOptions.Parse(["-Open"]).Open);
        Assert.Null(HostOptions.Parse([]).Open);
    }

    [Theory]
    [InlineData("archive")]
    [InlineData("")]
    public async Task OpenIsHandedToTheRunningInstance(string filter)
    {
        var name = $@"Local\SwitcherTest-{Guid.NewGuid():N}";
        using var first = SingleInstance.TryStart(name);
        var asked = new List<string>();
        first!.Serve(value => { asked.Add(value); return Task.CompletedTask; });

        var (taken, failure) = await Task.Run(() => (SingleInstance.TryForward(SingleInstance.OpenRequest(filter), out var f, name), f));

        Assert.True(taken);
        Assert.Null(failure);
        Assert.Equal(filter, SingleInstance.OpenFilter(Assert.Single(asked)));
        Assert.Null(SingleInstance.OpenFilter("codex:work"));
    }
}
