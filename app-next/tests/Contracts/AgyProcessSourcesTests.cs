using Switcher.Core;

namespace Switcher.Tests.Contracts;

/// <summary>UI-41: the Antigravity page lists its profiles from one query; what guards a write keeps asking Windows.</summary>
public sealed class AgyProcessSourcesTests
{
    private const string App = @"C:\p\Antigravity\Antigravity.exe", Ide = @"C:\p\Antigravity IDE\Antigravity IDE.exe";

    private sealed class FakeList : IProcessSource
    {
        public List<ProcessInfo> Running { get; } = [];
        public int Queries;

        public IReadOnlyList<ProcessInfo> Find(string? exeName)
        {
            Queries++;
            return Running.Where(p => exeName is null || p.Name.Equals(exeName, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    [Fact]
    public void TheListAsksOnceForBothAppsAndTheGuardSeesAnAppStartedSince()
    {
        var windows = new FakeList();
        windows.Running.Add(new(30, 1, "ide", Ide, "Antigravity IDE.exe"));
        var (list, guard) = AgyServices.ProcessChecks(windows);

        Assert.Null(list(App).Default);
        Assert.Equal(30, list(Ide).Default);
        Assert.Equal(1, windows.Queries);

        windows.Running.Add(new(40, 1, "Antigravity.exe", App, "Antigravity.exe"));
        Assert.Equal("running", guard.TestAntigravity(App).Reason);
        windows.Running.Clear();
        Assert.True(guard.TestAntigravity(App).Idle);
    }
}
