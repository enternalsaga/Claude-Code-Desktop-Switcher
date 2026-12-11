using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>
/// The profile and settings writes over the bridge, in a temp switcher home with temp profile folders. The registry, Claude and
/// the Windows folders are doubles.
/// </summary>
public sealed class ProfileWriteEndpointsTests : IDisposable
{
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
        public List<ProcessInfo> List = [];
        public IReadOnlyList<ProcessInfo> Find(string? exeName) => List;
    }

    private sealed class NoStoreApp : IClaudeSystem
    {
        public ClaudePackage? Package() => null;
        public IEnumerable<string> UninstallLocations() => [];
    }

    private sealed class Host : IRouteHost
    {
        public IReadOnlyList<RouteProfile> Profiles() => [];
        public int FrontmostPid(IReadOnlyList<int> processIds) => 0;
        public Task OpenAsync(string link, RouteProfile? target, CancellationToken ct = default) => Task.CompletedTask;
    }

    private readonly TempFolder tmp = new();
    private readonly Shell shell = new();
    private readonly Processes processes = new();
    private readonly SignInTests.MemoryRegistry registry = new();
    private readonly List<string> shortcuts = [];
    private readonly List<bool> startup = [];
    private readonly ProfileWriteServices services;
    private readonly SettingsStore settings;
    private readonly string local, exe, work;
    private int restamped;
    private bool oldSwitcher;

    public ProfileWriteEndpointsTests()
    {
        local = Path.Combine(tmp.Path, "Local");
        var home = Path.Combine(local, @"ClaudeProfiles\.switcher");
        exe = tmp.Write(@"Local\AnthropicClaude\Claude.exe", "");
        work = Directory.CreateDirectory(Path.Combine(local, "ClaudeProfile-Work")).FullName;
        settings = new SettingsStore(Path.Combine(local, @"ClaudeProfiles\settings.json"));
        var detection = new InstallDetection(new NoStoreApp(),
            new InstallFolders(local, Path.Combine(tmp.Path, "Roaming"), Path.Combine(tmp.Path, "Programs"), null));
        var paths = new ProfilePaths(local, Path.Combine(tmp.Path, "Roaming", "Claude"), msix: false);
        var quit = new GracefulQuit(processes, (_, _) => 0, _ => { });
        var launcher = new ProfileLauncher(detection, settings, local, shell, processes, quit, Path.Combine(tmp.Path, "log.txt"), null, TimeSpan.Zero);
        IReadOnlyList<ProfileListItem> List() => new ProfilesList(paths, settings, () => new Dictionary<string, int>()).Get(skipStatus: true);
        var run = new ProfileRunServices(launcher, quit, processes, () => detection.Resolve(settings, allowCache: false), settings,
            new UpdateReopen(home, paths.DefaultProfilePath), (_, _) => { }, List, _ => { });
        var registration = new RouterRegistration(registry, RouterKeys.Windows, home, "\"x.exe\" -HandleLink \"%1\"", () => null);
        var router = new SignInRouter(settings, paths, registration, new PendingSignIn(home), new RouterLog(home), new Host());
        services = new ProfileWriteServices(run,
            () => new ProfileWrites(paths, settings, new SafeWriter(home), new ProfileGuard(new RunningMap(processes)),
                new Regex(Regex.Escape(Path.GetDirectoryName(exe)!), RegexOptions.IgnoreCase), home),
            router, () => false, p => shortcuts.Add(p.Id), startup.Add, Path.Combine(tmp.Path, "start.lnk"), () => restamped++, () => { });
    }

    public void Dispose() => tmp.Dispose();

    private async Task<JsonElement> Call(string method, JsonObject? parameters = null)
    {
        var calls = new Dispatcher(new WriteGate(() => oldSwitcher), _ => { });
        ProfileWriteEndpoints.Register(calls, () => services);
        var request = new JsonObject { ["id"] = 1, ["method"] = method, ["params"] = parameters ?? [] };
        return JsonDocument.Parse((await calls.DispatchAsync(request.ToJsonString()))!).RootElement.Clone();
    }

    private async Task<JsonElement> Result(string method, JsonObject? parameters = null)
    {
        var answer = await Call(method, parameters);
        Assert.True(answer.GetProperty("ok").GetBoolean(), answer.ToString());
        return answer.GetProperty("result");
    }

    private static string? Text(JsonElement result, string name) =>
        result.GetProperty(name).ValueKind == JsonValueKind.Null ? null : result.GetProperty(name).ToString();

    private List<string> Names() => services.Run.List().Select(p => p.Name).ToList();

    [Theory]
    [InlineData("profile.add")]
    [InlineData("profile.rename")]
    [InlineData("profile.delete")]
    [InlineData("profile.shortcuts")]
    [InlineData("settings.set")]
    [InlineData("routing.set")]
    public async Task EveryWriteIsRefusedWhileTheOldSwitcherRuns(string method)
    {
        oldSwitcher = true;
        var parameters = method switch
        {
            "profile.rename" => new JsonObject { ["profileId"] = "Work", ["name"] = "x" },
            "profile.delete" or "profile.shortcuts" => new JsonObject { ["profileId"] = "Work" },
            "routing.set" => new JsonObject { ["on"] = true },
            _ => [],
        };

        var answer = await Call(method, parameters);

        Assert.Equal("old-switcher-running", answer.GetProperty("error").GetProperty("code").GetString());
        Assert.True(Directory.Exists(work));
        Assert.Empty(registry.Keys);
        Assert.False(File.Exists(settings.Path));
    }

    [Fact]
    public async Task AddingAsksAboutSignInsOnceAndThenMakesAndStartsTheAccount()
    {
        var ask = await Result("profile.add");
        Assert.Equal("ask-routing", Text(ask, "status"));
        Assert.DoesNotContain("Account 2", Names());
        Assert.Empty(registry.Keys);

        var added = await Result("profile.add", new() { ["sendSignIns"] = true });
        Assert.Equal(("added", "Account 2"), (Text(added, "status"), Text(added, "name")));
        // the registry double has no Default-apps choice and the command is registered, so no pick is needed
        Assert.False(added.GetProperty("pickNeeded").GetBoolean());
        Assert.True(services.Router.IsOn());
        Assert.NotEmpty(registry.Keys);
        Assert.Contains("Account 2", shell.Started.Single());

        var second = await Result("profile.add");
        Assert.Equal(("added", "Account 3"), (Text(second, "status"), Text(second, "name")));
    }

    [Fact]
    public async Task NoToTheQuestionIsRememberedAndNothingIsRegistered()
    {
        await Result("profile.add", new() { ["sendSignIns"] = false });

        Assert.False(services.Router.IsOn());
        Assert.NotNull(settings.Get("SignInRouting"));
        Assert.Empty(registry.Keys);
    }

    [Fact]
    public async Task ALaunchWithRoutingOnExpectsTheSignInOfASignedOutProfile()
    {
        var home = Path.Combine(local, @"ClaudeProfiles\.switcher");
        var paths = new ProfilePaths(local, Path.Combine(tmp.Path, "Roaming", "Claude"), msix: false);

        _ = ProfileMachine.BeforeLaunch(services.Router, paths, "Work");
        Assert.Null(new PendingSignIn(home).Get());
        Assert.Empty(registry.Keys);

        await Result("routing.set", new() { ["on"] = true });
        _ = ProfileMachine.BeforeLaunch(services.Router, paths, "Work");
        Assert.Equal("Work", new PendingSignIn(home).Get());
    }

    [Fact]
    public async Task RenameChangesTheLabelAndRefusesABadName()
    {
        var bad = await Result("profile.rename", new() { ["profileId"] = "Work", ["name"] = "a/b" });
        Assert.Equal("refused", Text(bad, "status"));
        Assert.StartsWith("Name cannot contain", Text(bad, "reason"));
        Assert.Equal(0, restamped);

        var done = await Result("profile.rename", new() { ["profileId"] = "Work", ["name"] = "Office" });
        Assert.Equal("done", Text(done, "status"));
        Assert.Contains("Office", Names());
        Assert.True(Directory.Exists(work));
        Assert.Equal(1, restamped);
    }

    [Fact]
    public async Task ARunningProfileIsNotDeletedUntilItIsClosed()
    {
        processes.List = [new(NoSuchPid, 1, $"\"{exe}\" --user-data-dir=\"{work}\"", exe)];
        var refused = await Result("profile.delete", new() { ["profileId"] = "Work" });
        Assert.Equal("running", Text(refused, "status"));
        Assert.True(Directory.Exists(work));

        processes.List = [];
        var done = await Result("profile.delete", new() { ["profileId"] = "Work" });
        Assert.Equal("done", Text(done, "status"));
        Assert.False(Directory.Exists(work));

        var original = await Result("profile.delete", new() { ["profileId"] = "Default" });
        Assert.Equal("failed", Text(original, "status"));
    }

    [Fact]
    public async Task SettingsShortcutsAndRoutingWriteThroughTheServices()
    {
        await Result("profile.shortcuts", new() { ["profileId"] = "Work" });
        Assert.Equal(["Work"], shortcuts);

        var view = await Result("settings.set", new() { ["keepInTray"] = false, ["startWithWindows"] = true });
        Assert.False(view.GetProperty("on").GetProperty("keepInTray").GetBoolean());
        Assert.Equal([true], startup);

        var on = await Result("routing.set", new() { ["on"] = true });
        Assert.True(on.GetProperty("on").GetBoolean());
        Assert.NotEmpty(registry.Keys);

        var off = await Result("routing.set", new() { ["on"] = false });
        Assert.False(off.GetProperty("on").GetBoolean());
        Assert.NotEmpty(off.GetProperty("done").EnumerateArray());
        Assert.False(services.Router.IsOn());
    }

    [Fact]
    public async Task TheThemeIsKeptAndSystemIsTheDefault()
    {
        Assert.Equal("system", (await Result("settings.set", new() { ["keepInTray"] = true })).GetProperty("theme").GetString());
        var changed = 0;
        void Count() => changed++;
        HostTheme.Changed += Count;
        try
        {
            Assert.Equal("dark", (await Result("settings.set", new() { ["theme"] = "dark" })).GetProperty("theme").GetString());
            Assert.Equal("dark", (await Result("settings.set", new() { ["keepInTray"] = false })).GetProperty("theme").GetString());
            var refused = await Call("settings.set", new() { ["theme"] = "neon" });
            Assert.False(refused.GetProperty("ok").GetBoolean());
            Assert.Equal(1, changed);
        }
        finally { HostTheme.Changed -= Count; }
    }

    [Fact]
    public async Task TheSortOfEachChatTableIsKeptAndOtherSwitchesStay()
    {
        var saved = await Result("settings.set", new() { ["listSort"] = new JsonObject { ["chats"] = "title:asc", ["storage"] = "active:desc" } });
        var sorts = saved.GetProperty("sorts");
        Assert.Equal("title:asc", sorts.GetProperty("chats").GetString());
        Assert.Equal("active:desc", sorts.GetProperty("storage").GetString());
        Assert.Equal(JsonValueKind.Null, sorts.GetProperty("from").ValueKind);
        Assert.Empty(startup);

        // a call about another switch leaves the sorts; a new set of sorts replaces them
        var other = await Result("settings.set", new() { ["keepInTray"] = false });
        Assert.Equal("title:asc", other.GetProperty("sorts").GetProperty("chats").GetString());
        var cleared = await Result("settings.set", new() { ["listSort"] = new JsonObject { ["from"] = "title:desc" } });
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("sorts").GetProperty("chats").ValueKind);
        Assert.Equal("title:desc", cleared.GetProperty("sorts").GetProperty("from").GetString());
        Assert.False(cleared.GetProperty("on").GetProperty("keepInTray").GetBoolean());

        var drive = await Result("settings.set", new() { ["listSort"] = new JsonObject { ["drive"] = "drive:desc" } });
        Assert.Equal("drive:desc", drive.GetProperty("sorts").GetProperty("drive").GetString());
    }
}
