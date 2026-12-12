using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Codex relocation against a fake app-server on a temp CODEX_HOME: it only notes what it was asked.</summary>
public sealed class CodexRelocateTests : IDisposable
{
    private const string One = "aaaaaaaa-0000-0000-0000-000000000001", Two = "aaaaaaaa-0000-0000-0000-000000000002",
        Bad = "aaaaaaaa-0000-0000-0000-00000000000b", Zst = "aaaaaaaa-0000-0000-0000-00000000000d", Gone = "aaaaaaaa-0000-0000-0000-00000000000e",
        Arch = "aaaaaaaa-0000-0000-0000-00000000000a", Prefixed = "aaaaaaaa-0000-0000-0000-00000000000f";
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
                    Add-Content -LiteralPath (Join-Path $env:CODEX_HOME 'asked.txt') -Value ($m.method + ' ' + $m.params.threadId + ' ' + $m.params.cwd + ' ' + $m.params.excludeTurns)
                    & $say ('{"id":' + $m.id + ',"result":{}}')
                }
            }
        }
        """;

    private readonly CodexFixture fx = new();
    private readonly string script;
    private readonly CodexProfile home;
    private readonly string folder;
    private readonly string missing;

    public CodexRelocateTests()
    {
        script = fx.Temp.Write("fake-app-server.ps1", Fake);
        home = new("h", "h", false, Directory.CreateDirectory(fx.At("h")).FullName, fx.At(@"h\electron"), null);
        folder = Directory.CreateDirectory(fx.At("right-here")).FullName;
        missing = fx.At(@"moved-away\proj");
        var sql = "create table threads (id text primary key, rollout_path text, archived integer, cwd text)";
        foreach (var (id, archived, extension, cwd) in new[] { (One, 0, "", missing), (Two, 0, "", folder), (Bad, 0, "", missing), (Zst, 0, ".zst", missing), (Arch, 1, "", missing) })
            sql += $"; insert into threads values('{id}', '{fx.Temp.Write($@"h\sessions\rollout-{id}.jsonl{extension}", "{}\n")}', {archived}, '{cwd}')";
        // Codex keeps some paths with the \\?\ prefix, the rollout's and the folder's
        sql += $"; insert into threads values('{Prefixed}', '\\\\?\\{fx.Temp.Write($@"h\sessions\rollout-{Prefixed}.jsonl", "{}\n")}', 0, '\\\\?\\{missing}')";
        CodexFixture.Execute(Path.Combine(home.CodexHome, "state_5.sqlite"), sql);
    }

    public void Dispose() => fx.Dispose();

    private string[] Asked() => File.Exists(Path.Combine(home.CodexHome, "asked.txt")) ? File.ReadAllLines(Path.Combine(home.CodexHome, "asked.txt")) : [];

    // what the fake was last asked for the thread, as Codex would have kept it
    private string? KeptByTheFake(CodexProfile _, string id) =>
        Asked().LastOrDefault(l => l.StartsWith("thread/resume " + id, StringComparison.Ordinal))?.Split(' ', 4) is [_, _, var cwd, ..] ? @"\\?\" + cwd : null;

    private CodexRelocate Relocate(bool kept = true) => new(() => [home], new ProfileGuard(fx.Map),
        codexHome => CodexAppServer.Start("powershell.exe", codexHome, $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\""),
        timeout: TimeSpan.FromSeconds(60), readFolder: kept ? KeptByTheFake : null);

    private static CodexThreadRef[] Refs(params string[] ids) => ids.Select(id => new CodexThreadRef("h", id)).ToArray();

    [Fact]
    public void A_chat_whose_folder_is_gone_is_resumed_with_the_new_folder_and_nothing_is_written_by_us()
    {
        var database = Path.Combine(home.CodexHome, "state_5.sqlite");
        var before = File.ReadAllBytes(database);

        var rows = Relocate().Apply(Refs(Bad, One, Two, Zst, Arch, Gone, Prefixed), folder);

        Assert.Equal(["failed", "done", "skipped", "skipped", "skipped", "skipped", "done"], rows.Select(r => r.Status));
        Assert.Equal(["same-folder", CodexArchive.Compressed, "is-archived", "row-gone"], rows.Skip(2).Take(4).Select(r => r.Reason));
        Assert.Equal([missing, missing], rows.Where(r => r.Status == "done").Select(r => r.OldFolder));
        Assert.Equal([$"thread/resume {One} {folder} True", $"thread/resume {Prefixed} {folder} True"], Asked());
        Assert.Equal(before, File.ReadAllBytes(database));
    }

    [Fact]
    public void A_chat_whose_folder_exists_moves_and_moves_back()
    {
        var other = Directory.CreateDirectory(fx.At("elsewhere")).FullName;

        var there = Assert.Single(Relocate().Apply(Refs(Two), other));
        Assert.Equal(("done", folder), (there.Status, there.OldFolder));
        // the database is the fake's to leave as it was, so the way back is checked from what it was asked
        Assert.Equal("done", Assert.Single(Relocate().Apply(Refs(One), there.OldFolder!)).Status);
        Assert.Equal([$"thread/resume {Two} {other} True", $"thread/resume {One} {folder} True"], Asked());
    }

    [Fact]
    public void An_orca_thread_is_refused_and_codex_is_not_asked()
    {
        var row = Assert.Single(Relocate().Apply(Refs(One), folder, id => id == One ? "Orca runs this chat in its own worktree" : ""));

        Assert.Equal(("skipped", "Orca runs this chat in its own worktree"), (row.Status, row.Reason));
        Assert.Empty(Asked());
    }

    [Fact]
    public void A_row_that_does_not_say_the_new_folder_afterwards_is_failed()
    {
        // the real database: the fake app-server changed nothing in it
        var row = Assert.Single(Relocate(kept: false).Apply(Refs(One), folder));

        Assert.Equal(("failed", "Codex did not keep the new folder"), (row.Status, row.Reason));
    }

    [Fact]
    public void A_folder_that_is_not_there_a_running_profile_and_a_held_rollout_are_refused()
    {
        Assert.Equal("folder-missing", Assert.Single(Relocate().Apply(Refs(One), missing)).Reason);
        Assert.Equal("folder-missing", Assert.Single(Relocate().Apply(Refs(One), "relative")).Reason);
        using (new FileStream(Path.Combine(home.CodexHome, "sessions", $"rollout-{One}.jsonl"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.Equal("file-in-use", Assert.Single(Relocate().Apply(Refs(One), folder)).Reason);
        var exe = @"C:\x\OpenAI.Codex_1\app\ChatGPT.exe";
        fx.Processes.Add(new ProcessInfo(5, 1, $"\"{exe}\" --user-data-dir={home.UserDataDir}", exe));

        Assert.Equal("profile-running", Assert.Single(Relocate().Apply(Refs(One), folder)).Reason);
        Assert.Empty(Asked());
    }
}
