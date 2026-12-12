using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Switcher;

/// <summary>
/// One Session Manager at a time: a second start asks the first to show its window and leaves, and a "-Launch" start hands its
/// launch to the first. The names are this app's own, never the old switcher's (that mutex is what the write gate looks for).
/// </summary>
public sealed class SingleInstance : IDisposable
{
    public const string DefaultName = @"Local\ClaudeSwitcherNext";

    private readonly string name;
    private readonly Mutex mutex;
    private readonly EventWaitHandle show;
    private readonly CancellationTokenSource closing = new();
    private RegisteredWaitHandle? listener;

    private SingleInstance(string name, Mutex mutex, EventWaitHandle show) => (this.name, this.mutex, this.show) = (name, mutex, show);

    /// <summary>The first instance, or null after the running one was asked to show itself (unless not
    /// <paramref name="showRunning"/>: a start into the tray stays quiet).</summary>
    public static SingleInstance? TryStart(string name = DefaultName, bool showRunning = true)
    {
        var mutex = new Mutex(true, name, out var first);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show");
        if (first) return new SingleInstance(name, mutex, show);
        if (showRunning)
        {
            AllowSetForegroundWindow(-1); // the user's click gave this process the right to raise a window: pass it on
            show.Set();
        }
        show.Dispose();
        mutex.Dispose();
        return null;
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    // pipe names are machine wide, the mutex is per session
    private static string Pipe(string name) => $"{name[(name.IndexOf('\\') + 1)..]}.{Process.GetCurrentProcess().SessionId}.launch";

    /// <summary>Runs <paramref name="onShow"/> on a pool thread each time a later start asks for the window.</summary>
    public void Listen(Action onShow) =>
        listener = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);

    /// <summary>Runs the launches that later starts hand over; what it throws is shown by the one that asked.</summary>
    public void Serve(Func<string, Task> launch)
    {
        var pipe = Pipe(name);
        NamedPipeServerStream Open() => new(pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var server = Open(); // before returning, so a start that comes right after finds it
        _ = Task.Run(async () =>
        {
            while (!closing.IsCancellationRequested)
            {
                try { await server.WaitForConnectionAsync(closing.Token); }
                catch (Exception ex) when (ex is OperationCanceledException or IOException) { server.Dispose(); return; }
                var connected = server;
                server = Open();
                _ = Task.Run(() => Answer(connected, launch));
            }
            server.Dispose();
        });
    }

    private static async Task Answer(NamedPipeServerStream pipe, Func<string, Task> launch)
    {
        await using var _ = pipe;
        try
        {
            using var reader = new StreamReader(pipe, leaveOpen: true);
            if (await reader.ReadLineAsync() is not { } line || JsonSerializer.Deserialize<string>(line) is not { } value) return;
            string? failure = null;
            try { await launch(value); }
            catch (Exception ex) { failure = ex.Message; }
            await using var writer = new StreamWriter(pipe, leaveOpen: true);
            await writer.WriteLineAsync(JsonSerializer.Serialize(failure));
        }
        catch (Exception ex) when (ex is IOException or JsonException) { Console.WriteLine($"host: forwarded launch: {ex.Message}"); }
    }

    // no profile has a "?" in its name, so this is never one
    private const string Open = "?open-storage:";

    /// <summary>What is handed over for "-Open storage"; <see cref="OpenFilter"/> reads it back.</summary>
    public static string OpenRequest(string filter) => Open + filter;

    /// <summary>The filter of an open request, or null when what was handed over is something else.</summary>
    public static string? OpenFilter(string forwarded) => forwarded.StartsWith(Open, StringComparison.Ordinal) ? forwarded[Open.Length..] : null;

    /// <summary>
    /// Hands "-Launch <paramref name="value"/>" to the running instance. False when there is none to take it, and this process
    /// then launches itself; <paramref name="failure"/> is the message to show.
    /// </summary>
    public static bool TryForward(string value, out string? failure, string name = DefaultName)
    {
        failure = null;
        if (!Mutex.TryOpenExisting(name, out var running)) return false;
        running.Dispose();
        using var pipe = new NamedPipeClientStream(".", Pipe(name), PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        try { pipe.Connect(2000); }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException) { return false; }
        // once sent, the launch is the other one's: never a second one from here
        try
        {
            AllowSetForegroundWindow(-1);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            writer.WriteLine(JsonSerializer.Serialize(value));
            using var reader = new StreamReader(pipe, leaveOpen: true);
            var line = reader.ReadLine() ?? throw new IOException("it closed without an answer.");
            failure = JsonSerializer.Deserialize<string?>(line);
        }
        catch (Exception ex) when (ex is IOException or JsonException) { failure = $"The running SessionJanus did not answer: {ex.Message}"; }
        return true;
    }

    // closing the last handle is what frees the name; releasing needs the thread that made it and adds nothing
    public void Dispose()
    {
        closing.Cancel();
        listener?.Unregister(null);
        show.Dispose();
        mutex.Dispose();
    }
}
