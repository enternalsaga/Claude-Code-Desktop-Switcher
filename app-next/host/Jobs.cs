using System.Collections.Concurrent;
using Switcher.Core;

namespace Switcher;

[Bridge("job.cancel")] public sealed record JobCancelRequest(string JobId) : IRequest<JobCancelResult>;
public sealed record JobCancelResult(bool Cancelled);

/// <summary>Runs long work off the UI thread: job.progress while it runs, then exactly one job.done. Services start no threads.</summary>
public sealed class Jobs(Action<object> emit)
{
    private readonly ConcurrentDictionary<string, CancellationTokenSource> running = new();

    private sealed class Relay(Action<CoreProgress> report) : IProgress<CoreProgress>
    {
        // not Progress<T>: that posts to a synchronization context and could overtake job.done
        public void Report(CoreProgress value) => report(value);
    }

    public string Start(string method, Func<IProgress<CoreProgress>, CancellationToken, Task<object?>> work)
    {
        var id = Guid.NewGuid().ToString("N");
        // never disposed: Cancel may still hold it, and without a timer there is nothing to free
        var cancel = new CancellationTokenSource();
        running[id] = cancel;
        var progress = new Relay(p => emit(new JobProgressEvent(id, p.Done, p.Total, p.Text)));
        _ = Task.Run(async () =>
        {
            JobDoneEvent done;
            try { done = new(id, true, await work(progress, cancel.Token), null); }
            catch (Exception ex) { done = new(id, false, null, BridgeError.From(ex, method)); }
            running.TryRemove(id, out _);
            // a result that cannot be serialized must still end the job
            try { emit(done); }
            catch (Exception ex) { emit(new JobDoneEvent(id, false, null, BridgeError.From(ex, method))); }
        });
        return id;
    }

    /// <summary>False when no such job is running.</summary>
    public bool Cancel(string id)
    {
        if (!running.TryGetValue(id, out var cancel)) return false;
        cancel.Cancel();
        return true;
    }
}
