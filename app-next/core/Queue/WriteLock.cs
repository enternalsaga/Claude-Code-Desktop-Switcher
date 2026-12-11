namespace Switcher.Core;

/// <summary>
/// UI-43: keeps a queued run apart from every other write. The user's own writes are shared and, as before, do not wait for
/// each other; a queued run is exclusive. A queued run that is still waiting holds nobody up, because one of the user's writes
/// can last as long as a sign-in.
/// </summary>
public sealed class WriteLock
{
    private readonly object gate = new();
    private TaskCompletionSource freed = New();
    private int shared;
    private bool exclusive;

    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<IDisposable> SharedAsync(CancellationToken cancel, Action? waiting = null) => Take(false, cancel, waiting);

    public Task<IDisposable> ExclusiveAsync(CancellationToken cancel) => Take(true, cancel, null);

    private Task<IDisposable> Take(bool alone, CancellationToken cancel, Action? waiting)
    {
        // taken at once when it is free, so a write that need not wait starts on the caller's thread as it did
        lock (gate)
            if (TryTake(alone)) return Task.FromResult<IDisposable>(new Hold(this, alone));
        waiting?.Invoke();
        return Wait(alone, cancel);
    }

    private async Task<IDisposable> Wait(bool alone, CancellationToken cancel)
    {
        while (true)
        {
            Task changed;
            lock (gate)
            {
                if (TryTake(alone)) return new Hold(this, alone);
                changed = freed.Task;
            }
            await changed.WaitAsync(cancel).ConfigureAwait(false);
        }
    }

    private bool TryTake(bool alone)
    {
        if (exclusive || alone && shared > 0) return false;
        if (alone) exclusive = true;
        else shared++;
        return true;
    }

    private void Release(bool alone)
    {
        TaskCompletionSource old;
        lock (gate)
        {
            if (alone) exclusive = false;
            else shared--;
            old = freed;
            freed = New();
        }
        old.TrySetResult();
    }

    private sealed class Hold(WriteLock owner, bool alone) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) owner.Release(alone);
        }
    }
}
