using System.Diagnostics;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The cases of tests\GracefulQuit.Tests.ps1. Only throwaway processes started here are ever touched.</summary>
public sealed class GracefulQuitTests : IDisposable
{
    private readonly List<Process> _started = [];
    private readonly List<int> _killed = [];
    private readonly List<string> _readyFiles = [];

    // only a guard against a hang: what ends each wait is the process itself, and under load that can take far longer than usual
    private static readonly int Bound = (int)TestWait.Guard.TotalMilliseconds;

    public void Dispose()
    {
        foreach (var p in _started)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            p.Dispose();
        }
        foreach (var file in _readyFiles) File.Delete(file);
    }

    // its own hidden console, so the Restart Manager can close it
    private Process Sleeper(string command = "Start-Sleep 600", string? readyFile = null)
    {
        if (readyFile is not null)
        {
            _readyFiles.Add(readyFile);
            command = $"Set-Content -LiteralPath '{readyFile.Replace("'", "''")}' ready; {command}";
        }
        var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -Command \"{command}\"")
        {
            UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden,
        })!;
        _started.Add(p);
        return p;
    }

    private static void WaitReady(string file)
    {
        for (var watch = Stopwatch.StartNew(); !File.Exists(file); Thread.Sleep(100))
            Assert.True(watch.Elapsed < Seconds(120), $"The sleeper process did not start within 120 s: {file}");
    }

    private static void Stop(int id)
    {
        using var p = Process.GetProcessById(id);
        p.Kill();
        p.WaitForExit(Bound);
    }

    private void Kill(int id)
    {
        _killed.Add(id);
        Stop(id);
    }

    private GracefulQuit Quit(Func<int, TimeSpan, int>? shutdown, Action<int>? kill = null) => new(new WmiProcessSource(), shutdown, kill ?? Kill);

    private static TimeSpan Seconds(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public async Task AnAppThatClosesByItselfIsGraceful()
    {
        var p = Sleeper();
        var result = await Quit((id, _) => { Stop(id); return 0; }).StopGracefullyAsync(p.Id, timeout: Seconds(5));
        Assert.Equal("graceful", result);
        Assert.Empty(_killed);
        Assert.True(p.WaitForExit(Bound));
    }

    [Fact]
    public async Task ARefusalOrAnExceptionFallsBackToTheKill()
    {
        foreach (var shutdown in new Func<int, TimeSpan, int>[] { (_, _) => 351, (_, _) => throw new InvalidOperationException("no rstrtmgr") })
        {
            var p = Sleeper();
            var result = await Quit(shutdown).StopGracefullyAsync(p.Id, timeout: Seconds(5));
            Assert.True(result == "forced", $"{result}; kill asked {_killed.Contains(p.Id)}, exited {p.HasExited}{(p.HasExited ? $" with {p.ExitCode}" : "")}");
            Assert.Contains(p.Id, _killed);
            Assert.True(p.WaitForExit(Bound));
        }
    }

    [Fact]
    public async Task StillRunningAtTheTimeoutIsForced()
    {
        var p = Sleeper();
        var watch = Stopwatch.StartNew();
        Assert.Equal("forced", await Quit((_, _) => 0).StopGracefullyAsync(p.Id, timeout: Seconds(2)));
        Assert.True(watch.Elapsed >= Seconds(1.5));
        Assert.True(p.WaitForExit(Bound));
    }

    [Fact]
    public async Task AProcessThatCannotBeStoppedIsFailed()
    {
        var p = Sleeper();
        var result = await Quit((_, _) => 351, _ => throw new UnauthorizedAccessException()).StopGracefullyAsync(p.Id, timeout: Seconds(1));
        Assert.Equal("failed", result);
        Assert.False(p.HasExited);
    }

    [Fact]
    public async Task AChildLeftBehindIsEndedToo()
    {
        var parent = Sleeper("Start-Process powershell.exe -ArgumentList '-NoProfile','-Command','Start-Sleep 600' -WindowStyle Hidden; Start-Sleep 600");
        ProcessInfo? child = null;
        for (var watch = Stopwatch.StartNew(); child is null && watch.Elapsed < Seconds(120); Thread.Sleep(200))
            child = new WmiProcessSource().Find("powershell.exe").FirstOrDefault(x => x.ParentId == parent.Id);
        Assert.NotNull(child);
        var childProcess = Process.GetProcessById(child.Id);
        _started.Add(childProcess);

        var result = await Quit((id, _) => { Stop(id); return 0; }).StopGracefullyAsync(parent.Id, timeout: Seconds(2));
        Assert.Equal("graceful", result);
        Assert.Contains(child.Id, _killed);
        Assert.True(childProcess.WaitForExit(Bound));
    }

    [Fact]
    public async Task AProcessAlreadyGoneIsGraceful()
    {
        var p = Sleeper();
        var id = p.Id;
        p.Kill();
        p.WaitForExit();
        p.Dispose();
        _started.Remove(p);
        var result = await Quit((_, _) => throw new InvalidOperationException("must not be called")).StopGracefullyAsync(id, timeout: Seconds(1));
        Assert.Equal("graceful", result);
        Assert.Empty(_killed);
    }

    [Fact]
    public async Task TheWrongNameIsLeftAlone()
    {
        var p = Sleeper();
        var asked = false;
        var result = await Quit((_, _) => { asked = true; return 0; }).StopGracefullyAsync(p.Id, "claude", Seconds(2));
        Assert.Equal("failed", result);
        Assert.False(asked);
        Assert.Empty(_killed);
        Assert.False(p.HasExited);

        Assert.Equal("graceful", await Quit((id, _) => { Stop(id); return 0; }).StopGracefullyAsync(p.Id, "PowerShell", Seconds(5)));
    }

    [Fact]
    public async Task TheRealRestartManagerAndKill()
    {
        var ready = Path.Combine(Path.GetTempPath(), $"gq-ready-{Guid.NewGuid():N}.txt");
        var p = Sleeper(readyFile: ready);
        WaitReady(ready);
        var watch = Stopwatch.StartNew();
        var result = await new GracefulQuit(new WmiProcessSource()).StopGracefullyAsync(p.Id, "powershell", Seconds(60));
        Assert.Equal("graceful", result);
        Assert.True(p.WaitForExit(Bound));
        Assert.True(watch.Elapsed < Seconds(60));

        var other = Sleeper();
        Assert.Equal("forced", await new GracefulQuit(new WmiProcessSource(), (_, _) => 351).StopGracefullyAsync(other.Id, timeout: Seconds(5)));
        Assert.True(other.WaitForExit(Bound));
    }
}
