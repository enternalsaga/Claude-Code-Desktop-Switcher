using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Codex archive against a fake app-server on a temp CODEX_HOME: it only notes what it was asked.</summary>
public sealed class CodexArchiveTests : IDisposable
{
    private const string One = "aaaaaaaa-0000-0000-0000-000000000001", Two = "aaaaaaaa-0000-0000-0000-000000000002",
        Bad = "aaaaaaaa-0000-0000-0000-00000000000b", Zst = "aaaaaaaa-0000-0000-0000-00000000000d", Gone = "aaaaaaaa-0000-0000-0000-00000000000e";
    private const string Fake = """
        while ($true) {
            $line = [Console]::In.ReadLine()
            if ($null -eq $line) { break }
            if (-not $line.Trim()) { continue }
            $m = $line | ConvertFrom-Json
            $say = { param($t) [Console]::Out.WriteLine($t); [Console]::Out.Flush() }
            if ($m.method -eq 'initialize') { & $say ('{"id":' + $m.id + ',"result":{}}') }
            if ($m.method -like 'thread/*') {
                if ($m.params.threadId -like '*b') { & $say ('{"id":' + $m.id + ',"error":{"code":-32000,"message":"nope"}}') }
                else {
                    Add-Content -LiteralPath (Join-Path $env:CODEX_HOME 'asked.txt') -Value ($m.method + ' ' + $m.params.threadId)
                    & $say ('{"id":' + $m.id + ',"result":{}}')
                }
            }
        }
        """;

    private readonly CodexFixture fx = new();
    private readonly string script;
    private readonly CodexProfile home;

    public CodexArchiveTests()
    {
        script = fx.Temp.Write("fake-app-server.ps1", Fake);
        home = new("h", "h", false, Directory.CreateDirectory(fx.At("h")).FullName, fx.At(@"h\electron"), null);
        var sql = "create table threads (id text primary key, rollout_path text, archived integer)";
        foreach (var (id, archived, extension) in new[] { (One, 0, ""), (Two, 1, ""), (Bad, 0, ""), (Zst, 0, ".zst") })
            sql += $"; insert into threads values('{id}', '{fx.Temp.Write($@"h\sessions\rollout-{id}.jsonl{extension}", "{}\n")}', {archived})";
        CodexFixture.Execute(Path.Combine(home.CodexHome, "state_5.sqlite"), sql);
    }

    public void Dispose() => fx.Dispose();

    private string[] Asked() => File.Exists(Path.Combine(home.CodexHome, "asked.txt")) ? File.ReadAllLines(Path.Combine(home.CodexHome, "asked.txt")) : [];

    private CodexArchive Archive() => new(() => [home], new ProfileGuard(fx.Map),
        codexHome => CodexAppServer.Start("powershell.exe", codexHome, $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\""),
        timeout: TimeSpan.FromSeconds(60));

    private static CodexThreadRef[] Refs(params string[] ids) => ids.Select(id => new CodexThreadRef("h", id)).ToArray();

    [Fact]
    public void Archive_and_unarchive_ask_the_app_server_and_write_no_file_ourselves()
    {
        var database = Path.Combine(home.CodexHome, "state_5.sqlite");
        var before = File.ReadAllBytes(database);

        var rows = Archive().Apply(Refs(Bad, One, Two, Zst, Gone), archive: true);

        Assert.Equal(["failed", "done", "skipped", "skipped", "skipped"], rows.Select(r => r.Status));
        Assert.Equal(["already-archived", CodexArchive.Compressed, "row-gone"], rows.Skip(2).Select(r => r.Reason));
        Assert.Equal(["done", "skipped"], Archive().Apply(Refs(Two, One), archive: false).Select(r => r.Status));
        Assert.Equal(["thread/archive " + One, "thread/unarchive " + Two], Asked());
        Assert.Equal(before, File.ReadAllBytes(database));
    }

    [Fact]
    public void A_running_profile_and_a_held_rollout_are_refused()
    {
        using (new FileStream(Path.Combine(home.CodexHome, "sessions", $"rollout-{One}.jsonl"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.Equal("file-in-use", Assert.Single(Archive().Apply(Refs(One), archive: true)).Reason);
        var exe = @"C:\x\OpenAI.Codex_1\app\ChatGPT.exe";
        fx.Processes.Add(new ProcessInfo(5, 1, $"\"{exe}\" --user-data-dir={home.UserDataDir}", exe));

        Assert.Equal("profile-running", Assert.Single(Archive().Apply(Refs(One), archive: true)).Reason);
        Assert.Empty(Asked());
    }

    [Fact]
    public void The_held_scan_follows_the_flag_and_the_moved_rollout()
    {
        var now = fx.Temp.Write(@"h\archived_sessions\rollout-x.jsonl", "{}\n");
        var session = new StorageSession("codex:" + One, "codex", One, "t", null, null, 1,
            [new StoragePart("rollout", fx.At(@"h\sessions\gone.jsonl"), "file", 1, 1)], [new StorageProfile("h", "h")]);
        var held = new StorageInventoryResult([session], [], new Dictionary<string, StorageTotal>(), 1, 1, 0, 0, DateTimeOffset.UtcNow, false, []);

        var after = Assert.Single(StorageInventory.CodexArchived(held, "h", One, true, now).Sessions);

        Assert.True(after.Is.CodexArchived);
        Assert.Equal(now, after.Parts[0].Path);
        Assert.Equal(new FileInfo(now).Length, after.Bytes);
    }
}
