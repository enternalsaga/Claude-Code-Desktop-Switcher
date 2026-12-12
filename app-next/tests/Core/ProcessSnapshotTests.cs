using System.Text.RegularExpressions;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-40: one query of the process list answers every check of one Running() call.</summary>
public sealed class ProcessSnapshotTests
{
    private const string Desktop = @"C:\apps\Claude\app-1\Claude.exe", Agy = @"C:\p\Antigravity\Antigravity.exe",
        AgyIde = @"C:\p\Antigravity IDE\Antigravity IDE.exe", Isolated = @"C:\u\.agy-profiles\Two\electron";

    // like Win32_Process with WHERE Name='x': the whole name, whatever its case
    private sealed class FakeList(params ProcessInfo[] all) : IProcessSource
    {
        public List<string?> Asked { get; } = [];
        public Exception? Fails;

        public IReadOnlyList<ProcessInfo> Find(string? exeName)
        {
            Asked.Add(exeName);
            if (Fails is not null) throw Fails;
            return exeName is null ? all : all.Where(p => p.Name.Equals(exeName, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    private static ProcessInfo P(int id, string name, string? line, string? exe, int parent = 1) => new(id, parent, line, exe, name);

    private static FakeList Machine() => new(
        P(10, "claude.exe", "\"Claude.exe\" --user-data-dir=C:\\prof\\Work", Desktop),
        P(11, "Claude.exe", "Claude.exe --type=renderer", Desktop, 10),
        P(12, "claude.exe", "claude --resume", @"C:\u\.local\bin\claude.exe"),
        P(13, "node.exe", @"node C:\x\@anthropic-ai\claude-code\cli.js", @"C:\node\node.exe"),
        P(14, "node.exe", "node server.js", @"C:\node\node.exe"),
        P(15, "notclaude.exe", "claude-code", @"C:\x\notclaude.exe"),
        P(20, "ChatGPT.exe", "ChatGPT.exe", @"C:\Program Files\WindowsApps\OpenAI.Codex_1\ChatGPT.exe"),
        P(30, "Antigravity.exe", "Antigravity.exe", Agy),
        P(31, "Antigravity.exe", $"Antigravity.exe --user-data-dir={Isolated}", Agy),
        P(40, "Antigravity IDE.exe", "ide", AgyIde),
        P(50, "System", null, null, 0));

    private static string Everything(IProcessSource source)
    {
        var map = new RunningMap(source);
        var guard = new ProfileGuard(map);
        var pattern = RunningMap.DesktopExePattern(Desktop, false);
        var agy = map.AntigravityProfiles(Agy, fresh: true);
        var checks = new[]
        {
            guard.TestAntigravity(Agy), guard.TestAntigravity(Agy, Isolated), guard.TestAntigravity(AgyIde), guard.TestCodex(true, null),
        };
        return string.Join('\n',
            string.Join(';', map.Claude(pattern, @"C:\default", fresh: true).Select(r => $"{r.Key}={r.Value}")),
            string.Join(';', map.Codex(fresh: true).Select(r => $"{r.Key}={r.Value}")),
            string.Join(';', agy.Roots.Select(r => $"{r.Key}={r.Value}")), agy.Unknown,
            string.Join(';', checks.Select(c => $"{c.Idle}{c.Reason}{string.Join(',', c.Pids)}")),
            string.Join(';', ClaudeCliFolders.Find(source, pattern, pid => $@"D:\p{pid}")));
    }

    [Fact]
    public void ItGivesEveryCheckTheAnswerOfTheQueryPerNameWithOneQuery()
    {
        var one = Machine();

        var expected = Everything(Machine());

        Assert.Equal(expected, Everything(new ProcessSnapshot(one)));
        Assert.EndsWith(@"D:\p12;D:\p13", expected);
        Assert.Equal([null], one.Asked);
    }

    [Fact]
    public void NothingIsAskedBeforeItsFirstUseAndEveryNewOneAsksAgain()
    {
        var list = Machine();

        var first = new ProcessSnapshot(list);
        Assert.Empty(list.Asked);
        first.Find("node.exe");
        first.Find("claude.exe");
        new ProcessSnapshot(list).Find("node.exe");

        Assert.Equal(2, list.Asked.Count);
    }

    [Fact]
    public void AFailedQueryFailsEveryFindTheSameWay()
    {
        var list = Machine();
        list.Fails = new InvalidOperationException("WMI is down");
        var snapshot = new ProcessSnapshot(list);

        Assert.Same(list.Fails, Assert.Throws<InvalidOperationException>(() => snapshot.Find("claude.exe")));
        Assert.Same(list.Fails, Assert.Throws<InvalidOperationException>(() => snapshot.Find("ChatGPT.exe")));
        Assert.Equal("cannot-check", new ProfileGuard(new RunningMap(snapshot)).TestCodex(true, null).Reason);
        Assert.Throws<InvalidOperationException>(() => ClaudeCliFolders.Find(snapshot, new Regex("x")));
        Assert.Single(list.Asked);
    }

    [Fact]
    public void TheRealQueryNamesItsProcesses()
    {
        var mine = new WmiProcessSource().Find(null).Single(p => p.Id == Environment.ProcessId);

        Assert.Equal(Path.GetFileName(Environment.ProcessPath), mine.Name, ignoreCase: true);
    }
}
