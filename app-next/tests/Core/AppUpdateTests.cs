using System.Globalization;
using System.Text.RegularExpressions;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The cases of tests\AppUpdate.Tests.ps1. Process lists, windows, stopping and starting are doubles.</summary>
public sealed class AppUpdateTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeApp _app = new();
    private static readonly DateTime T0 = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() => _temp.Dispose();

    private sealed class FakeApp : IAppControl
    {
        public List<string> Stopped { get; } = [];
        public List<string> Launched { get; } = [];
        public bool LaunchFails { get; set; }

        public Task<string> StopAsync(int pid, string expectedName, CancellationToken ct = default)
        {
            Stopped.Add($"{pid}/{expectedName}");
            return Task.FromResult("forced");
        }

        public Task LaunchAsync(string profilePath, CancellationToken ct = default)
        {
            if (LaunchFails) throw new InvalidOperationException("start failed");
            Launched.Add(profilePath);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeProcesses(params ProcessInfo[] list) : IProcessSource
    {
        public IReadOnlyList<ProcessInfo> Find(string? exeName) => list;
    }

    private static AppVersionSnapshot Snapshot(string? claude) => new(new("Msix", claude, @"C:\c\Claude.exe"), "2.0.0", [new("app", "3.0.0")]);

    [Fact(DisplayName = "update: one pending entry, one log line, snapshot moved on; first start and unchanged report nothing")]
    public void SnapshotIsSavedAndChangesReported()
    {
        var settings = new SettingsStore(Path.Combine(_temp.Path, "settings.json"));
        List<string> log = [], updatedFrom = [];
        IReadOnlyList<AppChange> Run(string version) => AppVersions.Update(settings, Snapshot(version), log.Add, updatedFrom.Add);

        Assert.Empty(Run("1.0.0"));
        Assert.Empty(log);
        Assert.Equal(new AppChange("claude", "1.0.0", "1.1.0"), Assert.Single(Run("1.1.0")));
        Assert.Equal("App updated since the last start: claude 1.0.0 -> 1.1.0", Assert.Single(log));
        // start-up: a Claude change saves the running profiles under the old version
        Assert.Equal("1.0.0", Assert.Single(updatedFrom));
        Assert.Empty(Run("1.1.0"));
    }

    [Fact(DisplayName = "a failing save does not throw, and the change is still reported")]
    public void AFailingSaveStillReports()
    {
        var file = Path.Combine(_temp.Path, "settings.json");
        var settings = new SettingsStore(file, () => { });
        AppVersions.Update(settings, Snapshot("1.0.0"));
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try { Assert.Single(AppVersions.Update(settings, Snapshot("1.1.0"))); }
        finally { File.SetAttributes(file, FileAttributes.Normal); }
    }

    private static readonly ProfileListItem ProfileA = new("A", "A", @"D:\p\ClaudeProfile-A", false, null, null);

    private static StaleProcesses Stale(Func<IReadOnlyList<int>, bool> hasWindow, List<TimeSpan>? slept = null, bool running = true)
    {
        const string exe = @"C:\app\Claude.exe";
        var list = running
            ? new ProcessInfo[]
            {
                new(100, 1, $"\"{exe}\" --user-data-dir=\"{ProfileA.Path}\"", exe),
                new(101, 100, $"\"{exe}\" --type=gpu-process --user-data-dir=\"{ProfileA.Path}\"", exe),
            }
            : [];
        return new StaleProcesses(new FakeProcesses(list), new Regex(@"^C:\\app\\"), hasWindow, (time, _) =>
        {
            slept?.Add(time);
            return Task.CompletedTask;
        });
    }

    [Fact(DisplayName = "only the root is stopped, with the expected name claude; a profile with a window is never stopped")]
    public async Task OnlyStaleRootsAreStopped()
    {
        Assert.Equal([new StoppedProcess(100, "forced")], await Stale(_ => false).StopAsync(ProfileA, _app));
        Assert.Equal(["100/claude"], _app.Stopped);
        _app.Stopped.Clear();
        Assert.Empty(await Stale(_ => true).StopAsync(ProfileA, _app));
        Assert.Empty(_app.Stopped);
        Assert.Empty(Stale(_ => throw new InvalidOperationException("EnumWindows failed")).Find(ProfileA));
    }

    [Fact(DisplayName = "launch stuck: processes and no window for the whole wait")]
    public async Task LaunchStuck()
    {
        var slept = new List<TimeSpan>();
        Assert.True(await Stale(_ => false, slept).LaunchStuckAsync(ProfileA));
        Assert.Equal(10, slept.Count);
        slept.Clear();
        Assert.False(await Stale(_ => true, slept).LaunchStuckAsync(ProfileA));
        Assert.Empty(slept);
        var checks = 0;
        Assert.False(await Stale(_ => ++checks > 3).LaunchStuckAsync(ProfileA));
        Assert.False(await Stale(_ => false, running: false).LaunchStuckAsync(ProfileA, 3));
    }

    private UpdateReopen Reopen() => new(_temp.Path, @"D:\roam\Claude");

    private string Profile(string name, string config)
    {
        _temp.Write(Path.Combine(name, "config.json"), config);
        return Path.Combine(_temp.Path, name);
    }

    [Fact(DisplayName = "a failing launch does not throw, and is not tried again")]
    public async Task AFailingLaunchIsNotRetried()
    {
        var reopen = Reopen();
        reopen.Save([@"D:\p\A"], "1.0", T0);
        _app.LaunchFails = true;
        Assert.Empty(await reopen.ReopenAsync(T0.AddMinutes(2), "1.1", () => [], _app));
        Assert.Empty(reopen.ToReopen(T0.AddMinutes(2), "1.1"));
    }

    [Fact(DisplayName = "idle tick does no process query; marked but already quit: reopened once, no reopen loop; a new update reopens again")]
    public async Task TheTimerStep()
    {
        var reopen = Reopen();
        var clean = Profile("clean", "{\"locale\":\"en\"}");
        var marked = Profile("pb", "{\"locale\":\"en\"}");
        int queries = 0, versions = 0;
        Task<List<string>> Tick(DateTime now, string version) => reopen.TickAsync(now, [clean, marked], () => { versions++; return version; },
            () => { queries++; return []; }, _app, throttle: false);

        for (var i = 0; i < 5; i++) await Tick(T0.AddMinutes(i), "1.0");
        Assert.Equal((0, 0), (queries, versions));
        Assert.False(File.Exists(reopen.FilePath));

        Profile("pb", "{\"updaterReopenTask\":{\"name\":\"x\",\"from\":\"1.0\"}}");
        for (var i = 0; i < 4; i++) await Tick(T0.AddSeconds(40 * i), "1.1");
        Assert.Equal([marked], _app.Launched);
        Assert.Equal(1, queries);

        // the marker goes away (the profile started): the pair is forgotten and the file disappears
        Profile("pb", "{\"locale\":\"en\"}");
        await Tick(T0.AddMinutes(5), "1.1");
        Assert.False(File.Exists(reopen.FilePath));

        // before the update is installed (current = from): saved, not reopened yet
        Profile("pb", "{\"updaterReopenTask\":{\"name\":\"z\",\"from\":\"2.0\"}}");
        await Tick(T0.AddMinutes(6), "2.0");
        Assert.True(File.Exists(reopen.FilePath));
        Assert.Single(_app.Launched);
        await Tick(T0.AddMinutes(7), "2.1");
        Assert.Equal(2, _app.Launched.Count);
    }

    [Fact(DisplayName = "tick: within 30 seconds of the last one it does nothing")]
    public async Task TheTickIsThrottled()
    {
        var reopen = Reopen();
        var marked = Profile("pb", "{\"updaterReopenTask\":{\"from\":\"1.0\"}}");
        await reopen.TickAsync(T0, [], () => "9.0", () => [], _app);
        await reopen.TickAsync(T0.AddSeconds(5), [marked], () => "9.0", () => [], _app);
        Assert.False(File.Exists(reopen.FilePath));
        await reopen.TickAsync(T0.AddSeconds(31), [marked], () => "9.0", () => [], _app);
        Assert.Equal([marked], _app.Launched);
    }

    [Fact(DisplayName = "the file reads the same under vi-VN")]
    public async Task UnderVietnameseCulture()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("vi-VN");
        try
        {
            var reopen = Reopen();
            reopen.Save([@"D:\Đề án\A"], "1.5", T0);
            Assert.Contains("Đề án", File.ReadAllText(reopen.FilePath));
            Assert.Equal([@"D:\Đề án\A"], await reopen.ReopenAsync(T0.AddMinutes(1), "1.6", () => [], _app));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }
}
