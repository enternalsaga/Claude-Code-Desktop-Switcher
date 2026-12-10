using System.Diagnostics;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The cases of tests\ProfileGuard.Tests.ps1, on made-up process lists: no real app is looked at.</summary>
public class ProfileGuardTests
{
    private sealed class Fake(params ProcessInfo[] list) : IProcessSource
    {
        public int Reads;
        public bool Broken;

        public IReadOnlyList<ProcessInfo> Find(string? exeName)
        {
            Reads++;
            return Broken ? throw new InvalidOperationException("WMI is not available") : list;
        }
    }

    private const string Exe = @"C:\Program Files\WindowsApps\Claude_1.2.3.0_x64__pub\app\Claude.exe";
    private const string Default = @"D:\u\Roaming\Claude";

    private static ProfileGuard Guard(Fake source) => new(new RunningMap(source));

    private static ProcessInfo P(int id, string line, string path = Exe, int parent = 1) => new(id, parent, line, path);

    [Fact]
    public void ClaudeIdleRunningAndWhichProfile()
    {
        var pattern = RunningMap.DesktopExePattern(Exe, msix: true);
        var source = new Fake(
            P(10, "claude --type=renderer --user-data-dir=D:\\profiles\\ClaudeProfile-Work"),
            P(11, "claude.exe --resume", @"C:\Users\u\.local\bin\claude.exe"),
            P(4242, "\"Claude.exe\" --user-data-dir=\"D:\\profiles\\ClaudeProfile-Work\""),
            P(3, "Claude.exe", @"C:\Program Files\WindowsApps\Claude_9.9.9.9_x64__pub\app\Claude.exe"));
        var guard = Guard(source);

        var work = guard.TestClaude(@"D:\profiles\ClaudeProfile-Work\", pattern, Default);
        Assert.False(work.Idle);
        Assert.Equal([4242], work.Pids);
        Assert.Equal("running", work.Reason);
        Assert.Equal([3], guard.TestClaude(Default, pattern, Default).Pids); // an older build with no --user-data-dir is Default
        var other = guard.TestClaude(@"D:\profiles\ClaudeProfile-Other", pattern, Default);
        Assert.True(other.Idle);
        Assert.Empty(other.Pids);
        Assert.Equal("", other.Reason);
        Assert.Equal("cannot-check", guard.TestClaude(null, pattern, Default).Reason);
    }

    [Fact]
    public void CodexDefaultIsTheEmptyKey()
    {
        const string codex = @"C:\Program Files\WindowsApps\OpenAI.Codex_1_x64__pub\app\ChatGPT.exe";
        var guard = Guard(new Fake(P(3, "ChatGPT.exe", codex), P(55, "ChatGPT.exe --user-data-dir=D:\\cx\\Work\\electron", codex)));
        Assert.Equal([55], guard.TestCodex(false, @"D:\cx\Work\electron").Pids);
        Assert.Equal([3], guard.TestCodex(true, null).Pids);
        Assert.True(guard.TestCodex(false, @"D:\cx\Other\electron").Idle);
    }

    [Fact]
    public void AntigravityTakesTheRootProcessOfThisInstall()
    {
        const string exe = @"D:\apps\Antigravity\Antigravity.exe";
        var guard = Guard(new Fake(
            P(900, "Antigravity.exe", exe, parent: 808),
            P(808, "Antigravity.exe", exe),
            P(5, "Antigravity.exe --import=x", exe),
            P(6, "Antigravity.exe --user-data-dir=D:\\AgyProfile-x", exe),
            P(7, "Antigravity.exe", @"D:\other\Antigravity.exe")));
        Assert.Equal([808], guard.TestAntigravity(exe).Pids);
        Assert.True(Guard(new Fake()).TestAntigravity(exe).Idle);
    }

    [Fact]
    public void AFailedQueryIsNeverIdle()
    {
        var guard = Guard(new Fake { Broken = true });
        foreach (var result in new[] { guard.TestClaude(Default, RunningMap.DesktopExePattern(Exe, true), Default), guard.TestCodex(true, null), guard.TestAntigravity(Exe) })
        {
            Assert.False(result.Idle);
            Assert.Equal("cannot-check", result.Reason);
            Assert.Empty(result.Pids);
        }
    }

    [Fact]
    public void TheMapIsRememberedButTheGuardAsksAgain()
    {
        var source = new Fake();
        var map = new RunningMap(source);
        map.Codex();
        map.Codex();
        Assert.Equal(1, source.Reads);
        new ProfileGuard(map).TestCodex(true, null);
        Assert.Equal(2, source.Reads);
        map.Reset();
        map.Codex();
        Assert.Equal(3, source.Reads);
    }

    [Fact]
    public void WmiGivesTheCommandLineOfAProcess()
    {
        using var self = Process.GetCurrentProcess();
        var all = new WmiProcessSource().Find(Path.GetFileName(self.MainModule!.FileName));
        var me = Assert.Single(all, p => p.Id == self.Id);
        Assert.False(string.IsNullOrEmpty(me.CommandLine));
        Assert.True(me.ParentId > 0);
    }
}
