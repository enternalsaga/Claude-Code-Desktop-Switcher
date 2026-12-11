using Switcher;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Start and add account with a recording system: no Antigravity is started and no window shown.</summary>
[Collection("agy-login")] // the add-account mutex is one for the whole session
public sealed class AntigravityAppTests : IDisposable
{
    private sealed record Started(string Exe, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string?> Env, bool Shell);

    private sealed class Recording : IAgySystem
    {
        public List<Started> Starts { get; } = [];
        public List<int> Shown { get; } = [];
        public bool Fails { get; set; }

        public void Start(string exe, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?> env, bool shell)
        {
            if (Fails) throw new System.ComponentModel.Win32Exception("cannot start");
            Starts.Add(new(exe, args, env, shell));
        }

        public bool ShowWindow(int pid)
        {
            Shown.Add(pid);
            return true;
        }
    }

    private readonly AntigravityFixture fx = new();
    private readonly Recording system = new();
    private readonly AgyProfiles profiles;
    private readonly AgyApp app;

    public AntigravityAppTests()
    {
        profiles = new AgyProfiles(fx.At("Programs"), fx.At("user"), new SettingsStore(fx.At("settings.json")),
            exe => fx.Map.AntigravityProfiles(exe, fresh: true), _ => "1.2.3");
        app = new AgyApp(profiles, system, fx.Guard);
        fx.Temp.Write(@"Programs\Antigravity\Antigravity.exe", "");
        fx.Temp.Write(@"Programs\Antigravity\resources\bin\language_server.exe", "AGY_CLI_FORCE_FILE_TOKEN_STORAGE");
        Directory.CreateDirectory(fx.At("user"));
    }

    public void Dispose() => fx.Dispose();

    private void Run(int id, string? userDataDir) => fx.Processes.Add(new(id, 1,
        userDataDir is null ? "Antigravity.exe" : $"Antigravity.exe \"--user-data-dir={userDataDir}\"", fx.AppExe));

    private static void IsIsolatedStart(Started start, AgyProfile profile)
    {
        Assert.False(start.Shell);
        Assert.Equal([$"--user-data-dir={profile.UserDataDir}"], start.Args);
        Assert.Equal(profile.IsolatedHome, start.Env["USERPROFILE"]);
        Assert.Equal(profile.IsolatedHome, start.Env["HOME"]);
        Assert.Equal("1", start.Env["AGY_CLI_FORCE_FILE_TOKEN_STORAGE"]);
        Assert.Equal(["ANTIGRAVITY_APP_DATA_DIR", "ANTIGRAVITY_GEMINI_DIR", "JETSKI_OAUTH_TOKEN"],
            start.Env.Where(v => v.Value is null).Select(v => v.Key).Order());
        Assert.Equal(6, start.Env.Count);
    }

    [Fact]
    public void ARemovedVariableDoesNotReachTheChild()
    {
        var info = WindowsAgySystem.Info("a.exe", ["--x=1 2"], new Dictionary<string, string?> { ["PATH"] = null, ["HOME"] = "h" }, shell: false);

        Assert.False(info.Environment.ContainsKey("PATH"));
        Assert.Equal("h", info.Environment["HOME"]);
        Assert.Equal(["--x=1 2"], info.ArgumentList);
        Assert.False(info.UseShellExecute);
    }

    [Fact]
    public void TheDefaultIsStartedThroughTheShellAsBefore()
    {
        Assert.Equal("started", app.Start(profiles.Resolve("app")!));
        var start = Assert.Single(system.Starts);
        Assert.True(start.Shell);
        Assert.Empty(start.Args);
        Assert.Empty(start.Env);

        Run(5, null);
        Assert.Equal("focused", app.Start(profiles.Resolve("app")!));
        Assert.Equal([5], system.Shown);
        Assert.Single(system.Starts);
    }

    [Fact]
    public void AnIsolatedProfileIsStartedApartAndFocusedByItsOwnProcess()
    {
        var work = profiles.Create("Work");
        Run(5, null);

        Assert.Equal("started", app.Start(work));
        IsIsolatedStart(Assert.Single(system.Starts), work);
        Assert.Empty(system.Shown);

        Run(9, work.UserDataDir);
        Assert.Equal("focused", app.Start(work));
        Assert.Equal([9], system.Shown);
        Assert.Single(system.Starts);
    }

    [Fact]
    public void AnIsolatedStartIsRefusedWhenItCannotBeSureOfTheProfile()
    {
        var work = profiles.Create("Work");
        fx.Processes.Add(new(7, 1, null, fx.AppExe));
        Assert.Throws<AgyException>(() => app.Start(work));

        fx.Processes.Clear();
        fx.Temp.Write(@"Programs\Antigravity\resources\bin\language_server.exe", "old");
        Assert.Throws<AgyException>(() => app.Start(work));
        Assert.Empty(system.Starts);
    }

    [Fact]
    public void AddAccountCreatesAndOpensTheProfileForItsSignIn()
    {
        Assert.Equal("started", app.AddAccount("Work"));

        var work = profiles.Resolve("Work")!;
        IsIsolatedStart(Assert.Single(system.Starts), work);
        Assert.False(AgyApp.SignedIn(work));
        fx.Temp.Write(@"user\.agy-profiles\Work\home\.gemini\jetski-standalone-oauth-token", "x");
        Assert.True(AgyApp.SignedIn(work));
        Assert.Null(AgyApp.SignedIn(profiles.Resolve("app")!));
        Assert.Throws<AgyException>(() => app.AddAccount("work"));
        Assert.True(Directory.Exists(work.IsolatedHome));
    }

    [Fact]
    public void AnAddThatCannotStartLeavesNoProfileOfItsOwn()
    {
        app.AddAccount("Home");
        system.Fails = true;

        Assert.Throws<System.ComponentModel.Win32Exception>(() => app.AddAccount("Work"));

        Assert.Equal(["Home"], Directory.GetDirectories(profiles.Root).Select(Path.GetFileName));
    }

    // a real second thread: a Windows mutex is re-entrant on the thread that holds it
    [Fact]
    public void AnAddDuringAnotherCreatesNothing()
    {
        using var taken = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var other = new Thread(() =>
        {
            using var mutex = new Mutex(false, @"Local\HarnessSwitcher-AgyLogin");
            mutex.WaitOne();
            taken.Set();
            release.Wait();
            mutex.ReleaseMutex();
        });
        other.Start();
        taken.Wait();
        try
        {
            Assert.Equal("busy", app.AddAccount("Work"));
            Assert.False(Directory.Exists(profiles.Root));
            Assert.Empty(system.Starts);
        }
        finally
        {
            release.Set();
            other.Join();
        }
    }

    [Fact]
    public void RemoveWithAHeldFileDeletesNothing()
    {
        app.AddAccount("Work");
        var work = profiles.Resolve("Work")!;
        var first = fx.Temp.Write(@"user\.agy-profiles\Work\home\a.txt", "a");
        var held = fx.Temp.Write(@"user\.agy-profiles\Work\home\browser\z.sqlite", "z");

        using (new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            var refused = Assert.Throws<AgyException>(() => profiles.Remove(work, fx.Guard));
            Assert.Equal("Some files of 'Work' are in use. Close the browser window that opened for its sign-in " +
                "(it keeps running after Antigravity closes), then try again.", refused.Message);
            Assert.True(File.Exists(first));
        }

        profiles.Remove(work, fx.Guard);
        Assert.False(Directory.Exists(Path.Combine(profiles.Root, "Work")));
    }

    [Fact]
    public void ShortcutsRunTheLauncherForAnIsolatedProfileOnly()
    {
        var launcher = new LauncherCommand("s.ps1", @"C:\Windows", Headless: true);
        app.AddAccount("Work");

        var path = app.Shortcut(profiles.Resolve("Work")!, fx.At("links"), launcher);

        Assert.Equal(fx.At(@"links\Antigravity - Work.lnk"), path);
        Assert.Contains("antigravity:Work", ShellLinks.Read(path).Arguments);
        var own = app.Shortcut(profiles.Resolve("app")!, fx.At("links"), launcher);
        Assert.Equal(fx.AppExe, ShellLinks.Read(own).Target, ignoreCase: true);
        fx.Temp.Write(@"Programs\Antigravity IDE\Antigravity IDE.exe", "");
        Assert.Throws<AgyException>(() => app.Shortcut(profiles.Resolve("ide")!, fx.At("links"), launcher));
    }

    [Fact]
    public void AShortcutThatIsNotOursIsLeftAsItIs()
    {
        var launcher = new LauncherCommand("s.ps1", @"C:\Windows", Headless: true);
        app.AddAccount("Work");
        var installer = fx.Temp.Write(@"links\Antigravity.lnk", "installer's own");
        var taken = fx.At(@"links\Antigravity - Work.lnk");
        ShellLinks.Save(taken, new(fx.AppExe, "--mine", $"{fx.AppExe},0", "mine", fx.At("user")));
        var bytes = File.ReadAllBytes(taken);

        var own = app.Shortcut(profiles.Resolve("app")!, fx.At("links"), launcher);
        var refused = Assert.Throws<AgyException>(() => app.Shortcut(profiles.Resolve("Work")!, fx.At("links"), launcher));
        AgyApp.RemoveShortcut(profiles.Resolve("Work")!, fx.At("links"));

        Assert.Equal(fx.At(@"links\Antigravity - Antigravity.lnk"), own);
        Assert.Equal("installer's own", File.ReadAllText(installer));
        Assert.Equal("A shortcut named 'Antigravity - Work' already exists.", refused.Message);
        Assert.Equal(bytes, File.ReadAllBytes(taken));
        // ours is written again over itself
        Assert.Equal(own, app.Shortcut(profiles.Resolve("app")!, fx.At("links"), launcher));
    }

    // F03: a handoff or a command line must not open an isolated profile as the Default
    [Fact]
    public async Task ACommandLineAndAHandoffLaunchUseTheIsolatedStart()
    {
        app.AddAccount("Work");
        var work = profiles.Resolve("Work")!;
        system.Starts.Clear();
        var services = new AgyServices(profiles, app, fx.Guard, new LauncherCommand("s.ps1", @"C:\Windows", Headless: true), [],
            new AgyUsage(() => null, AgyUsage.Run, fx.At("agy-quota")));

        await new CommandLaunch(() => throw new InvalidOperationException(), () => throw new InvalidOperationException(), () => services)
            .RunAsync("antigravity:Work", stay: true);

        IsIsolatedStart(Assert.Single(system.Starts), work);
    }
}
