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

    private const string Agy = @"D:\apps\Antigravity\Antigravity.exe";
    private const string Work = @"D:\u\.agy-profiles\Work\electron", Home = @"D:\u s\.agy-profiles\Home\electron";

    [Fact]
    public void EveryAntigravityProfileHasItsOwnMainProcess()
    {
        var map = new RunningMap(new Fake(
            P(1, "Antigravity.exe", Agy),
            P(20, $"Antigravity.exe --user-data-dir=\"{Work}\"", Agy),
            P(21, $"Antigravity.exe --user-data-dir=\"{Work.ToUpperInvariant()}\\\"", Agy, parent: 20),
            // quoted as a whole, as .NET passes an argument with a space
            P(30, $"Antigravity.exe \"--user-data-dir={Home}\"", Agy),
            P(31, $"Antigravity.exe --type=renderer --user-data-dir={Work}", Agy),
            P(5, $"Antigravity.exe --import=x --user-data-dir={Work}", Agy))).AntigravityProfiles(Agy);

        Assert.False(map.Unknown);
        Assert.Equal(3, map.Roots.Count);
        Assert.Equal((1, 20, 30), (map.Roots[""], map.Roots[Work.ToLowerInvariant()], map.Roots[Home]));
    }

    [Theory]
    [InlineData(null, Agy)]
    [InlineData("Antigravity.exe", null)]
    [InlineData("Antigravity.exe --user-data-dir=\"D:\\half", Agy)]
    [InlineData("Antigravity.exe --user-data-dir= ", Agy)]
    [InlineData("Antigravity.exe --user-data-dir relative", Agy)]
    public void AProcessThatCannotBeReadLeavesTheOtherProfilesInDoubt(string? line, string? path)
    {
        var guard = Guard(new Fake(new ProcessInfo(7, 1, line, path)));

        var work = guard.TestAntigravity(Agy, Work);
        Assert.Equal((false, "cannot-check"), (work.Idle, work.Reason));
        // Default counts it, as it always has
        Assert.Equal([7], guard.TestAntigravity(Agy).Pids);
    }

    [Fact]
    public void AnIsolatedProfileIsIdleBesideOthersThatRun()
    {
        var guard = Guard(new Fake(P(1, "Antigravity.exe", Agy), P(20, $"Antigravity.exe --user-data-dir=\"{Work}\"", Agy)));

        Assert.True(guard.TestAntigravity(Agy, Home).Idle);
        Assert.Equal([20], guard.TestAntigravity(Agy, Work + "\\").Pids);
        Assert.Equal([1], guard.TestAntigravity(Agy).Pids);
        Assert.Equal("cannot-check", Guard(new Fake { Broken = true }).TestAntigravity(Agy, Work).Reason);
    }

    [Fact]
    public void AnUnforeseenDataFolderIsStillTheDefaultProfile()
    {
        var guard = Guard(new Fake(
            P(40, "Antigravity.exe --user-data-dir=C:\\elsewhere", Agy),
            P(20, $"Antigravity.exe --user-data-dir=\"{Work}\"", Agy)));

        Assert.Equal([40], guard.TestAntigravity(Agy).Pids);
        Assert.True(Guard(new Fake(P(20, $"Antigravity.exe --user-data-dir=\"{Work}\"", Agy))).TestAntigravity(Agy).Idle);
        // a profile named like the spike folders of before is still seen
        const string named = @"D:\u\.agy-profiles\AgyProfile-x\electron";
        var spike = Guard(new Fake(P(9, $"Antigravity.exe --user-data-dir={named}", Agy)));
        Assert.Equal([9], spike.TestAntigravity(Agy, named).Pids);
        Assert.True(spike.TestAntigravity(Agy).Idle);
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
