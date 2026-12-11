using System.ComponentModel;
using System.Diagnostics;

namespace Switcher.Core;

/// <summary>A profile an item waits for. Harness: claude, codex or agy.</summary>
public sealed record QueueProfile(string Harness, string Id, string Name);

/// <summary>What a run came to; <paramref name="Text"/> is what the user is told.</summary>
public sealed record QueueOutcome(bool Ok, string Text, object? Result = null);

/// <summary>State: waiting, running, done or failed.</summary>
public sealed record QueueItemView(string Id, string Title, IReadOnlyList<QueueProfile> Profiles, string State, string Text, object? Result = null);

/// <summary>An item that cannot be queued, with the reason for the user.</summary>
public sealed class QueueRefusedException(string message) : Exception(message);

/// <summary>
/// UI-43: writes that wait until their profiles are closed. In memory only. Items that share a profile run in the order they
/// were added. Waiting is on the exit of the process the guard found, never a timer loop; after an exit the profile gets a
/// moment to settle and is checked once more, so a helper or a reopened app is waited for in turn. A run holds the write lock.
/// Nothing is ever closed here.
/// </summary>
public sealed class RunQueue(Func<QueueProfile, IdleResult> check, Func<int, Task> watch,
    Func<TimeSpan, CancellationToken, Task> delay, WriteLock writes)
{
    /// <summary>After a process exit: its helpers and last file writes get this long.</summary>
    // 3 s: Claude Desktop goes on writing records and its database for a moment after the process the guard saw has gone
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

    private sealed class Item(string id, string title, IReadOnlyList<QueueProfile> profiles)
    {
        public readonly string Id = id, Title = title;
        public readonly IReadOnlyList<QueueProfile> Profiles = profiles;
        public readonly CancellationTokenSource Cancel = new();
        public readonly TaskCompletionSource Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string State = "waiting", Text = "";
        public object? Result;
    }

    private readonly List<Item> items = [];

    public event Action? Changed;

    public IReadOnlyList<QueueItemView> Items
    {
        get { lock (items) return items.Select(i => new QueueItemView(i.Id, i.Title, i.Profiles, i.State, i.Text, i.Result)).ToList(); }
    }

    /// <summary>How many have not run yet or are running.</summary>
    public int Waiting
    {
        get { lock (items) return items.Count(Active); }
    }

    private static bool Active(Item item) => item.State is "waiting" or "running";

    /// <summary>The id of the new item. Throws <see cref="QueueRefusedException"/> when an app cannot be checked or watched.</summary>
    public string Add(string title, IReadOnlyList<QueueProfile> profiles, Func<CancellationToken, Task<QueueOutcome>> run)
    {
        var open = false;
        foreach (var profile in profiles)
        {
            var idle = check(profile);
            if (idle.Idle) continue;
            if (idle.Reason != "running") throw new QueueRefusedException(Unchecked(profile));
            _ = Watch(profile, idle.Pids[0]);
            open = true;
        }
        var item = new Item(Guid.NewGuid().ToString("N"), title, profiles);
        Task[] earlier;
        lock (items)
        {
            earlier = items.Where(i => Active(i) && Shares(i, item)).Select(i => i.Ended.Task).ToArray();
            items.Add(item);
        }
        Changed?.Invoke();
        _ = Task.Run(() => WaitAndRun(item, earlier, open, run));
        return item.Id;
    }

    /// <summary>Takes a waiting or ended item off the list; asks a running one to stop. False: there is none.</summary>
    public bool Cancel(string id)
    {
        Item? item;
        lock (items)
        {
            item = items.FirstOrDefault(i => i.Id == id);
            if (item is null) return false;
            if (item.State != "running") items.Remove(item);
        }
        item.Cancel.Cancel();
        Changed?.Invoke();
        return true;
    }

    private static bool Shares(Item a, Item b) => a.Profiles.Any(p => b.Profiles.Any(q => q.Harness == p.Harness &&
        q.Id.Equals(p.Id, StringComparison.OrdinalIgnoreCase)));

    private static string Unchecked(QueueProfile profile) => $"The running apps could not be checked, so '{profile.Name}' cannot be waited for.";

    private Task Watch(QueueProfile profile, int pid)
    {
        try { return watch(pid); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            throw new QueueRefusedException(
                $"SessionJanus cannot watch the app of '{profile.Name}' (is it run as administrator or as another user?): {ex.Message}");
        }
    }

    // the first profile of the item that is not closed, or null
    private (QueueProfile Profile, IdleResult Idle)? Open(Item item)
    {
        foreach (var profile in item.Profiles)
            if (check(profile) is { Idle: false } idle) return (profile, idle);
        return null;
    }

    // settle: an app of the item was open and its end has not been given its moment yet
    private async Task WaitAndRun(Item item, Task[] earlier, bool settle, Func<CancellationToken, Task<QueueOutcome>> run)
    {
        var cancel = item.Cancel.Token;
        try
        {
            await Task.WhenAll(earlier).WaitAsync(cancel).ConfigureAwait(false);
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (Open(item) is { } open)
                {
                    if (open.Idle.Reason != "running") throw new QueueRefusedException(Unchecked(open.Profile));
                    var pid = open.Idle.Pids[0];
                    var exit = Watch(open.Profile, pid);
                    // it may have gone, and its number taken by another process, before it was watched
                    var still = check(open.Profile);
                    if (!still.Idle && still.Pids.Contains(pid)) await exit.WaitAsync(cancel).ConfigureAwait(false);
                    settle = true;
                    continue;
                }
                if (settle)
                {
                    settle = false;
                    await delay(Settle, cancel).ConfigureAwait(false);
                    continue;
                }
                using (await writes.ExclusiveAsync(cancel).ConfigureAwait(false))
                {
                    // opened again while another write was made: back to waiting
                    if (Open(item) is not null) continue;
                    if (!Start(item)) return;
                    var outcome = await run(cancel).ConfigureAwait(false);
                    item.Result = outcome.Result;
                    Move(item, outcome.Ok ? "done" : "failed", outcome.Text);
                    return;
                }
            }
        }
        catch (OperationCanceledException) { Move(item, "failed", "Stopped."); }
        catch (Exception ex) { Move(item, "failed", ex.Message); }
        finally { item.Ended.TrySetResult(); }
    }

    // one step with Cancel's: a cancelled item is off the list before its token says so
    private bool Start(Item item)
    {
        lock (items)
        {
            if (!items.Contains(item)) return false;
            item.State = "running";
        }
        Changed?.Invoke();
        return true;
    }

    private void Move(Item item, string state, string text)
    {
        lock (items) (item.State, item.Text) = (state, text);
        Changed?.Invoke();
    }

    /// <summary>Done when the process with that id has exited; at once when it is gone already. Throws when it cannot be watched.</summary>
    public static Task ProcessExit(int pid)
    {
        Process process;
        try { process = Process.GetProcessById(pid); }
        catch (ArgumentException) { return Task.CompletedTask; }
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.Exited += (_, _) =>
        {
            exited.TrySetResult();
            process.Dispose();
        };
        process.EnableRaisingEvents = true;
        return exited.Task;
    }
}
