using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;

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
/// UI-43: writes that wait until their profiles are closed. UI-44: with a <see cref="QueueStore"/> the waiting ones are kept in a
/// file; the next start offers them (<see cref="Pending"/>) and nothing runs until each is answered. Items that share a profile run in the order they
/// were added. Waiting is on the exit of the process the guard found, never a timer loop; after an exit the profile gets a
/// moment to settle and is checked once more, so a helper or a reopened app is waited for in turn. A run holds the write lock.
/// Nothing is ever closed here.
/// </summary>
public sealed class RunQueue(Func<QueueProfile, IdleResult> check, Func<int, Task> watch,
    Func<TimeSpan, CancellationToken, Task> delay, WriteLock writes, QueueStore? store = null)
{
    /// <summary>After a process exit: its helpers and last file writes get this long.</summary>
    // 3 s: Claude Desktop goes on writing records and its database for a moment after the process the guard saw has gone
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

    private sealed class Item(string id, string title, IReadOnlyList<QueueProfile> profiles, JsonNode? payload, DateTime queuedAt)
    {
        public readonly string Id = id, Title = title;
        public readonly JsonNode? Payload = payload;
        public readonly DateTime QueuedAt = queuedAt;
        public readonly IReadOnlyList<QueueProfile> Profiles = profiles;
        public readonly CancellationTokenSource Cancel = new();
        public readonly TaskCompletionSource Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string State = "waiting", Text = "";
        public object? Result;
    }

    private readonly List<Item> items = [];
    private readonly object saving = new(); // taken before items, never inside it
    private readonly List<SavedQueueItem> pending = [];
    private bool loaded;
    private volatile bool paused;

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

    /// <summary>Windows is ending the session: nothing starts from now on, and the file keeps what waits.</summary>
    public void Pause() => paused = true;

    /// <summary>What an earlier run left and nobody has answered yet. Reads the file the first time.</summary>
    public IReadOnlyList<SavedQueueItem> Pending
    {
        get { lock (saving) { Load(); return pending.ToList(); } }
    }

    /// <summary>Said when the file could not be read and was moved aside.</summary>
    public string? Note { get; private set; }

    /// <summary>Drops one saved item, or all of them when <paramref name="id"/> is null. How many.</summary>
    public int Discard(string? id)
    {
        lock (saving)
        {
            Load();
            var n = pending.RemoveAll(p => id is null || p.Id == id);
            Save();
            return n;
        }
    }

    // the file is read before anything is written over it
    private void Load()
    {
        if (loaded) return;
        loaded = true;
        if (store is null) return;
        var (found, note) = store.Load();
        pending.AddRange(found);
        Note = note;
    }

    // pending ones first (older), then what waits now; only items given a payload are kept
    private void Save()
    {
        if (store is null) return;
        List<SavedQueueItem> waiting;
        lock (items)
            waiting = items.Where(i => i.State == "waiting" && i.Payload is not null)
                .Select(i => new SavedQueueItem(i.Id, i.Title, i.Profiles, i.QueuedAt, i.Payload!)).ToList();
        try { store.Save([.. pending, .. waiting]); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"host: queue: not saved: {ex.Message}");
        }
    }

    private void Persist()
    {
        lock (saving)
        {
            Load();
            Save();
        }
    }

    /// <summary>
    /// The id of the new item. Throws <see cref="QueueRefusedException"/> when an app cannot be checked or watched.
    /// <paramref name="payload"/> keeps the item for the next start; <paramref name="queuedAt"/> is when it was first queued;
    /// <paramref name="resumes"/> is the saved item this one replaces.
    /// </summary>
    public string Add(string title, IReadOnlyList<QueueProfile> profiles, Func<CancellationToken, Task<QueueOutcome>> run,
        JsonNode? payload = null, DateTime? queuedAt = null, string? resumes = null)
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
        var item = new Item(Guid.NewGuid().ToString("N"), title, profiles, payload, queuedAt ?? DateTime.UtcNow);
        Task[] earlier;
        lock (saving)
        {
            Load();
            lock (items)
            {
                earlier = items.Where(i => Active(i) && Shares(i, item)).Select(i => i.Ended.Task).ToArray();
                items.Add(item);
            }
            if (resumes is not null) pending.RemoveAll(p => p.Id == resumes);
            Save();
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
        Persist();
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
                // Windows is ending: a profile it closed is no reason to run; the item stays in the file
                if (paused) return;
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
            if (paused || !items.Contains(item)) return false;
            item.State = "running";
        }
        // a run that has begun is not offered again after a crash: it may have written half of it
        Persist();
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
