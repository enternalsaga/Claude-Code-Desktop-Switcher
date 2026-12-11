using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Codex rename against a fake app-server on a temp CODEX_HOME: it only notes what it was asked.</summary>
public sealed class CodexRenameTests : IDisposable
{
    private const string One = "aaaaaaaa-0000-0000-0000-000000000001", Two = "aaaaaaaa-0000-0000-0000-000000000002",
        Bad = "aaaaaaaa-0000-0000-0000-00000000000b", Slow = "aaaaaaaa-0000-0000-0000-00000000000c";
    private const string Fake = """
        while ($true) {
            $line = [Console]::In.ReadLine()
            if ($null -eq $line) { break }
            if (-not $line.Trim()) { continue }
            $m = $line | ConvertFrom-Json
            $say = { param($t) [Console]::Out.WriteLine($t); [Console]::Out.Flush() }
            if ($m.method -eq 'initialize') { & $say ('{"id":' + $m.id + ',"result":{}}') }
            if ($m.method -eq 'thread/name/set') {
                if ($m.params.threadId -like '*b') { & $say ('{"id":' + $m.id + ',"error":{"code":-32000,"message":"nope"}}') }
                elseif ($m.params.threadId -notlike '*c') {
                    Add-Content -LiteralPath (Join-Path $env:CODEX_HOME 'asked.txt') -Value ($m.params.threadId + ' ' + $m.params.name)
                    & $say ('{"id":' + $m.id + ',"result":{}}')
                }
            }
        }
        """;

    private readonly CodexFixture fx = new();
    private readonly string script;
    private readonly CodexProfile home;

    public CodexRenameTests()
    {
        script = fx.Temp.Write("fake-app-server.ps1", Fake);
        home = new("h", "h", false, Directory.CreateDirectory(fx.At("h")).FullName, fx.At(@"h\electron"), null);
        var sql = "create table threads (id text primary key, rollout_path text, name text, title text)";
        foreach (var id in new[] { One, Two, Bad, Slow })
            sql += $"; insert into threads values('{id}', '{Rollout(id)}', null, 'First words')";
        CodexFixture.Execute(Path.Combine(home.CodexHome, "state_5.sqlite"), sql);
    }

    public void Dispose() => fx.Dispose();

    private string Rollout(string id) => fx.Temp.Write($@"h\sessions\rollout-{id}.jsonl", "{}\n");

    private string[] Asked() => File.Exists(Path.Combine(home.CodexHome, "asked.txt")) ? File.ReadAllLines(Path.Combine(home.CodexHome, "asked.txt")) : [];

    private CodexRename Rename(TimeSpan? timeout = null) => new(() => [home], new ProfileGuard(fx.Map),
        codexHome => CodexAppServer.Start("powershell.exe", codexHome, $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\""),
        timeout: timeout ?? TimeSpan.FromSeconds(60));

    [Fact]
    public void The_name_is_set_through_the_app_server_and_no_file_is_written_by_us()
    {
        var database = Path.Combine(home.CodexHome, "state_5.sqlite");
        var before = File.ReadAllBytes(database);

        var rows = Rename().Apply([new RenameItem("h", One, "  New\r\nname "), new RenameItem("h", Two, "First words")]);

        Assert.Equal([("done", ""), ("skipped", "unchanged")], rows.Select(r => (r.Status, r.Reason)));
        Assert.Equal([One + " New name"], Asked());
        Assert.Equal(before, File.ReadAllBytes(database));
        Assert.False(File.Exists(Path.Combine(home.CodexHome, "session_index.jsonl")));
    }

    [Fact]
    public void A_row_that_fails_or_times_out_does_not_stop_the_others()
    {
        // long enough for PowerShell to start on a busy machine, then Slow runs it out
        var rows = Rename(TimeSpan.FromSeconds(15)).Apply(
            [new RenameItem("h", Bad, "x"), new RenameItem("h", One, "a"), new RenameItem("h", Slow, "x"), new RenameItem("h", Two, "b")]);

        Assert.Equal(["failed", "done", "failed", "done"], rows.Select(r => r.Status));
        Assert.Contains("nope", rows[0].Reason);
        Assert.Contains("timed out", rows[2].Reason);
        Assert.Equal([One + " a", Two + " b"], Asked());
    }

    [Fact]
    public void A_running_profile_a_held_rollout_and_what_is_not_there_are_refused()
    {
        using (new FileStream(Path.Combine(home.CodexHome, "sessions", $"rollout-{One}.jsonl"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var rows = Rename().Apply([new RenameItem("h", One, "x"), new RenameItem("h", "none", "x"), new RenameItem("gone", One, "x"), new RenameItem("h", Two, " ")]);
            Assert.Equal(["file-in-use", "row-gone", "no-profile", "empty"], rows.Select(r => r.Reason));
        }
        var exe = @"C:\x\OpenAI.Codex_1\app\ChatGPT.exe";
        fx.Processes.Add(new ProcessInfo(5, 1, $"\"{exe}\" --user-data-dir={home.UserDataDir}", exe));

        var open = Assert.Single(Rename().Apply([new RenameItem("h", One, "x")]));
        Assert.Equal("profile-running", open.Reason);
        Assert.Equal(["h"], open.WaitFor!);
        Assert.Empty(Asked());
    }
}
