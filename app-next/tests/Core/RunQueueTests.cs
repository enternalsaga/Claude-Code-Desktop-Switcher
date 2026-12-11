using System.Collections.Concurrent;
using Switcher.Core;

namespace Switcher.Tests.Core;

public class RunQueueTests
{
    private static readonly QueueProfile Work = new("claude", "work", "Work");
    private static readonly QueueProfile Home = new("codex", "home", "Home");

    // the queue reads these from its own threads
    private readonly ConcurrentDictionary<string, int> open = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource> processes = new();
    private readonly List<string> ran = [];
    private readonly List<TimeSpan> settles = [];
    private readonly WriteLock writes = new();
    private bool unreadable;
    private Func<int, Task>? watch;

    private RunQueue Make() => new(
        p => unreadable ? new IdleResult(false, [], "cannot-check")
            : open.TryGetValue(p.Id, out var pid) ? new IdleResult(false, [pid], "running") : new IdleResult(true, [], ""),
        pid => watch is not null ? watch(pid) : Process(pid).Task,
        (time, _) => { settles.Add(time); return Task.CompletedTask; },
        writes);

    private TaskCompletionSource Process(int pid) => processes.GetOrAdd(pid, _ => new TaskCompletionSource());

    private void Close(string profile)
    {
        var pid = open[profile];
        open.TryRemove(profile, out _);
        Process(pid).SetResult();
    }

    private Func<CancellationToken, Task<QueueOutcome>> Say(string name) => _ =>
    {
        ran.Add(name);
        return Task.FromResult(new QueueOutcome(true, name + " done"));
    };

    private static async Task Until(Func<bool> done) => Assert.True(await Task.Run(() => SpinWait.SpinUntil(done, 5000)), "timed out");

    private static QueueItemView Item(RunQueue queue, string title) => queue.Items.Single(i => i.Title == title);

    [Fact]
    public async Task RunsOnceTheProfileClosedAndSettled()
    {
        open["work"] = 7;
        var queue = Make();

        queue.Add("rename", [Work], Say("rename"));
        Assert.Equal("waiting", Item(queue, "rename").State);
        Assert.Empty(ran);

        Close("work");
        await Until(() => Item(queue, "rename").State == "done");

        Assert.Equal(["rename"], ran);
        Assert.Equal([RunQueue.Settle], settles);
        Assert.Equal("rename done", Item(queue, "rename").Text);
    }

    [Fact]
    public async Task AProfileReopenedWithinTheSettleKeepsItWaitingOnTheNewProcess()
    {
        open["work"] = 7;
        var queue = new RunQueue(
            p => open.TryGetValue(p.Id, out var pid) ? new IdleResult(false, [pid], "running") : new IdleResult(true, [], ""),
            pid => Process(pid).Task,
            (_, _) => { if (settles.Count == 0) open["work"] = 8; settles.Add(default); return Task.CompletedTask; },
            writes);
        queue.Add("a", [Work], Say("a"));

        Close("work");
        await Until(() => processes.ContainsKey(8));
        Assert.Empty(ran);

        Close("work");
        await Until(() => ran.Count == 1);
    }

    [Fact]
    public async Task WaitsForEveryProfileOfTheItem()
    {
        open["work"] = 7;
        open["home"] = 9;
        var queue = Make();
        queue.Add("shared", [Work, Home], Say("shared"));

        Close("work");
        await Until(() => processes.ContainsKey(9));
        Assert.Empty(ran);

        Close("home");
        await Until(() => ran.Count == 1);
    }

    [Fact]
    public async Task ItemsOfOneProfileRunInTheOrderTheyWereAdded()
    {
        open["work"] = 7;
        var queue = Make();
        var first = new TaskCompletionSource<QueueOutcome>();
        queue.Add("first", [Work], async _ => { ran.Add("first"); return await first.Task; });
        queue.Add("second", [Work], Say("second"));

        Close("work");
        await Until(() => ran.Count == 1);
        Assert.Equal("waiting", Item(queue, "second").State);

        first.SetResult(new(true, ""));
        await Until(() => ran.Count == 2);
        Assert.Equal(["first", "second"], ran);
    }

    // the last check before a run is made with the write lock held: a Cancel made right then must still stop the item
    [Fact]
    public async Task ACancelBetweenTakingTheLockAndRunningStopsTheItem()
    {
        RunQueue queue = null!;
        var cancelled = false;
        queue = new RunQueue(
            _ =>
            {
                using var probe = new CancellationTokenSource();
                var shared = writes.SharedAsync(probe.Token);
                if (shared.IsCompletedSuccessfully) shared.Result.Dispose();
                else
                {
                    probe.Cancel();
                    if (!cancelled) cancelled = queue.Cancel(queue.Items.Single().Id);
                }
                return new IdleResult(true, [], "");
            },
            pid => Process(pid).Task, (_, _) => Task.CompletedTask, writes);

        queue.Add("gone", [Work], Say("gone"));
        await Until(() => cancelled);
        // the lock is free again once the item is done with
        using (await writes.ExclusiveAsync(default)) { }

        Assert.Empty(ran);
        Assert.Empty(queue.Items);
    }

    [Fact]
    public async Task ACancelledItemNeverRuns()
    {
        open["work"] = 7;
        var queue = Make();
        var id = queue.Add("gone", [Work], Say("gone"));

        Assert.True(queue.Cancel(id));
        Assert.Empty(queue.Items);
        Close("work");
        queue.Add("after", [Work], Say("after"));
        await Until(() => ran.Count == 1);
        Assert.Equal(["after"], ran);
    }

    [Fact]
    public void AProcessThatCannotBeWatchedIsRefused()
    {
        open["work"] = 7;
        watch = _ => throw new System.ComponentModel.Win32Exception(5);
        var queue = Make();

        var refused = Assert.Throws<QueueRefusedException>(() => queue.Add("a", [Work], Say("a")));

        Assert.Contains("Work", refused.Message);
        Assert.Empty(queue.Items);
    }

    [Fact]
    public void AProcessListThatCannotBeReadIsRefused()
    {
        unreadable = true;
        Assert.Throws<QueueRefusedException>(() => Make().Add("a", [Work], Say("a")));
    }

    [Fact]
    public async Task AProcessGoneBeforeItWasWatchedIsNotWaitedFor()
    {
        open["work"] = 7;
        watch = _ => { open.TryRemove("work", out var _); return new TaskCompletionSource().Task; };
        var queue = Make();

        queue.Add("a", [Work], Say("a"));

        await Until(() => ran.Count == 1);
    }

    [Fact]
    public async Task AFailedRunSaysSoAndTheNextOneStillRuns()
    {
        var queue = Make();
        queue.Add("bad", [Work], _ => throw new IOException("disk gone"));
        queue.Add("good", [Work], Say("good"));

        await Until(() => ran.Count == 1);

        Assert.Equal("failed", Item(queue, "bad").State);
        Assert.Equal("disk gone", Item(queue, "bad").Text);
    }

    [Fact]
    public async Task ARunWaitsForAWriteUnderWayAndAWriteMadeMeanwhileWaitsForTheRun()
    {
        var queue = Make();
        var user = await writes.SharedAsync(default);
        var run = new TaskCompletionSource<QueueOutcome>();
        queue.Add("queued", [Work], async _ => { ran.Add("queued"); return await run.Task; });
        Assert.False(await Task.Run(() => SpinWait.SpinUntil(() => ran.Count > 0, 100)));

        user.Dispose();
        await Until(() => ran.Count == 1);
        var later = writes.SharedAsync(default);
        Assert.False(later.IsCompleted);

        run.SetResult(new(true, ""));
        (await later.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
    }

    [Fact]
    public async Task UserWritesDoNotBlockEachOther()
    {
        using var first = await writes.SharedAsync(default);
        var second = writes.SharedAsync(default);
        Assert.True(second.IsCompleted);
        (await second).Dispose();
    }

    [Fact]
    public async Task TheExitOfARealProcessIsSeenAndAGoneOneIsNotWaitedFor()
    {
        using var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c set /p x=")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true, UseShellExecute = false,
        })!;
        var exit = RunQueue.ProcessExit(child.Id);
        Assert.False(exit.IsCompleted);

        child.StandardInput.WriteLine();
        await exit.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(RunQueue.ProcessExit(int.MaxValue - 1).IsCompleted);
    }

    [Fact]
    public async Task ADoneItemStaysUntilItIsDismissed()
    {
        var queue = Make();
        var changes = 0;
        queue.Changed += () => Interlocked.Increment(ref changes);
        var id = queue.Add("a", [Work], Say("a"));
        await Until(() => queue.Items.Single().State == "done");

        Assert.Equal(0, queue.Waiting);
        Assert.True(queue.Cancel(id));
        Assert.Empty(queue.Items);
        Assert.True(changes >= 3);
    }
}
