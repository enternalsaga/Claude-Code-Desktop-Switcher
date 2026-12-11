namespace Switcher.Core;

/// <summary>
/// Waits for one file of a profile to change, for the "Refresh quota" click. At most one watch per key; it ends with the
/// first change that its callback accepts, after <see cref="Life"/>, or on Dispose. The end is a single timer, nothing polls.
/// </summary>
public sealed class QuotaWatch(TimeProvider? clock = null) : IDisposable
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(5);

    private sealed class Watch(FileSystemWatcher file) : IDisposable
    {
        public FileSystemWatcher File => file;
        public ITimer? End { get; set; }

        public void Dispose()
        {
            file.Dispose();
            End?.Dispose();
        }
    }

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, Watch> watches = new(StringComparer.OrdinalIgnoreCase);

    public int Armed
    {
        get { lock (watches) return watches.Count; }
    }

    /// <summary>
    /// <paramref name="changed"/> runs on a background thread each time the file is written or appears, one call at a time,
    /// until it returns true. A folder that is not there arms nothing.
    /// </summary>
    public void Arm(string key, string file, Func<bool> changed)
    {
        var folder = Path.GetDirectoryName(file);
        lock (watches)
        {
            if (watches.Remove(key, out var old)) old.Dispose();
            if (!Directory.Exists(folder)) return;

            var watch = new Watch(new FileSystemWatcher(folder, Path.GetFileName(file))
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            });
            void Raised(object sender, FileSystemEventArgs e)
            {
                lock (watch)
                {
                    if (IsCurrent(key, watch) && changed()) End(key, watch);
                }
            }
            watch.File.Changed += Raised;
            watch.File.Created += Raised;
            watch.File.Renamed += (sender, e) => Raised(sender, e); // written as a temp file renamed over the old one
            watches[key] = watch;
            watch.End = clock.CreateTimer(_ => End(key, watch), null, Life, Timeout.InfiniteTimeSpan);
            watch.File.EnableRaisingEvents = true;
        }
    }

    public void Dispose()
    {
        lock (watches)
        {
            foreach (var watch in watches.Values) watch.Dispose();
            watches.Clear();
        }
    }

    private bool IsCurrent(string key, Watch watch)
    {
        lock (watches) return watches.TryGetValue(key, out var current) && current == watch;
    }

    // only this watch: a later click may already have replaced it
    private void End(string key, Watch watch)
    {
        lock (watches)
        {
            if (watches.TryGetValue(key, out var current) && current == watch) watches.Remove(key);
        }
        watch.Dispose();
    }
}
