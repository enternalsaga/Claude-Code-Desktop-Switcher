using System.Collections.Concurrent;
using Switcher.Core;

namespace Switcher.Tests.Contracts;

public class JobsTests
{
    private readonly BlockingCollection<object> events = new();

    private T Next<T>()
    {
        Assert.True(events.TryTake(out var data, TimeSpan.FromSeconds(60)), "no event within 60 s"); // a guard only: a loaded pool can start the job late
        return Assert.IsType<T>(data);
    }

    [Fact]
    public void ReportsProgressThenTheResultOffTheCallingThread()
    {
        var jobs = new Jobs(events.Add);
        var caller = Environment.CurrentManagedThreadId;
        var thread = caller;

        var id = jobs.Start("test.job", (progress, _) =>
        {
            thread = Environment.CurrentManagedThreadId;
            progress.Report(new CoreProgress(1, 2, "one"));
            return Task.FromResult<object?>("done");
        });

        Assert.Equal(new JobProgressEvent(id, 1, 2, "one"), Next<JobProgressEvent>());
        Assert.Equal(new JobDoneEvent(id, true, "done", null), Next<JobDoneEvent>());
        Assert.NotEqual(caller, thread);
    }

    [Fact]
    public void AFailedJobEndsWithAnInternalError()
    {
        var jobs = new Jobs(events.Add);

        var id = jobs.Start("test.job", (_, _) => throw new InvalidOperationException("boom"));

        Assert.Equal(new JobDoneEvent(id, false, null, new BridgeError("internal", "boom")), Next<JobDoneEvent>());
    }

    [Fact]
    public void CancelEndsTheJobAsCancelled()
    {
        var jobs = new Jobs(events.Add);
        var id = jobs.Start("test.job", async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null; });

        Assert.True(jobs.Cancel(id));

        var done = Next<JobDoneEvent>();
        Assert.False(done.Ok);
        Assert.Equal("cancelled", done.Error?.Code);
        Assert.False(jobs.Cancel(id));
        Assert.False(jobs.Cancel("never-started"));
    }
}
