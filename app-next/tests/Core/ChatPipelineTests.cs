using System.Diagnostics;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The staged chat writes (ChatStaging, ChatMoveJob, ChatOps, ChatMerge).</summary>
public class ChatPipelineTests
{
    private static ChatStep Move(string step, string to, string[] ids, string? under = null) =>
        new(step, "move", ids, TargetProfileId: to, TargetParentId: under);
    private static ChatStep Reparent(string step, string profile, string[] ids, string? parent) => new(step, "reparent", ids, ProfileId: profile, ParentId: parent);
    private static ChatStep Merge(string step, string profile, params string[] ids) => new(step, "merge", ids, ProfileId: profile);

    private static async Task<(BatchPlan Plan, BatchResult Result)> Run(ChatPipelineFixture f, params ChatStep[] steps)
    {
        var plan = await f.Pipeline.BatchPlanAsync(steps);
        return (plan, await f.Pipeline.BatchApplyAsync(plan));
    }

    private static string[] Statuses(IEnumerable<BatchRow> rows) => rows.Select(r => $"{r.StepId} {r.Kind} {r.ChatId} {r.Status}").ToArray();

    private static string NewId(BatchPlan plan) => plan.Rows.First(r => r.Kind == "merge").Result!;

    [Fact(DisplayName = "three-step queue")]
    public async Task ThreeSteps()
    {
        using var f = new ChatPipelineFixture();
        var moved = f.Chat("A", "moved", 10);
        var top = f.Chat("B", "top", 20);
        var one = f.Chat("B", "one", 30);
        var two = f.Chat("B", "two", 40);

        var (plan, result) = await Run(f, Move("1", "B", [moved]), Reparent("2", "B", [moved], top), Merge("3", "B", one, two));

        Assert.All(result.Rows, r => Assert.Equal("done", r.Status));
        Assert.Equal([], result.Rows.Select(r => r.Reason).Where(r => r.Length > 0));
        Assert.Equal(top, f.ParentOf("B", moved));
        Assert.True(File.Exists(f.Record("A", moved)));
        var merged = NewId(plan);
        Assert.Equal("two (merged)", ChatHead.Read(f.Record("B", merged))!.FirstValue("title"));
        Assert.False(File.Exists(f.Record("B", one)));
        Assert.False(File.Exists(f.Record("B", two)));
        Assert.Equal(2, Directory.GetFiles(f.Archive, "*.harchive.zip", SearchOption.AllDirectories).Length);
        Assert.Equal(2, File.ReadAllLines(Path.Combine(f.Archive, "archive-index.jsonl")).Length);
    }

    [Fact(DisplayName = "copy then merge in one drop")]
    public async Task CopyThenMerge()
    {
        using var f = new ChatPipelineFixture();
        var from = f.Chat("A", "from", 10);
        var there = f.Chat("B", "there", 20);

        var (plan, result) = await Run(f, Move("1", "B", [from]), Merge("2", "B", from, there));

        Assert.All(result.Rows, r => Assert.Equal("done", r.Status));
        Assert.True(File.Exists(f.Record("B", NewId(plan))));
        // the transcript stays: the chat in A still uses it
        Assert.True(File.Exists(Path.Combine(f.Home, "projects", "D--p", ChatPipelineFixture.CliOf("from") + ".jsonl")));
        Assert.False(File.Exists(Path.Combine(f.Home, "projects", "D--p", ChatPipelineFixture.CliOf("there") + ".jsonl")));
    }

    [Fact(DisplayName = "move attaches to target parent")]
    public async Task MoveUnderAParent()
    {
        using var f = new ChatPipelineFixture();
        var moved = f.Chat("A", "moved", 10);
        var over = f.Chat("B", "over", 20);

        var (_, result) = await Run(f, Move("1", "B", [moved], over));

        Assert.Equal("copied", Assert.Single(result.Rows).Result);
        Assert.Equal(over, f.ParentOf("B", moved));
        // placed as "Nest under" does it: a chat nobody started gets no link of who started it
        var written = ChatHead.Read(f.Record("B", moved))!;
        Assert.Equal((over, null), (written.FirstValue("displayParentSessionId"), written.SpawnedFrom));
    }

    [Fact]
    public async Task AMoveSaysWhetherTheCopyThereIsTheSameOrNewer()
    {
        using var f = new ChatPipelineFixture();
        var same = f.Chat("A", "same", 10);
        var older = f.Chat("A", "older", 10);
        var newer = f.Chat("A", "newer", 30);
        foreach (var (id, activity) in new[] { (same, 10), (older, 20), (newer, 20) })
            File.WriteAllText(f.Record("B", id), File.ReadAllText(f.Record("A", id)).Replace("\"lastActivityAt\":10", $"\"lastActivityAt\":{activity}")
                .Replace("\"lastActivityAt\":30", $"\"lastActivityAt\":{activity}"));

        var plan = await f.Pipeline.BatchPlanAsync([Move("1", "B", [same, older, newer])]);

        Assert.Equal([("same-there", null), ("newer-there", null), ("", "updated")], plan.Rows.Select(r => (r.Reason, r.Result)));
    }

    // UI-61: a move writes only the record, so the plan says how big the record it reads is; a rename or an attach copies none
    [Fact]
    public async Task AMoveRowSaysHowBigTheRecordIsOnlyWhenItWouldCopyOrUpdateIt()
    {
        using var f = new ChatPipelineFixture();
        var copy = f.Chat("A", "copy", 10);
        var update = f.Chat("A", "update", 30);
        var rename = f.Chat("A", "rename", 10);
        var attach = f.Chat("A", "attach", 10);
        var over = f.Chat("B", "over", 5);
        foreach (var (id, activity, title) in new[] { (update, 20, "update"), (rename, 10, "other"), (attach, 10, "attach") })
            File.WriteAllText(f.Record("B", id), File.ReadAllText(f.Record("A", id)).Replace("\"lastActivityAt\":30", $"\"lastActivityAt\":{activity}")
                .Replace($"\"title\":\"{id[6..]}\"", $"\"title\":\"{title}\""));

        var plan = await f.Pipeline.BatchPlanAsync([Move("1", "B", [copy, update, rename]), Move("2", "B", [attach], over)]);

        var size = (string id) => new FileInfo(f.Record("A", id)).Length;
        Assert.Equal([("copied", size(copy)), ("updated", size(update)), ("renamed", 0L), ("exists", 0L)], plan.Rows.Select(r => (r.Result, r.Bytes)));
        Assert.True(size(copy) > 0 && size(update) > 0);
        // the apply plans again and keeps the size on the done rows
        var result = await f.Pipeline.BatchApplyAsync(plan);
        Assert.Equal([size(copy), size(update), 0L, 0L], result.Rows.Select(r => r.Bytes));
    }

    [Fact(DisplayName = "running profile is closed and reopened")]
    public async Task RunningProfileRestarts()
    {
        using var f = new ChatPipelineFixture();
        var a = f.Chat("A", "a", 10);
        var b = f.Chat("A", "b", 20);
        var parent = f.Chat("B", "p", 5);
        f.Open.Add("B");

        var (plan, result) = await Run(f, Move("1", "B", [a]), Move("2", "B", [b], parent));

        Assert.Equal(["B"], plan.WillRestart);
        Assert.Equal(["stop B", "launch B"], f.Events);
        Assert.Equal(["B"], result.Restarted);
        Assert.All(result.Rows, r => Assert.Equal("done", r.Status));
    }

    // UI-43: a queued plan is sent with nothing to restart, so a profile opened again by then is never closed nor written
    [Theory(DisplayName = "a plan that restarts nothing writes nothing of an open profile")]
    [InlineData("move")]
    [InlineData("reparent")]
    [InlineData("merge")]
    public async Task NothingToRestartNeverWritesAnOpenProfile(string kind)
    {
        using var f = new ChatPipelineFixture();
        var one = f.Chat("A", "one", 10);
        var two = f.Chat("A", "two", 20);
        var moved = f.Chat("B", "moved", 30);
        var step = kind switch { "move" => Move("1", "A", [moved]), "reparent" => Reparent("1", "A", [one], two), _ => Merge("1", "A", one, two) };
        var plan = await f.Pipeline.BatchPlanAsync([step]);
        Assert.Empty(plan.WillRestart);
        f.Open.Add("A");
        var before = f.Files();

        var result = await f.Pipeline.BatchApplyAsync(plan);

        Assert.All(result.Rows, r => Assert.Equal(("skipped", "profile-running"), (r.Status, r.Reason)));
        Assert.Equal(before, f.Files());
        Assert.Empty(f.Events);
    }

    [Fact(DisplayName = "profile that will not quit stops the batch")]
    public async Task WillNotQuit()
    {
        using var f = new ChatPipelineFixture();
        var a = f.Chat("A", "a", 10);
        var b = f.Chat("B", "b", 20);
        f.Open.UnionWith(["A", "B"]);
        f.WillNotQuit.Add("B");
        var before = f.Files();

        var (_, result) = await Run(f, Move("1", "A", [b]), Move("2", "B", [a]));

        Assert.All(result.Rows, r => Assert.Equal(("skipped", "did-not-quit"), (r.Status, r.Reason)));
        Assert.Equal(before, f.Files());
        // what was closed is opened again
        Assert.Equal(["stop A", "stop B", "launch A"], f.Events);
    }

    [Fact(DisplayName = "ids carried after move")]
    public async Task IdsCarry()
    {
        using var f = new ChatPipelineFixture();
        var a = f.Chat("A", "a", 10);
        var b = f.Chat("A", "b", 20);

        var (plan, result) = await Run(f, Move("1", "B", [a, b]), Reparent("2", "B", [b], a));

        Assert.Equal(["would-do", "would-do", "would-do"], plan.Rows.Select(r => r.Status));
        Assert.All(result.Rows, r => Assert.Equal("done", r.Status));
        Assert.Equal(a, f.ParentOf("B", b));
        Assert.Equal("", f.ParentOf("A", b));
    }

    [Fact(DisplayName = "merge after reparent sees the new parent")]
    public async Task MergeSeesTheNewParent()
    {
        using var f = new ChatPipelineFixture();
        var top = f.Chat("A", "top", 5);
        var one = f.Chat("A", "one", 10);
        var two = f.Chat("A", "two", 20);
        var child = f.Chat("A", "child", 30, parent: one);

        var (plan, result) = await Run(f, Reparent("1", "A", [two], top), Merge("2", "A", one, two), Reparent("3", "A", [one], null));

        var merged = NewId(plan);
        Assert.Equal(top, f.ParentOf("A", merged));
        Assert.Equal(merged, f.ParentOf("A", child));
        Assert.Equal(
            [$"1 reparent {two} done", $"2 merge {one} done", $"2 merge {two} done", $"2 reattach {child} done", $"3 reparent {one} superseded"],
            Statuses(result.Rows));
    }

    [Fact(DisplayName = "failure in merge keeps moves and reparents, undoes the merge")]
    public async Task FailedMergeIsUndone()
    {
        using var f = new ChatPipelineFixture();
        var moved = f.Chat("A", "moved", 10);
        var one = f.Chat("B", "one", 20);
        var two = f.Chat("B", "two", 30);
        var sidecar = f.Temp.Write($@".claude\projects\D--p\{ChatPipelineFixture.CliOf("two")}\subagents\x.jsonl", "x");
        var plan = await f.Pipeline.BatchPlanAsync([Move("1", "B", [moved]), Reparent("2", "B", [moved], one), Merge("3", "B", one, two),
            Reparent("4", "B", [moved], null)]);

        BatchResult result;
        var transcripts = Directory.GetFiles(Path.Combine(f.Home, "projects"), "*.jsonl", SearchOption.AllDirectories).Length;
        using (new FileStream(sidecar, FileMode.Open, FileAccess.Read, FileShare.None)) result = await f.Pipeline.BatchApplyAsync(plan);

        Assert.Equal(["done", "done", "failed", "failed", "failed", "not-run"], result.Rows.Select(r => r.Status));
        Assert.Equal(one, f.ParentOf("B", moved));
        Assert.True(File.Exists(f.Record("B", one)));
        Assert.False(File.Exists(f.Record("B", NewId(plan))));
        Assert.Equal(transcripts, Directory.GetFiles(Path.Combine(f.Home, "projects"), "*.jsonl", SearchOption.AllDirectories).Length);
        Assert.False(Directory.Exists(f.Archive));
    }

    [Fact(DisplayName = "plan writes nothing")]
    public async Task PlanOnlyReads()
    {
        using var f = new ChatPipelineFixture();
        var a = f.Chat("A", "a", 10);
        var b = f.Chat("B", "b", 20);
        var c = f.Chat("B", "c", 30);
        f.Open.Add("B");
        var before = f.Files();

        var plan = await f.Pipeline.BatchPlanAsync([Move("1", "B", [a]), Reparent("2", "B", [a], b), Merge("3", "B", b, c)]);

        Assert.All(plan.Rows, r => Assert.Equal("would-do", r.Status));
        Assert.Equal(before, f.Files());
        Assert.Empty(f.Events);
    }

    [Fact(DisplayName = "stale row skipped at apply")]
    public async Task StaleRows()
    {
        using var f = new ChatPipelineFixture();
        var a = f.Chat("A", "a", 10);
        var b = f.Chat("A", "b", 20);
        var plan = await f.Pipeline.BatchPlanAsync([Move("1", "B", [a, b])]);
        File.Copy(f.Record("A", a), f.Record("B", a));
        File.Delete(f.Record("A", b));

        var result = await f.Pipeline.BatchApplyAsync(plan);

        Assert.Equal(["same-there", "row-gone"], result.Rows.Select(r => r.Reason));
        Assert.All(result.Rows, r => Assert.Equal("skipped", r.Status));
    }

    [Fact]
    public async Task AProfileOpenedAfterThePlanIsLeftAlone()
    {
        using var f = new ChatPipelineFixture();
        var a = f.Chat("A", "a", 10);
        var plan = await f.Pipeline.BatchPlanAsync([Move("1", "B", [a])]);
        f.Open.Add("B");

        var result = await f.Pipeline.BatchApplyAsync(plan);

        Assert.Equal("profile-running", Assert.Single(result.Rows).Reason);
        Assert.Empty(f.Events);
        Assert.False(File.Exists(f.Record("B", a)));
    }

    [Fact]
    public async Task AChatInUseIsNotMerged()
    {
        using var f = new ChatPipelineFixture();
        var one = f.Chat("A", "one", 10);
        var two = f.Chat("A", "two", 20);
        var plan = await f.Pipeline.BatchPlanAsync([Merge("1", "A", one, two)]);
        var before = f.Files();

        BatchResult result;
        using (new FileStream(f.Record("A", one), FileMode.Open, FileAccess.Read, FileShare.Read)) result = await f.Pipeline.BatchApplyAsync(plan);

        Assert.All(result.Rows, r => Assert.Equal(("failed", "'one' cannot be archived now, so nothing was merged."), (r.Status, r.Reason)));
        Assert.Equal(before, f.Files());
    }

    [Fact]
    public async Task WhatCannotBeDoneIsSaid()
    {
        using var f = new ChatPipelineFixture();
        var one = f.Chat("A", "one", 10);
        var two = f.Chat("A", "two", 20, parent: one);

        var plan = await f.Pipeline.BatchPlanAsync([Reparent("loop", "A", [one], two), Merge("sum", "A", one, two) with { Mode = "summary" },
            Merge("gone", "A", one, "local_nothing")]);
        var noArchive = await f.Make(null).BatchPlanAsync([Merge("m", "A", one, two)]);

        Assert.Equal(["A chat cannot go under itself or under one of its own child sessions.", "summary-unavailable", "summary-unavailable",
            "merge-incomplete", "row-gone"], plan.Rows.Select(r => r.Reason));
        Assert.All(noArchive.Rows, r => Assert.Equal("needs-archive-target", r.Reason));
    }

    [Fact(DisplayName = "a dangling junction under claude-code-sessions is skipped by the readers")]
    public void DanglingJunction()
    {
        using var f = new ChatPipelineFixture();
        var one = f.Chat("A", "one", 10);
        var gone = Directory.CreateDirectory(Path.Combine(f.Temp.Path, "gone")).FullName;
        var links = new[] { Path.Combine(f.Root("A"), "account-A", "dangling"), Path.Combine(f.Root("A"), "dangling-account") };
        foreach (var link in links) Junction.Create(link, gone);
        Directory.Delete(gone);
        try
        {
            Assert.Equal(one, Assert.Single(ClaudeChats.List(f.Root("A"))).ChatId);
            WorkingSessions.Find(f.Root("A"));
        }
        finally
        {
            foreach (var link in links) Directory.Delete(link);
        }
    }

    [Fact(DisplayName = "what a merge archives is a Storage archive the PowerShell app can restore")]
    public async Task ArchiveIsReadByPowerShell()
    {
        using var f = new ChatPipelineFixture();
        var one = f.Chat("A", "one", 10);
        var two = f.Chat("A", "two", 20);
        await Run(f, Merge("1", "A", one, two));
        var zip = Directory.GetFiles(f.Archive, "*.harchive.zip", SearchOption.AllDirectories).Order().First();

        var src = Path.Combine(TempFolder.AppFolder(), "..", "src");
        var script = $". '{Path.Combine(src, "Storage.Guard.ps1")}'; . '{Path.Combine(src, "Storage.Archive.ps1")}'; $r = Read-StorageArchive -ZipPath '{zip}'; " +
                     "$p = Get-StorageRestorePlan -Manifest $r.Manifest -Roots @{ ClaudeProjects = 'C:\\nowhere\\projects'; ClaudeProfiles = @(@{ Id = 'A'; Name = 'A'; SessionRoot = 'C:\\nowhere\\s'; IsDefault = $false }) }; " +
                     "\"$($r.Verified) $($r.Reason) $(@($p.Items).Count)\"";
        using var ps = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script])
            { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = ps.StandardOutput.ReadToEnd().Trim();
        var error = ps.StandardError.ReadToEnd();
        ps.WaitForExit();

        Assert.Equal("", error);
        Assert.Equal("True  2", output);
    }
}
