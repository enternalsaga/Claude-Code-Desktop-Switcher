using System.Collections.Concurrent;
using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>The Codex, Antigravity and MCP methods over temp folders and fakes: no real app, CLI or config is touched.</summary>
[Collection("agy-login")] // the add-account mutex is one for the whole session
public sealed class HarnessEndpointsTests : IDisposable
{
    private readonly CodexFixture f = new();
    private readonly BlockingCollection<JsonElement> posted = [];
    private readonly Dispatcher calls;
    private readonly List<string> ran = [];
    private readonly HashSet<string> registered = [];
    private bool oldRunning;

    public HarnessEndpointsTests()
    {
        f.Install();
        calls = new Dispatcher(new WriteGate(() => oldRunning), json => posted.Add(JsonDocument.Parse(json).RootElement.Clone()));
        CodexEndpoints.Register(calls, () => new CodexServices(
            f.Profiles, f.App, new ProfileGuard(f.Map), () => new SafeWriter(f.At("switcher")), (_, _) => true,
            new LauncherCommand(f.At("ClaudeSwitcher.ps1"), @"C:\Windows", Headless: true), [f.At("desktop"), f.At("start menu")]));
        McpEndpoints.Register(calls, () => new McpServices(
            Run, f.At("server.mjs"), "node", () => f.Profiles.Get(), f.At(@"agy\mcp_config.json"), () => true));
    }

    public void Dispose() => f.Dispose();

    // claude and codex answer `mcp get` from what was added to them
    private McpRunResult Run(string exe, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment = null)
    {
        if (arguments[0] == "--version") return new(0, "v22.20.0", "");
        ran.Add($"{exe} {arguments[1]}");
        if (arguments[1] == "get") return registered.Contains(exe) ? new(0, "node " + f.At("server.mjs"), "") : new(1, "", "not found");
        if (arguments[1] is "add" or "add-json") registered.Add(exe);
        else registered.Remove(exe);
        return new(0, "", "");
    }

    private async Task<JsonElement> Send(string method, object parameters) => JsonDocument.Parse((await calls.DispatchAsync(
        JsonSerializer.Serialize(new { id = 1, method, @params = parameters })))!).RootElement;

    private JsonElement Done()
    {
        while (posted.TryTake(out var message, TimeSpan.FromSeconds(10)))
            if (message.GetProperty("event").GetString() == "job.done") return message.GetProperty("data").GetProperty("result");
        throw new TimeoutException("no job.done");
    }

    private static JsonElement Row(JsonElement result, string key) =>
        result.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("key").GetString() == key);

    [Fact]
    public async Task McpRegistersOnlyThePickedRowsAndTheGateRefusesIt()
    {
        await Send("mcp.rows", new { });
        var rows = Done();
        Assert.Equal("missing", Row(rows, "claude").GetProperty("state").GetString());
        Assert.True(Row(rows, "codex:Default").GetProperty("canRegister").GetBoolean());
        Assert.All(ran, c => Assert.EndsWith("get", c));

        await Send("mcp.apply", new { action = "register", keys = new[] { "claude", "antigravity" } });
        rows = Done();
        Assert.Equal("registered", Row(rows, "claude").GetProperty("state").GetString());
        Assert.Equal("registered", Row(rows, "antigravity").GetProperty("state").GetString());
        Assert.Equal("missing", Row(rows, "codex:Default").GetProperty("state").GetString());
        Assert.Contains("restart", Row(rows, "antigravity").GetProperty("reason").GetString());
        Assert.DoesNotContain("codex add", ran);

        oldRunning = true;
        ran.Clear();
        Assert.False((await Send("mcp.apply", new { action = "remove", keys = new[] { "claude" } })).GetProperty("ok").GetBoolean());
        Assert.Empty(ran);
    }

    [Fact]
    public async Task CodexListsItsProfilesAndLaunchAndRepairAreGated()
    {
        Directory.CreateDirectory(f.At(".codex"));
        File.WriteAllText(f.At(@".codex\config.toml"), "model_provider = \"local\"");
        var listed = (await Send("codex.profiles", new { })).GetProperty("result").GetProperty("profiles");
        Assert.Equal("API key", listed[0].GetProperty("account").GetString());
        Assert.Equal("Default", listed[0].GetProperty("id").GetString());
        Assert.False(listed[0].GetProperty("running").GetBoolean());
        Assert.Equal("codex", listed[0].GetProperty("quota").GetProperty("harness").GetString());

        oldRunning = true;
        Assert.False((await Send("codex.launch", new { profileId = "Default" })).GetProperty("ok").GetBoolean());
        Assert.False((await Send("codexMissing.repair", new { profileId = "Default", paths = Array.Empty<string>() })).GetProperty("ok").GetBoolean());
        Assert.Empty(f.Started);

        oldRunning = false;
        await Send("codex.launch", new { profileId = "Default" });
        Assert.Single(f.Started);
        Assert.False((await Send("codex.launch", new { profileId = "nobody" })).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task CodexAddAccountKeepsOnlyASignedInProfile()
    {
        oldRunning = true;
        Assert.False((await Send("codex.addAccount", new { name = "work" })).GetProperty("ok").GetBoolean());
        Assert.Empty(f.Started);

        oldRunning = false;
        var cancelled = (await Send("codex.addAccount", new { name = "work" })).GetProperty("result");
        Assert.Equal("cancelled", cancelled.GetProperty("status").GetString());
        Assert.DoesNotContain(f.Profiles.Get(), p => p.Id == "work");

        f.SignsIn = true;
        var added = (await Send("codex.addAccount", new { name = "work" })).GetProperty("result");
        Assert.Equal("started", added.GetProperty("status").GetString());
        Assert.Contains(f.Profiles.Get(), p => p.Id == "work");

        var again = (await Send("codex.addAccount", new { name = "work" })).GetProperty("result");
        Assert.Equal("failed", again.GetProperty("status").GetString());
        Assert.Contains("already exists", again.GetProperty("reason").GetString());
    }

    private async Task<JsonElement> Rename(string profileId, string name) =>
        (await Send("codex.rename", new { profileId, name })).GetProperty("result");

    private string Name(string id) => f.Profiles.Get().Single(p => p.Id == id).Name;

    [Fact]
    public async Task CodexRenameChangesOnlyTheLabel()
    {
        f.Profiles.Create("work");

        Assert.Equal("done", (await Rename("work", "Office")).GetProperty("status").GetString());
        Assert.Equal("Office", Name("work"));
        Assert.True(Directory.Exists(Path.Combine(f.Profiles.Root, "work")));

        // Default has no folder to rename, and a name equal to the id is no label at all
        Assert.Equal("done", (await Rename("Default", "Home")).GetProperty("status").GetString());
        Assert.Equal("Home", Name("Default"));
        Assert.Equal("done", (await Rename("work", "work")).GetProperty("status").GetString());
        Assert.False(f.Profiles.Labels().ContainsKey("work"));
    }

    [Theory]
    [InlineData("Home", "already exists")]
    [InlineData("default", "already exists")]
    [InlineData("a/b", "cannot contain")]
    [InlineData("", "cannot be empty")]
    public async Task CodexRenameAnswersWhyANameIsRefused(string name, string why)
    {
        f.Profiles.Create("work");
        f.Profiles.SetLabel("Default", "Home");

        var refused = await Rename("work", name);

        Assert.Equal("refused", refused.GetProperty("status").GetString());
        Assert.Contains(why, refused.GetProperty("reason").GetString());
        Assert.Equal("work", Name("work"));
    }

    [Fact]
    public async Task CodexRenameIsGatedAndNeedsAKnownProfile()
    {
        oldRunning = true;
        Assert.False((await Send("codex.rename", new { profileId = "Default", name = "Home" })).GetProperty("ok").GetBoolean());
        Assert.Empty(f.Profiles.Labels());

        oldRunning = false;
        Assert.False((await Send("codex.rename", new { profileId = "nobody", name = "Home" })).GetProperty("ok").GetBoolean());
        Assert.Empty(f.Profiles.Labels());
    }

    [Fact]
    public async Task ACommandLineLaunchStartsTheOtherApps()
    {
        var exe = f.Temp.Write(@"programs\Antigravity\Antigravity.exe", "");
        var opened = new List<string>();
        var launches = new CommandLaunch(() => throw new InvalidOperationException("no Claude here"),
            () => new CodexServices(f.Profiles, f.App, new ProfileGuard(f.Map), () => new SafeWriter(f.At("switcher")), (_, _) => true,
                new LauncherCommand("s.ps1", @"C:\Windows", Headless: true), []),
            () =>
            {
                var agy = new AgyProfiles(f.At("programs"), f.At("user"), _ => null, _ => "1.0");
                var guard = new ProfileGuard(f.Map);
                return new AgyServices(agy, new AgyApp(agy, new Opened(opened), guard, f.LoginLock), guard,
                    new LauncherCommand("s.ps1", @"C:\Windows", Headless: true), [], new AgyUsage(() => null, AgyUsage.Run, f.At("agy-quota")));
            });

        await launches.RunAsync("codex:default", stay: true);
        await launches.RunAsync("antigravity:app", stay: true);
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() => launches.RunAsync("codex:nobody", stay: true));

        Assert.Single(f.Started);
        Assert.Equal([exe], opened);
        Assert.StartsWith("There is no Codex profile called 'nobody'.", unknown.Message);
    }

    private AgyServices Antigravity(List<string> opened)
    {
        var guard = new ProfileGuard(f.Map);
        var profiles = new AgyProfiles(f.At("programs"), f.At("user"), new SettingsStore(f.At("agy-settings.json")),
            exe => f.Map.AntigravityProfiles(exe, fresh: true), _ => "1.0");
        return new(profiles, new AgyApp(profiles, new Opened(opened), guard, f.LoginLock), guard,
            new LauncherCommand(f.At("ClaudeSwitcher.ps1"), @"C:\Windows", Headless: true), [f.At("desktop")], new AgyUsage(() => null, AgyUsage.Run, f.At("agy-quota")));
    }

    [Fact]
    public async Task AntigravityWritesAreGatedAndEachRowSaysWhatItCanDo()
    {
        f.Temp.Write(@"programs\Antigravity\Antigravity.exe", "");
        f.Temp.Write(@"programs\Antigravity IDE\Antigravity IDE.exe", "");
        f.Temp.Write(@"programs\Antigravity\resources\bin\language_server.exe", "AGY_CLI_FORCE_FILE_TOKEN_STORAGE");
        Directory.CreateDirectory(f.At("user"));
        var opened = new List<string>();
        AntigravityEndpoints.Register(calls, () => Antigravity(opened));
        async Task<string?> Status(string method, object parameters) =>
            (await Send(method, parameters)).GetProperty("result").GetProperty("status").GetString();

        oldRunning = true;
        foreach (var (method, parameters) in new (string, object)[]
        {
            ("agy.addAccount", new { name = "Work" }), ("agy.rename", new { profileId = "app", name = "Home" }),
            ("agy.remove", new { profileId = "app" }), ("agy.shortcuts", new { profileId = "app" }),
        })
            Assert.False((await Send(method, parameters)).GetProperty("ok").GetBoolean());
        Assert.Empty(opened);
        Assert.False(Directory.Exists(f.At(@"user\.agy-profiles")));

        oldRunning = false;
        Assert.Equal("started", await Status("agy.addAccount", new { name = " Work " }));
        Assert.Equal("failed", await Status("agy.addAccount", new { name = "Work" }));
        var rows = (await Send("agy.profiles", new { })).GetProperty("result").GetProperty("profiles").EnumerateArray()
            .Select(r => (r.GetProperty("id").GetString(), r.GetProperty("isOriginal").GetBoolean(),
                r.GetProperty("can").GetProperty("rename").GetBoolean(), r.GetProperty("can").GetProperty("shortcuts").GetBoolean(),
                r.GetProperty("can").GetProperty("remove").GetBoolean(), r.GetProperty("signedIn").ToString()));
        Assert.Equal([("app", true, true, true, false, ""), ("ide", true, false, false, false, ""), ("Work", false, true, true, true, "False")], rows);

        Assert.Equal("refused", await Status("agy.rename", new { profileId = "ide", name = "Editor" }));
        Assert.Equal("done", await Status("agy.shortcuts", new { profileId = "Work" }));
        Assert.True(File.Exists(f.At(@"desktop\Antigravity - Work.lnk")));
        Assert.Equal("failed", await Status("agy.remove", new { profileId = "app" }));
        Assert.Equal("done", await Status("agy.remove", new { profileId = "Work" }));
        Assert.False(Directory.Exists(f.At(@"user\.agy-profiles\Work")));
        Assert.False(File.Exists(f.At(@"desktop\Antigravity - Work.lnk")));
    }

    [Fact]
    public async Task TheAgyCliRowOffersNothingAndAloneLeavesAntigravityOutOfTheTray()
    {
        Directory.CreateDirectory(f.At(@"user\.gemini\antigravity-cli"));
        AntigravityEndpoints.Register(calls, () => Antigravity([]));

        var result = (await Send("agy.profiles", new { })).GetProperty("result");

        var row = Assert.Single(result.GetProperty("profiles").EnumerateArray());
        Assert.Equal(("cli", "Antigravity CLI"), (row.GetProperty("id").GetString(), row.GetProperty("name").GetString()));
        Assert.All(["rename", "shortcuts", "remove", "launch"], can => Assert.False(row.GetProperty("can").GetProperty(can).GetBoolean()));
        Assert.False(result.GetProperty("installed").GetBoolean());
    }

    [Fact]
    public async Task AntigravityQuotaIsAskedOnRefreshAndThenReadFromWhatWasKept()
    {
        f.Temp.Write(@"programs\Antigravity\Antigravity.exe", "");
        var runs = 0;
        AgyServices Services() => Antigravity([]) with
        {
            Usage = new AgyUsage(() => "agy.exe", (_, _) =>
            {
                runs++;
                return new(0, AgyUsageTests.Answer);
            }, f.At("agy-quota")),
        };
        AntigravityEndpoints.Register(calls, Services);
        QuotaEndpoints.Register(calls, antigravity: Services);
        async Task<JsonElement> Result(string method, object parameters) => (await Send(method, parameters)).GetProperty("result");

        var before = (await Result("agy.profiles", new { })).GetProperty("profiles")[0].GetProperty("quota");
        Assert.Equal("no reading yet", before.GetProperty("note").GetString());
        Assert.Equal(0, (await Result("agy.quota", new { profileId = "app" })).GetProperty("groups").GetArrayLength());
        Assert.Equal(0, runs);

        var quota = (await Result("quota.refresh", new { profileKey = "agy|app" })).GetProperty("quota");
        Assert.Equal(25, quota.GetProperty("sevenDay").GetProperty("usedPercent").GetDouble());
        Assert.Equal(2, (await Result("agy.quota", new { profileId = "app" })).GetProperty("groups").GetArrayLength());
        Assert.Equal(1, runs);
    }

    private sealed class Opened(List<string> exes) : IAgySystem
    {
        public void Start(string exe, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?> env, bool shell) => exes.Add(exe);
        public bool ShowWindow(int pid) => false;
    }

    [Fact]
    public async Task CodexShortcutsGoToTheGivenFoldersAndTheGateRefusesThem()
    {
        f.SignsIn = true;
        await Send("codex.addAccount", new { name = "work" });

        oldRunning = true;
        Assert.False((await Send("codex.shortcuts", new { profileId = "work" })).GetProperty("ok").GetBoolean());
        Assert.False(Directory.Exists(f.At("desktop")));

        oldRunning = false;
        var done = (await Send("codex.shortcuts", new { profileId = "work" })).GetProperty("result");
        Assert.Equal("done", done.GetProperty("status").GetString());
        Assert.True(File.Exists(f.At(@"desktop\Codex - work.lnk")));
        Assert.True(File.Exists(f.At(@"start menu\Codex - work.lnk")));
    }
}
