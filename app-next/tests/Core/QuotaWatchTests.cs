using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The one-file watcher behind "Refresh quota", on temp files and a clock that only the test moves.</summary>
public sealed class QuotaWatchTests : IDisposable
{
    private readonly TempFolder tmp = new();
    private readonly ManualClock clock = new();
    private readonly QuotaWatch watch;
    private readonly SemaphoreSlim seen = new(0);
    private bool accept = true;
    private int calls;

    public QuotaWatchTests() => watch = new QuotaWatch(clock);

    public void Dispose()
    {
        watch.Dispose();
        tmp.Dispose();
    }

    private string History => Path.Combine(tmp.Path, "plan-usage-history.json");

    private bool Changed()
    {
        Interlocked.Increment(ref calls);
        seen.Release();
        return accept;
    }

    // as Claude Desktop writes it: a temp file renamed over the old one
    private void Write(string text)
    {
        var next = History + ".tmp";
        File.WriteAllText(next, text);
        File.Move(next, History, overwrite: true);
    }

    private async Task<bool> Seen(int milliseconds = 5000) => await seen.WaitAsync(milliseconds);

    // the watcher raises its events on other threads: a second one of the same write may still be on the way
    private async Task Quiet()
    {
        while (await Seen(300)) { }
    }

    [Fact]
    public async Task AChangeOfTheFileIsReadOnceAndEndsTheWatch()
    {
        Write("old");
        watch.Arm("claude|work", History, Changed);
        Assert.Equal(1, watch.Armed);

        File.WriteAllText(Path.Combine(tmp.Path, "other.json"), "not watched");
        Assert.False(await Seen(300));

        Write("new");
        Assert.True(await Seen());
        await Quiet();
        Assert.Equal(0, watch.Armed);
        var after = calls;
        Write("newer");
        Assert.False(await Seen(300));
        Assert.Equal(after, calls);
    }

    [Fact]
    public async Task AFileThatAppearsLaterIsSeen()
    {
        watch.Arm("claude|work", History, Changed);
        Write("first");
        Assert.True(await Seen());
    }

    [Fact]
    public async Task ItStaysArmedWhileTheReadingIsNotNewer()
    {
        accept = false;
        watch.Arm("claude|work", History, Changed);
        Write("half");
        Assert.True(await Seen());
        await Quiet();
        Assert.Equal(1, watch.Armed);
    }

    [Fact]
    public async Task ItIsGoneAfterFiveMinutes()
    {
        watch.Arm("claude|work", History, Changed);
        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(1, watch.Armed);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, watch.Armed);
        Write("late");
        Assert.False(await Seen(300));
    }

    [Fact]
    public async Task ASecondClickReplacesTheWatchOfThatProfile()
    {
        watch.Arm("claude|work", History, Changed);
        clock.Advance(TimeSpan.FromMinutes(4));
        watch.Arm("claude|work", History, Changed);
        Assert.Equal(1, watch.Armed);
        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(1, watch.Armed);

        watch.Dispose();
        Assert.Equal(0, watch.Armed);
        Assert.Equal(0, clock.Pending);
        Write("after dispose");
        Assert.False(await Seen(300));
    }

    [Fact]
    public void AFolderThatIsNotThereArmsNothing()
    {
        watch.Arm("claude|work", Path.Combine(tmp.Path, "gone", "plan-usage-history.json"), Changed);
        Assert.Equal(0, watch.Armed);
        Assert.Equal(0, clock.Pending);
    }

    private sealed class ManualClock : TimeProvider
    {
        private readonly List<Timer> timers = [];
        private TimeSpan now;

        public int Pending => timers.Count;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(this, () => callback(state), now + dueTime);
            timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            now += by;
            foreach (var timer in timers.Where(t => t.Due <= now).ToList())
            {
                timers.Remove(timer);
                timer.Fire();
            }
        }

        private sealed class Timer(ManualClock clock, Action fire, TimeSpan due) : ITimer
        {
            public TimeSpan Due => due;
            public void Fire() => fire();
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;
            public void Dispose() => clock.timers.Remove(this);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
