using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-51. Temp databases and a fake CLI: nothing of the real Orca is read or run.</summary>
public sealed class OrcaTests : IDisposable
{
    private const string Claude = "11111111-aaaa-4aaa-8aaa-111111111111";
    private readonly OrcaFixture orca = new();

    public void Dispose() => orca.Dispose();

    [Theory]
    [InlineData("desme-orchestra", "orchestra")]
    [InlineData("desme-think-ui", "think")]
    [InlineData("desme-work-12", "work")]
    [InlineData("cleaner L2c blind review", "reviewer")]
    [InlineData("mail-probe", "agent")]
    public void TheRoleComesFromTheName(string name, string role) => Assert.Equal(role, OrcaWorkers.Role(name));

    [Theory]
    [InlineData(@"H:\AI_Software\DiskAtlas\.worktrees\reclaim", "DiskAtlas")]
    [InlineData(@"C:\Users\x\orca\workspaces\Desme\lane-1", "Desme")]
    [InlineData(@"H:\AI_Software\skills-manager", "skills-manager")]
    [InlineData("", "")]
    public void TheProjectComesFromTheWorkspace(string path, string project) => Assert.Equal(project, OrcaWorkers.Project(path));

    [Fact]
    public void EveryProviderIsMappedAndAChatIsListedOnce()
    {
        orca.Chat("s1", "claude", Claude, "p-work-1");
        orca.Chat("s2", "codex", "thread-1", "p-think-ui");
        orca.Chat("s3", "antigravity", "native-1", "p-work-2");
        orca.Dispatch("ctx_1", "s1", "first task", worktree: @"r::H:/x/p/.worktrees/a");
        orca.Dispatch("ctx_2", "s1", "second task", release: "retained");
        orca.Dispatch("ctx_3", "s2", "t");
        orca.Dispatch("ctx_4", "s3", "t", state: "ready", release: "retained");

        var list = orca.Read();

        Assert.Empty(list.Problem);
        Assert.Equal(["antigravity:native-1", "codex:thread-1", "claude:" + Claude], list.Workers.Select(w => w.Id));
        var claude = list.Workers[2];
        Assert.Equal(("p-work-1", "work", "p", @"H:\x\p\.worktrees\a", "done"),
            (claude.Name, claude.Role, claude.Project, claude.Workspace, claude.State));
        Assert.Equal(["ctx_2", "ctx_1"], claude.Dispatches.Select(d => d.Id));
        Assert.Equal(("released", "live"), (list.Workers[1].State, list.Workers[0].State));
    }

    [Fact]
    public void ATerminalWorkerIsFoundThroughTheHandoffFileOrListedWithoutATranscript()
    {
        orca.Dispatch("ctx_1", "", "lane one");
        orca.Dispatch("ctx_2", "", "lane two");
        orca.Temp.Write(@"handoffs\repo.json", "﻿" + """{"panes":[{"dispatchId":"ctx_1","sessionId":"abc","ai":"agy","title":"p-work-3"}]}""");
        orca.Temp.Write(@"handoffs\broken.json", "{");

        var workers = orca.Read().Workers;

        Assert.Equal(("", "", "lane two"), (workers[0].Harness, workers[0].ProviderId, workers[0].Name));
        Assert.Equal(("antigravity", "abc", "p-work-3"), (workers[1].Harness, workers[1].ProviderId, workers[1].Name));
    }

    [Fact]
    public void AnotherSchemaIsAReasonNotAFailure()
    {
        using (var db = new SqliteWriter(Path.Combine(orca.Data, "orchestration.db"))) db.Query("alter table worker_dispatches drop column state");

        var list = orca.Read();

        Assert.Empty(list.Workers);
        Assert.Contains("worker_dispatches.state", list.Problem);
        Assert.NotEmpty(OrcaWorkers.Read(orca.Temp.Path + @"\nowhere", orca.Handoffs).Problem);
    }

    [Fact]
    public void TheDatabasesAreNotChangedByReading()
    {
        orca.Dispatch("ctx_1", "s1", "t");
        var files = Directory.GetFiles(orca.Data).ToDictionary(f => f, File.ReadAllBytes);

        orca.Read();

        Assert.Equal(files.Keys.Order(), Directory.GetFiles(orca.Data).Order());
        Assert.All(files, f => Assert.Equal(f.Value, File.ReadAllBytes(f.Key)));
    }

    // a crash leaves the log without its index: opening would make SQLite write one into Orca's folder
    [Fact]
    public void ALogLeftWithoutItsIndexIsAReasonAndNothingIsWritten()
    {
        var path = Path.Combine(orca.Data, "orchestration.db");
        var copy = Directory.CreateDirectory(orca.Temp.Path + @"\crashed").FullName;
        using (var db = new SqliteWriter(path))
        {
            db.Query("PRAGMA journal_mode=WAL");
            db.Query("insert into tasks values('t', 'x')");
            foreach (var file in new[] { "orchestration.db", "orchestration.db-wal" }) Copy(file);
        }
        Copy("agent-session-domain.db");
        Assert.True(new FileInfo(Path.Combine(copy, "orchestration.db-wal")).Length > 0);

        var list = OrcaWorkers.Read(copy, orca.Handoffs);

        Assert.Empty(list.Workers);
        Assert.Contains("orchestration.db-wal", list.Problem);
        Assert.False(File.Exists(Path.Combine(copy, "orchestration.db-shm")));

        void Copy(string name)
        {
            using var from = new FileStream(Path.Combine(orca.Data, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var to = File.Create(Path.Combine(copy, name));
            from.CopyTo(to);
        }
    }

    [Fact]
    public void ADatabaseThatCannotBeOpenedIsAReason()
    {
        File.WriteAllText(Path.Combine(orca.Data, "orchestration.db"), new string('x', 4096));
        Assert.NotEmpty(orca.Read().Problem);
    }

    [Fact]
    public void TheSizesAreWalkedOnly()
    {
        orca.Temp.Write(@"orca\logs\a\b.log", "12345");
        orca.Temp.Write(@"orca\orchestration.db-wal", "123");
        var sizes = OrcaWorkers.DataSizes(orca.Data).ToDictionary(d => d.Name, d => d.Bytes);
        Assert.Equal(5, sizes["logs"]);
        Assert.Equal(0, sizes["ai-vault"]);
        Assert.Equal(new FileInfo(Path.Combine(orca.Data, "orchestration.db")).Length + 3, sizes["orchestration.db"]);
        Assert.Equal(7, sizes.Count);
    }

    private OrcaWorker Worker()
    {
        orca.Chat("s1", "claude", Claude, "p-work-1");
        orca.Dispatch("ctx_1", "s1", "t", release: "retained");
        return Assert.Single(orca.Read().Workers);
    }

    [Fact]
    public void ARestingWorkerMayBeReleased()
    {
        var worker = Worker();
        Assert.Empty(orca.Cleaner().Blocked(worker));
        Assert.Empty(orca.Cleaner().Release(worker));
        Assert.Contains("orchestration worker-release --dispatch ctx_1 --json", orca.Calls);
        Assert.DoesNotContain(orca.Calls, c => c.StartsWith("open", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("live", "retained")]
    [InlineData("unverifiable", "retained")]
    public void AWorkerThatMayStillRunIsLeftAlone(string verdict, string terminal)
    {
        var worker = Worker();
        orca.Live["ctx_1"] = (verdict, terminal, "");
        Assert.NotEmpty(orca.Cleaner().Blocked(worker));
    }

    [Theory]
    [InlineData("working")]
    [InlineData("blocked")]
    [InlineData("waiting")]
    public void ABusyChatIsLeftAlone(string state)
    {
        var worker = Worker();
        orca.AgentStates["s1"] = (state, "");
        Assert.NotEmpty(orca.Cleaner().Blocked(worker));
    }

    [Fact]
    public void WithoutTheRuntimeNothingIsAskedOfTheWorkers()
    {
        var worker = Worker();
        orca.Reachable = false;
        Assert.Contains("not running", orca.Cleaner().Blocked(worker));
        Assert.Equal(["status --json"], orca.Calls);
    }

    [Theory]
    [InlineData("""{"ok":true,"result":{"dispatchId":"ctx_1","state":"released","processAction":"none","archive":"transcript captured"}}""")]
    [InlineData("""{"ok":true,"result":{"dispatchId":"ctx_1","state":"already_released","processAction":"none","archive":{"state":"retained"}}}""")]
    public void AReleaseThatIsDoneGoesOn(string output)
    {
        var worker = Worker();
        orca.Releases["ctx_1"] = new(0, output);
        Assert.Empty(orca.Cleaner().Release(worker));
    }

    [Theory]
    // retained: Orca released nothing, it owns no terminal or the tab was kept open
    [InlineData(0, """{"ok":true,"result":{"dispatchId":"ctx_1","state":"retained","processAction":"none"}}""")]
    [InlineData(0, """{"ok":true,"result":{"dispatchId":"ctx_1","state":"release_pending"}}""")]
    [InlineData(0, """{"ok":true,"result":{"dispatchId":"ctx_1","state":"release_unknown"}}""")]
    [InlineData(0, """{"ok":true,"result":{"dispatchId":"ctx_1","state":"something_new"}}""")]
    [InlineData(0, """{"ok":true,"result":{"dispatchId":"ctx_1"}}""")]
    [InlineData(0, """{"ok":true}""")]
    [InlineData(0, """{"ok":false,"result":{"state":"released"}}""")]
    [InlineData(1, """{"ok":false,"error":{"code":"dispatch_not_found"}}""")]
    [InlineData(1, """{"ok":true,"result":{"state":"released"}}""")]
    [InlineData(0, """not json "ok": released""")]
    [InlineData(0, """["released"]""")]
    public void AReleaseThatIsNotDoneStops(int exit, string output)
    {
        var worker = Worker();
        orca.Releases["ctx_1"] = new(exit, output);
        Assert.Contains("did not release", orca.Cleaner().Release(worker));
    }

    [Fact]
    public void OnlyACleanPushedUnusedWorktreeOfOrcaIsRemoved()
    {
        var path = Directory.CreateDirectory(Path.Combine(orca.Workspaces, "p", "lane")).FullName;
        var cleaner = orca.Cleaner();

        Assert.Empty(cleaner.WorktreeBlocked(path, []));
        Assert.Contains("Only worktrees", cleaner.WorktreeBlocked(orca.Temp.Path, []));

        orca.GitStatus = " M a.txt";
        Assert.Contains("uncommitted", cleaner.WorktreeBlocked(path, []));
        (orca.GitStatus, orca.GitAhead) = ("", "abc commit");
        Assert.Contains("unpushed", cleaner.WorktreeBlocked(path, []));
        (orca.GitAhead, orca.NoUpstream) = ("", true);
        Assert.Contains("no upstream", cleaner.WorktreeBlocked(path, []));
        orca.NoUpstream = false;
        orca.Live["ctx_9"] = ("live", "active", "r::" + path.Replace('\\', '/'));
        Assert.Contains("may still be running", cleaner.WorktreeBlocked(path, []));

        orca.Live.Clear();
        Assert.Empty(cleaner.RemoveWorktree("r::x"));
        Assert.Contains("worktree rm --worktree id:r::x --json", orca.Calls);
        Assert.DoesNotContain(orca.Calls, c => c.Contains("--force"));
    }
}
