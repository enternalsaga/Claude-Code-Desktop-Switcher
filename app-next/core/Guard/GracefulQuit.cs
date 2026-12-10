using System.ComponentModel;
using System.Diagnostics;

namespace Switcher.Core;

/// <summary>
/// Stops an app the way Windows does before an update, so it can save what it was doing; the forced kill is only the fallback
/// (Stop-ProcessGracefully). <paramref name="shutdown"/> and <paramref name="kill"/> are replaced by tests.
/// </summary>
public sealed class GracefulQuit(IProcessSource processes, Func<int, TimeSpan, int>? shutdown = null, Action<int>? kill = null)
{
    public const string Graceful = "graceful", Forced = "forced", Failed = "failed";

    private readonly Func<int, TimeSpan, int> _shutdown = shutdown ?? RestartManagerShutdown.Shutdown;
    private readonly Action<int> _kill = kill ?? (id =>
    {
        using var process = Process.GetProcessById(id);
        process.Kill(entireProcessTree: true);
    });

    /// <summary>
    /// "graceful" (it quit by itself; children it left behind are ended), "forced" or "failed" (still running). A PID that now
    /// belongs to a program not named <paramref name="expectedName"/> (no .exe) is left alone: "failed". Throws only on cancel.
    /// </summary>
    public async Task<string> StopGracefullyAsync(int pid, string? expectedName = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(15);
        var children = new List<Process>();
        Process? main = null;
        try
        {
            main = Open(pid);
            if (main is null) return Graceful;
            if (!string.IsNullOrEmpty(expectedName) && !main.ProcessName.Equals(expectedName, StringComparison.OrdinalIgnoreCase)) return Failed;
            children = Descendants(pid);

            var watch = Stopwatch.StartNew();
            var code = -1;
            try { code = await Task.Run(() => _shutdown(pid, limit), ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
            if (code == 0)
                while (watch.Elapsed < limit && (Alive(main) || children.Any(Alive))) await Task.Delay(200, ct).ConfigureAwait(false);

            if (!Alive(main))
            {
                foreach (var child in children.Where(Alive)) TryKill(child.Id);
                return Graceful;
            }
            TryKill(pid);
            var forced = Stopwatch.StartNew();
            while (forced.Elapsed < TimeSpan.FromSeconds(3) && Alive(main)) await Task.Delay(100, ct).ConfigureAwait(false);
            return Alive(main) ? Failed : Forced;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return Failed; }
        finally
        {
            main?.Dispose();
            foreach (var child in children) child.Dispose();
        }
    }

    // the handle is taken at once: the object stays that process even if its number is reused
    private static Process? Open(int pid)
    {
        Process process;
        try { process = Process.GetProcessById(pid); }
        catch (ArgumentException) { return null; }
        try { _ = process.SafeHandle; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
        return process;
    }

    private List<Process> Descendants(int pid)
    {
        var found = new List<Process>();
        try
        {
            var children = processes.Find(null).ToLookup(p => p.ParentId, p => p.Id);
            var queue = new Queue<int>([pid]);
            var seen = new HashSet<int> { pid };
            while (queue.Count > 0)
                foreach (var id in children[queue.Dequeue()])
                {
                    if (!seen.Add(id)) continue;
                    queue.Enqueue(id);
                    if (Open(id) is { } process) found.Add(process);
                }
        }
        catch (Exception) { } // without the list only the main process is looked after
        return found;
    }

    private static bool Alive(Process process)
    {
        try { return !process.HasExited; }
        // no right to ask the process itself: look it up by number
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            using var again = Open(process.Id);
            return again is not null;
        }
    }

    private void TryKill(int pid)
    {
        try { _kill(pid); }
        catch (Exception) { } // the check that follows tells whether it is gone
    }
}
