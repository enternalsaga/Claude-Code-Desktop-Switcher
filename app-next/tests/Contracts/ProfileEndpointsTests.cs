using System.Text.Json;
using System.Text.Json.Nodes;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>The run actions over the bridge. Windows is a double: no app is started, asked to quit or killed.</summary>
public sealed class ProfileEndpointsTests : IDisposable
{
    // above any PID Windows gives out, so the graceful quit finds no process to touch
    private const int NoSuchPid = 2_000_000_000;

    private sealed class Shell : IClaudeShell
    {
        public readonly List<string> Started = [];
        public int Start(string exe, string argLine, IReadOnlyDictionary<string, string> environment)
        {
            Started.Add(argLine);
            return NoSuchPid;
        }
        public int Activate(string appUserModelId, string argLine) => NoSuchPid;
        public void OpenAppsFolder(string appUserModelId) { }
        public bool ShowWindow(int pid) => true;
        public int FrontmostPid(IReadOnlyList<int> processIds) => 0;
    }

    private sealed class Processes : IProcessSource
    {
        public Func<IReadOnlyList<ProcessInfo>> List = () => [];
        public IReadOnlyList<ProcessInfo> Find(string? exeName) => List();
    }

    private sealed class NoStoreApp : IClaudeSystem
    {
        public ClaudePackage? Package() => null;
        public IEnumerable<string> UninstallLocations() => [];
    }

    private readonly TempFolder tmp = new();
    private readonly Shell shell = new();
    private readonly Processes processes = new();
    private readonly List<string> started = [], opened = [];
    private readonly List<JsonElement> events = [];
    private readonly ProfileRunServices services;
    private readonly string local, exe, work;
    private bool oldSwitcher;

    public ProfileEndpointsTests()
    {
        local = Path.Combine(tmp.Path, "Local");
        exe = tmp.Write(@"Local\AnthropicClaude\Claude.exe", "");
        work = Directory.CreateDirectory(Path.Combine(local, "ClaudeProfile-Work")).FullName;
        var settings = new SettingsStore(Path.Combine(local, @"ClaudeProfiles\settings.json"));
        var folders = new InstallFolders(local, Path.Combine(tmp.Path, "Roaming"), Path.Combine(tmp.Path, "Programs"), null);
        var detection = new InstallDetection(new NoStoreApp(), folders);
        var quit = new GracefulQuit(processes, (_, _) => 0, _ => { });
        var launcher = new ProfileLauncher(detection, settings, local, shell, processes, quit, Path.Combine(tmp.Path, "log.txt"), null, TimeSpan.Zero);
        var paths = new ProfilePaths(local, Path.Combine(tmp.Path, "Roaming", "Claude"), msix: false);
        services = new ProfileRunServices(launcher, quit, processes, () => detection.Resolve(settings, allowCache: false), settings,
            new UpdateReopen(Path.Combine(tmp.Path, "switcher"), paths.DefaultProfilePath),
            (profile, _) => started.Add(profile.Id),
            () => new ProfilesList(paths, settings, () => new Dictionary<string, int>()).Get(skipStatus: true), opened.Add)
        {
            HasWindow = _ => false,
            Delay = (_, _) => Task.CompletedTask,
        };
    }

    public void Dispose() => tmp.Dispose();

    private Dispatcher Calls()
    {
        var calls = new Dispatcher(new WriteGate(() => oldSwitcher), json => { lock (events) events.Add(JsonDocument.Parse(json).RootElement.Clone()); });
        ProfileEndpoints.Register(calls, () => services);
        return calls;
    }

    private static async Task<JsonElement> Call(Dispatcher calls, string method, string? profileId = "Work")
    {
        var request = new JsonObject { ["id"] = 1, ["method"] = method, ["params"] = profileId is null ? new JsonObject() : new JsonObject { ["profileId"] = profileId } };
        return JsonDocument.Parse((await calls.DispatchAsync(request.ToJsonString()))!).RootElement.Clone();
    }

    private static async Task<JsonElement> Result(Dispatcher calls, string method, string? profileId = "Work")
    {
        var answer = await Call(calls, method, profileId);
        Assert.True(answer.GetProperty("ok").GetBoolean(), answer.ToString());
        return answer.GetProperty("result");
    }

    private ProcessInfo Running(string folder) => new(NoSuchPid, 1, $"\"{exe}\" --user-data-dir=\"{folder}\"", exe);

    [Fact]
    public async Task NothingIsWrittenOrStartedWhileTheOldSwitcherRuns()
    {
        oldSwitcher = true;
        tmp.Write(@"Local\ClaudeProfile-Work\config.json", "{\"updaterReopenTask\":{\"from\":\"0.9\"}}");
        var calls = Calls();

        foreach (var method in new[] { "profile.launch", "profile.quit", "profile.restart", "profile.stopStuck" })
            Assert.Equal("old-switcher-running", (await Call(calls, method)).GetProperty("error").GetProperty("code").GetString());
        var updates = await Result(calls, "profiles.updates", null);

        Assert.Equal(0, updates.GetProperty("reopened").GetArrayLength());
        Assert.Empty(shell.Started);
        Assert.False(File.Exists(Path.Combine(local, @"ClaudeProfiles\settings.json")));
        Assert.False(Directory.Exists(Path.Combine(tmp.Path, "switcher")));
    }

    [Fact]
    public async Task LaunchStartsTheProfileAndWatchesItsWindow()
    {
        var result = await Result(Calls(), "profile.launch");

        Assert.Equal("started", result.GetProperty("status").GetString());
        Assert.Contains(work, Assert.Single(shell.Started));
        Assert.Equal(["Work"], started);
    }

    [Fact]
    public async Task ACommandLineLaunchFindsTheProfileAndWaitsForItsWindowOnlyWhenTheProcessEnds()
    {
        var finished = new List<string>();
        var launches = new CommandLaunch(() => services with { Finish = (p, _) => { finished.Add(p.Id); return Task.CompletedTask; } },
            () => throw new InvalidOperationException("no Codex here"), () => throw new InvalidOperationException("no Antigravity here"));

        await launches.RunAsync("work", stay: true);
        await launches.RunAsync("Work", stay: false);
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() => launches.RunAsync("Wrok", stay: true));

        Assert.Equal(2, shell.Started.Count);
        Assert.Equal(["Work"], finished);
        Assert.Equal(["Work"], started);
        Assert.StartsWith("There is no Claude profile called 'Wrok'.", unknown.Message);
        Assert.Contains("Work", unknown.Message.Split("Profiles: ")[1]);
    }

    [Fact]
    public async Task QuitAndRestartOfAProfileThatIsNotRunningDoNothing()
    {
        var calls = Calls();

        Assert.Equal("not-running", (await Result(calls, "profile.quit")).GetProperty("status").GetString());
        Assert.Equal("not-running", (await Result(calls, "profile.restart")).GetProperty("status").GetString());
        Assert.Empty(shell.Started);
    }

    [Fact]
    public async Task QuitWaitsUntilTheProfileIsGone()
    {
        var asked = 0;
        processes.List = () => asked++ == 0 ? [Running(work)] : [];

        var result = await Result(Calls(), "profile.quit");

        Assert.Equal("quit", result.GetProperty("status").GetString());
    }

    [Fact]
    public async Task StopStuckEndsOnlyThatProfilesProcesses()
    {
        var other = Directory.CreateDirectory(Path.Combine(local, "ClaudeProfile-Other")).FullName;
        processes.List = () => [Running(work), Running(other) with { Id = NoSuchPid + 1 }];

        var result = await Result(Calls(), "profile.stopStuck");

        Assert.Equal((1, 0), (result.GetProperty("stopped").GetInt32(), result.GetProperty("failed").GetInt32()));
    }

    [Fact]
    public async Task TheStuckCheckRunsAsAJob()
    {
        processes.List = () => [Running(work)];

        await Result(Calls(), "profile.stuck");

        var done = await Done();
        Assert.True(done.GetProperty("result").GetProperty("stuck").GetBoolean());
    }

    [Fact]
    public async Task OpenFolderOpensTheProfilesFolderOnly()
    {
        var calls = Calls();

        Assert.Equal("opened", (await Result(calls, "profile.openFolder")).GetProperty("status").GetString());
        Assert.Equal("invalid", (await Call(calls, "profile.openFolder", "nobody")).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal([work], opened);
    }

    [Fact]
    public async Task AClaudeUpdateIsToldOnceAndKeepsTheOtherAppsVersions()
    {
        services.Settings.Set(AppVersions.SettingName, new JsonObject
        {
            ["claude"] = new JsonObject { ["Version"] = "0.9" },
            ["codex"] = new JsonObject { ["Version"] = "7" },
        });
        var calls = Calls();

        var first = await Result(calls, "profiles.updates", null);
        var second = await Result(calls, "profiles.updates", null);

        Assert.Equal(("0.9", "unknown"), (first.GetProperty("from").GetString(), first.GetProperty("to").GetString()));
        Assert.Equal(JsonValueKind.Null, second.GetProperty("from").ValueKind);
        var saved = (JsonObject)services.Settings.Get(AppVersions.SettingName)!;
        Assert.Equal("7", saved["codex"]!["Version"]!.ToString());
        Assert.Equal("unknown", saved["claude"]!["Version"]!.ToString());
    }

    private async Task<JsonElement> Done()
    {
        for (var i = 0; i < 200; i++)
        {
            lock (events)
                if (events.Find(e => e.GetProperty("event").GetString() == "job.done") is { ValueKind: JsonValueKind.Object } e)
                    return e.GetProperty("data");
            await Task.Delay(20);
        }
        throw new TimeoutException("no job.done");
    }
}
