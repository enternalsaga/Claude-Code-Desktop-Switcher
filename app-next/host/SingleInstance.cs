using System.Runtime.InteropServices;

namespace Switcher;

/// <summary>
/// One Session Manager at a time: a second start asks the first to show its window and leaves. The names are this app's own,
/// never the old switcher's (that mutex is what the write gate looks for).
/// </summary>
public sealed class SingleInstance : IDisposable
{
    public const string DefaultName = @"Local\ClaudeSwitcherNext";

    private readonly Mutex mutex;
    private readonly EventWaitHandle show;
    private RegisteredWaitHandle? listener;

    private SingleInstance(Mutex mutex, EventWaitHandle show) => (this.mutex, this.show) = (mutex, show);

    /// <summary>The first instance, or null after the running one was asked to show itself.</summary>
    public static SingleInstance? TryStart(string name = DefaultName)
    {
        var mutex = new Mutex(true, name, out var first);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show");
        if (first) return new SingleInstance(mutex, show);
        AllowSetForegroundWindow(-1); // the user's click gave this process the right to raise a window: pass it on
        show.Set();
        show.Dispose();
        mutex.Dispose();
        return null;
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>Runs <paramref name="onShow"/> on a pool thread each time a later start asks for the window.</summary>
    public void Listen(Action onShow) =>
        listener = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);

    // closing the last handle is what frees the name; releasing needs the thread that made it and adds nothing
    public void Dispose()
    {
        listener?.Unregister(null);
        show.Dispose();
        mutex.Dispose();
    }
}
