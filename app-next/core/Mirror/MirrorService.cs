using System.Collections.Concurrent;
using System.Globalization;

namespace Switcher.Core;

public sealed record MirrorCodexProfile(string Id, bool IsDefault);

/// <summary>Imports a Claude transcript into a Codex profile; the answer is imported, exists, skipped or not-detected.</summary>
public delegate Task<string> MirrorCodexImport(string sourcePath, string codexProfileId, CancellationToken cancel);

public static class MirrorCodexSync
{
    /// <summary>The sync through Codex's own importer; a profile that is gone fails the job, so it is tried again.</summary>
    public static MirrorCodexImport Through(CodexExternalImport import, Func<IReadOnlyList<CodexProfile>> profiles) =>
        (sourcePath, profileId, _) => profiles().FirstOrDefault(p => p.Id == profileId) is { } profile
            ? Task.FromResult(import.FromSource(sourcePath, profile).Status)
            : throw new CodexException($"Codex profile not found: {profileId}");
}

/// <summary>
/// The live mirror. Watchers and their events only put keys on a queue; everything else happens in <see cref="Tick"/> and the
/// other calls, which the host makes from one thread of its choice (every 500 ms).
/// </summary>
/// <param name="watch">Off in tests, which report changes themselves: a watcher's event arrives whenever it likes.</param>
/// <param name="run">How a sync job is started; the thread pool unless a test runs it in place.</param>
public sealed class MirrorService(string folder, MirrorReader reader, MirrorCodexImport? import = null,
    Func<IReadOnlyList<MirrorCodexProfile>>? codexProfiles = null, Func<DateTimeOffset>? clock = null, bool watch = true,
    Func<Func<Task<string>>, Task<string>>? run = null) : IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(2);

    private sealed class Runtime
    {
        public DateTimeOffset? UpdatedAt, LastEvent, LastError, SyncAt;
        public string Error = "", SyncStatus = "", SyncError = "";
        public bool NeedsSync;
    }

    private readonly ConcurrentDictionary<string, DateTimeOffset> queue = new();
    private readonly Dictionary<string, Runtime> runtime = [];
    private readonly Dictionary<string, (string Key, Task<string> Task)> jobs = [];
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly CancellationTokenSource stop = new();
    private List<MirrorPin> pins = [];
    private volatile bool watcherFailed;

    private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;

    public IReadOnlyList<MirrorPin> Pins => pins;

    public void Start()
    {
        Reload();
        ExportAll();
    }

    /// <summary>Reads pins.json again and watches the source file of every pin.</summary>
    private void Reload()
    {
        StopWatchers();
        pins = MirrorPins.Read(folder);
        foreach (var pin in watch ? pins : [])
        {
            var parent = Path.GetDirectoryName(pin.SourcePath);
            if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) continue;
            var key = pin.Key;
            var watcher = new FileSystemWatcher(parent, Path.GetFileName(pin.SourcePath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size, InternalBufferSize = 65536,
            };
            watcher.Changed += (_, _) => Changed(key);
            watcher.Created += (_, _) => Changed(key);
            watcher.Renamed += (_, _) => Changed(key);
            watcher.Error += (_, _) => watcherFailed = true;
            watcher.EnableRaisingEvents = true;
            watchers.Add(watcher);
        }
    }

    /// <summary>A source file changed; may be called from any thread.</summary>
    public void Changed(string key) => queue[key] = Now;

    private Runtime Of(string key) => runtime.TryGetValue(key, out var r) ? r : runtime[key] = new Runtime();

    private bool Export(MirrorPin pin)
    {
        var state = Of(pin.Key);
        try
        {
            var result = MirrorExport.Export(pin, reader, Now);
            if (result == "written")
            {
                (state.UpdatedAt, state.Error) = (Now, "");
                if (pin.CodexSync) (state.NeedsSync, state.LastEvent) = (true, state.LastEvent ?? Now);
            }
            return result != "unchanged";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            (pin.State, state.Error) = ("error", ex.Message);
            return true;
        }
    }

    private void ExportAll()
    {
        var changed = false;
        foreach (var pin in pins) changed |= Export(pin);
        if (changed) MirrorPins.Write(folder, pins);
    }

    public void Tick()
    {
        CompleteJobs();
        if (watcherFailed)
        {
            watcherFailed = false;
            ExportAll();
        }
        var changed = false;
        foreach (var (key, at) in queue.ToArray())
        {
            if (Now - at < Delay || !queue.TryRemove(new KeyValuePair<string, DateTimeOffset>(key, at))) continue;
            if (pins.FirstOrDefault(p => p.Key == key) is not { } pin) continue;
            // the quiet time of a sync starts at the last change of the file
            if (pin.CodexSync) Of(key).LastEvent = at;
            changed |= Export(pin);
        }
        if (changed) MirrorPins.Write(folder, pins);
        StartJobs();
    }

    private void StartJobs()
    {
        if (import is null) return;
        var waiting = pins.Where(p => p.CodexSync && Of(p.Key).NeedsSync).ToList();
        if (waiting.Count == 0) return;
        var profiles = codexProfiles?.Invoke() ?? [];
        foreach (var pin in waiting)
        {
            var state = Of(pin.Key);
            var profile = profiles.FirstOrDefault(p => p.Id == pin.CodexProfileId) ?? profiles.FirstOrDefault(p => p.IsDefault);
            if (profile is null || !MirrorStatus.SyncDue(pin, state.LastEvent, state.LastError, Now, jobs.ContainsKey(profile.Id))) continue;
            var (source, id) = (pin.SourcePath, profile.Id);
            Func<Task<string>> job = () => import(source, id, stop.Token);
            jobs[id] = (pin.Key, run is null ? Task.Run(job) : run(job));
            state.NeedsSync = false;
        }
    }

    private void CompleteJobs()
    {
        var dirty = false;
        foreach (var (profile, job) in jobs.Where(j => j.Value.Task.IsCompleted).ToList())
        {
            jobs.Remove(profile);
            var state = Of(job.Key);
            state.SyncAt = Now;
            if (job.Task.IsCompletedSuccessfully) (state.SyncStatus, state.SyncError) = (job.Task.Result, "");
            else
            {
                (state.SyncStatus, state.SyncError) = ("error", SecretScan.Protect(job.Task.Exception?.InnerException?.Message ?? "Codex sync was stopped."));
                (state.LastError, state.NeedsSync) = (Now, true);
            }
            if (pins.FirstOrDefault(p => p.Key == job.Key) is not { CodexSync: true } pin) continue;
            (pin.CodexSyncStatus, pin.CodexSyncAt, pin.CodexSyncError) = (state.SyncStatus, Now.UtcDateTime.ToString("o"), state.SyncError);
            dirty = true;
        }
        if (dirty) MirrorPins.Write(folder, pins);
    }

    public MirrorPin Pin(MirrorChat chat)
    {
        var key = MirrorPins.Add(folder, chat).Key;
        Reload();
        var pin = pins.First(p => p.Key == key);
        if (Export(pin)) MirrorPins.Write(folder, pins);
        return pin;
    }

    public void Unpin(string harness, string id)
    {
        MirrorPins.Remove(folder, harness, id);
        runtime.Remove(MirrorPins.Key(harness, id));
        Reload();
    }

    /// <summary>Sync of a pinned Claude chat to a Codex profile; null turns it off.</summary>
    public void SetCodexSync(string harness, string id, string? codexProfileId)
    {
        var key = MirrorPins.Key(harness, id);
        if (pins.FirstOrDefault(p => p.Key == key) is not { } pin) return;
        var state = Of(key);
        (pin.CodexSync, pin.CodexProfileId) = (codexProfileId is not null, codexProfileId);
        (pin.CodexSyncStatus, pin.CodexSyncAt, pin.CodexSyncError) = ("", null, "");
        (state.SyncStatus, state.SyncAt, state.SyncError, state.LastError) = ("", null, "", null);
        state.NeedsSync = codexProfileId is not null;
        if (state.NeedsSync) state.LastEvent ??= Now;
        MirrorPins.Write(folder, pins);
    }

    /// <summary>The Mirror column of one chat; empty for a chat that is not pinned.</summary>
    public string StatusText(string harness, string id)
    {
        var key = MirrorPins.Key(harness, id);
        if (pins.FirstOrDefault(p => p.Key == key) is not { } pin) return "";
        var state = Of(key);
        DateTimeOffset? saved = DateTimeOffset.TryParse(pin.CodexSyncAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
        // what this run saw is newer than what pins.json says
        var live = state.SyncStatus.Length > 0;
        return MirrorStatus.Text(pin.State, state.Error, pin.CodexSync, live ? state.SyncStatus : pin.CodexSyncStatus, live ? state.SyncAt : saved,
            live ? state.SyncError : pin.CodexSyncError, state.UpdatedAt, state.NeedsSync);
    }

    private void StopWatchers()
    {
        foreach (var watcher in watchers) watcher.Dispose();
        watchers.Clear();
    }

    public void Dispose()
    {
        StopWatchers();
        stop.Cancel();
        stop.Dispose();
    }
}
