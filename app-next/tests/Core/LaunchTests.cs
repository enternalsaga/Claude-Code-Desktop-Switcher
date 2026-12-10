using System.ComponentModel;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The launch cases of tests\ProfileLaunch.Tests.ps1. Windows is a double: nothing is ever started.</summary>
public sealed class LaunchTests : IDisposable
{
    private sealed class FakeShell : IClaudeShell
    {
        public readonly List<(string Exe, string Line, IReadOnlyDictionary<string, string> Vars)> Started = [];
        public readonly List<(string Aumid, string Line)> Activated = [];
        public readonly List<string> Folders = [], Shown = [];
        public Exception? StartError, ActivateError;
        public bool HasWindow = true;

        public int Start(string exe, string argLine, IReadOnlyDictionary<string, string> environment)
        {
            if (StartError is not null) throw StartError;
            Started.Add((exe, argLine, environment));
            return 4242;
        }

        public int Activate(string appUserModelId, string argLine)
        {
            if (ActivateError is not null) throw ActivateError;
            Activated.Add((appUserModelId, argLine));
            return 77;
        }

        public void OpenAppsFolder(string appUserModelId) => Folders.Add(appUserModelId);
        public bool ShowWindow(int pid) { Shown.Add(pid.ToString()); return HasWindow; }
        public int FrontmostPid(IReadOnlyList<int> processIds) => processIds.Count > 0 ? processIds[0] : 0;
    }

    private sealed class FakeProcesses : IProcessSource
    {
        public List<ProcessInfo> List = [];
        public IReadOnlyList<ProcessInfo> Find(string? exeName) => List;
    }

    private sealed record FakeSystem(ClaudePackage? Found) : IClaudeSystem
    {
        public ClaudePackage? Package() => Found;
        public IEnumerable<string> UninstallLocations() => [];
    }

    private readonly TempFolder tmp = new();
    private readonly FakeShell shell = new();
    private readonly FakeProcesses processes = new();
    private readonly string local;
    private readonly SettingsStore settings;
    private bool store;

    public LaunchTests()
    {
        local = Path.Combine(tmp.Path, "Local");
        settings = new SettingsStore(Path.Combine(local, @"ClaudeProfiles\settings.json"));
    }

    public void Dispose() => tmp.Dispose();

    private string Log => Path.Combine(tmp.Path, "log.txt");
    private string Exe => store ? Path.Combine(tmp.Path, @"pkg\app\Claude.exe") : Path.Combine(local, @"AnthropicClaude\Claude.exe");
    private string Work => Path.Combine(local, "ClaudeProfile-Work");

    private ProfileLauncher Launcher(LaunchHooks? hooks = null, GracefulQuit? quit = null)
    {
        tmp.Write(Path.GetRelativePath(tmp.Path, Exe), "");
        var folders = new InstallFolders(local, Path.Combine(tmp.Path, "Roaming"), Path.Combine(tmp.Path, "Programs"), null);
        var detection = new InstallDetection(new FakeSystem(store ? new(Path.Combine(tmp.Path, "pkg"), "1", "Claude_test") : null), folders);
        return new ProfileLauncher(detection, settings, local, shell, processes, quit ?? new GracefulQuit(processes), Log, hooks, TimeSpan.Zero);
    }

    private void Open(string folder, int pid = 20) =>
        processes.List = [new ProcessInfo(pid, 1, $"\"{Exe}\" --user-data-dir=\"{folder}\"", Exe)];

    [Fact]
    public async Task A_profile_starts_with_its_folder_flags_and_variables_and_the_folder_is_made()
    {
        settings.Set("ProfileArgs", new JsonObject { ["work"] = "--x" });
        settings.Set("ProfileEnv", new JsonObject { ["Work"] = new JsonObject { ["A_1"] = "work", ["bad name"] = "x", ["1BAD"] = "y", ["N"] = 5 } });

        var result = await Launcher().LaunchAsync("Work");

        Assert.Equal(("started", 4242), (result.Status, result.Pid));
        var start = Assert.Single(shell.Started);
        Assert.Equal((Exe, $"--user-data-dir=\"{Work}\" --x"), (start.Exe, start.Line));
        Assert.Equal(["A_1=work", "N=5"], start.Vars.Select(v => $"{v.Key}={v.Value}").Order(StringComparer.Ordinal));
        Assert.True(Directory.Exists(Work));
        Assert.Null(Environment.GetEnvironmentVariable("A_1")); // never set on this process
        Assert.Empty(LaunchArgs.Environment(settings, "Other"));
        Assert.Equal("Classic", (string?)settings.Get("InstallCache")!["Kind"]); // a fresh search is remembered
    }

    [Fact]
    public async Task An_open_window_is_brought_forward_and_a_hidden_one_launched_again()
    {
        var launcher = Launcher();
        Open(Work);
        Assert.Equal("focused", (await launcher.LaunchAsync("Work")).Status);
        Assert.Empty(shell.Started);

        shell.HasWindow = false;
        Assert.Equal("focused", (await launcher.LaunchAsync("Work")).Status);
        Assert.Single(shell.Started);
    }

    [Fact]
    public async Task Default_has_no_folder_flag_and_the_store_build_starts_through_the_apps_folder()
    {
        settings.Set("ProfileArgs", new JsonObject { ["Default"] = "--d" });
        await Launcher().LaunchAsync("Default");
        Assert.Equal("--d", Assert.Single(shell.Started).Line);

        store = true;
        File.Delete(settings.Path); // the installer build is cached there
        shell.Started.Clear();
        Assert.Equal("started", (await Launcher().LaunchAsync("Default")).Status);
        Assert.Equal(["Claude_test!Claude"], shell.Folders);
        Assert.Empty(shell.Started);
    }

    [Fact]
    public async Task The_hooks_run_before_the_start_and_their_failures_do_not_stop_it()
    {
        var calls = new List<string>();
        var launcher = Launcher(new LaunchHooks(
            SignInRouting: _ => throw new InvalidOperationException("no registry"),
            StartMenuShortcut: (profile, install) => { calls.Add($"{profile.Id}/{install.Kind}/{shell.Started.Count}"); return true; }));
        Directory.CreateDirectory(Work);

        var result = await launcher.LaunchAsync("Work");

        Assert.Equal(("started", true), (result.Status, result.ShortcutCreated));
        Assert.Equal(["Work/Classic/0"], calls);
        Assert.Contains("Could not prepare sign-in routing: no registry", File.ReadAllText(Log));
    }

    [Fact]
    public async Task The_store_build_falls_back_to_activation_when_Claude_cannot_be_started_directly()
    {
        store = true;
        shell.StartError = new Win32Exception("Access is denied.");
        settings.Set("ProfileEnv", new JsonObject { ["Work"] = new JsonObject { ["A"] = "1" } });

        var result = await Launcher().LaunchAsync("Work");

        Assert.Equal(("started", 77), (result.Status, result.Pid));
        Assert.Equal(("Claude_test!Claude", $"--user-data-dir=\"{Work}\""), Assert.Single(shell.Activated));
        var log = File.ReadAllText(Log);
        Assert.Contains("Started 'Work' through Windows' app activation", log);
        Assert.Contains("Its environment variables could not be passed this way.", log);
    }

    [Fact]
    public async Task The_installer_build_reports_the_error_and_both_store_failures_are_named()
    {
        shell.StartError = new Win32Exception("Access is denied.");
        var classic = await Launcher().LaunchAsync("Work");
        Assert.Equal(("failed", "Access is denied."), (classic.Status, classic.Reason));
        Assert.Empty(shell.Activated);

        store = true;
        File.Delete(settings.Path); // the installer build is cached there
        shell.ActivateError = new InvalidOperationException("Class not registered");
        var both = await Launcher().LaunchAsync("Work");
        Assert.Equal("failed", both.Status);
        Assert.Contains("Access is denied.", both.Reason);
        Assert.Contains("Class not registered", both.Reason);
    }

    [Fact]
    public async Task Nothing_installed_is_a_failed_launch()
    {
        var folders = new InstallFolders(local, tmp.Path, Path.Combine(tmp.Path, "none"), null);
        var launcher = new ProfileLauncher(new InstallDetection(new FakeSystem(null), folders), settings, local, shell, processes, new GracefulQuit(processes), Log);
        var result = await launcher.LaunchAsync("Work");
        Assert.Equal("failed", result.Status);
        Assert.StartsWith("Could not find the Claude desktop app", result.Reason);
    }

    [Fact]
    public void ClaudePath_is_remembered_and_a_missing_one_is_an_error()
    {
        var detection = new InstallDetection(new FakeSystem(null), new InstallFolders(local, tmp.Path, tmp.Path, null));
        var error = Assert.Throws<FileNotFoundException>(() => detection.ResolveAndRemember(settings, claudePath: @"Z:\nope\Claude.exe"));
        Assert.StartsWith(@"-ClaudePath points at 'Z:\nope\Claude.exe', which does not exist.", error.Message);

        var mine = tmp.Write(@"mine\Claude.exe", "");
        Assert.Equal(("Classic", mine), (detection.ResolveAndRemember(settings, claudePath: mine)!.Kind, settings.GetString("ClaudePath")));
    }

    // GracefulQuit gets a PID that is no process: it counts as gone, so nothing is shut down or killed
    private GracefulQuit Quit() => new(processes, (_, _) => throw new InvalidOperationException("no shutdown"), _ => throw new InvalidOperationException("no kill"));

    [Fact]
    public async Task A_restart_waits_for_the_window_to_go_and_keeps_nothing_when_it_does_not()
    {
        var launcher = Launcher(quit: Quit());
        var interrupted = new InterruptedSessions(Path.Combine(tmp.Path, ".switcher"));
        interrupted.Save("Nobody", "Nobody", []); // nothing working and no folder yet
        var profile = new ProfileListItem("Work", "DL1", Work, false, null, null);
        var sessions = Path.Combine(Work, "claude-code-sessions");
        var open = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        tmp.Write(Path.GetRelativePath(tmp.Path, Path.Combine(sessions, @"a\o\local_w.json")),
            $"{{\"title\":\"Working one\",\"turnOpenAt\":{open},\"lastTurnEdgeAt\":{open - 5}}}");
        Open(Work, int.MaxValue);
        Directory.CreateDirectory(Path.Combine(local, "ClaudeProfile-Work"));
        settings.Set("Labels", new JsonObject { ["Work"] = "DL1" });

        var stuck = await interrupted.RestartAsync(launcher, profile, sessions, int.MaxValue);
        Assert.Equal(("failed", "'DL1' did not quit. Quit it from its tray icon, then open it again."), (stuck.Status, stuck.Reason));
        Assert.False(File.Exists(interrupted.FileFor("Work")));
        Assert.Empty(shell.Started);

        processes.List = [];
        var done = await interrupted.RestartAsync(launcher, profile, sessions, int.MaxValue);
        Assert.Equal(("restarted", GracefulQuit.Graceful), (done.Status, done.QuitMode));
        Assert.Single(shell.Started);
        var notice = interrupted.Take("Work", "DL1")!;
        Assert.Equal(["Working one"], notice.Titles);
        Assert.Null(interrupted.Take("Work", "DL1")); // shown once
    }

    private sealed class OneWindow : ITaskbarWindows, IProfileIcons
    {
        public string? Identity;
        public IReadOnlyList<nint> ForProcess(int pid, bool includeHidden) => pid == 4242 ? [1] : [];
        public bool IsVisible(nint window) => true;
        public string? GetIdentity(nint window) => Identity;
        public void SetIdentity(nint window, string id, string relaunchCommand, string displayName, string iconResource) => Identity = id;
        public nint GetIcon(nint window) => 9;
        public void SetIcon(nint window, nint icon) { }
        public void RebuildButton(nint window) { }
        public string PathFor(ProfileListItem profile) => @"C:\i.ico";
        public nint Handle(ProfileListItem profile) => 9;
    }

    [Fact]
    public async Task The_router_opens_a_link_in_the_profile_and_tags_its_window()
    {
        Directory.CreateDirectory(Work);
        var window = new OneWindow();
        var host = new LauncherRouteHost(Launcher(), shell, new IdentityStamper(window, window, new LauncherCommand("s.ps1", @"C:\Windows", true)),
            alive: _ => true);
        Open(Work);

        var work = Assert.Single(host.Profiles(), p => p.Id == "Work");
        Assert.Equal(20, work.Pid);
        Assert.Equal(20, host.FrontmostPid([20]));
        await host.OpenAsync("claude://claude.ai/new", work);

        Assert.Equal($"--user-data-dir=\"{Work}\" \"claude://claude.ai/new\"", Assert.Single(shell.Started).Line);
        Assert.Equal(TaskbarIdentity.Aumid("Work", "Work"), window.Identity);

        await host.OpenAsync("claude://claude.ai/new", null);
        Assert.Equal("\"claude://claude.ai/new\"", shell.Started[^1].Line);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.OpenAsync("claude://x\" --remote-debugging-port=1 \"", null));
        shell.StartError = new Win32Exception("Access is denied.");
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.OpenAsync("claude://claude.ai/new", work));
        Assert.Equal(2, shell.Started.Count);
    }

    [Fact]
    public async Task The_update_handling_starts_the_profile_of_a_folder()
    {
        Directory.CreateDirectory(Work);
        var started = new List<string>();
        IAppControl app = new LauncherAppControl(Launcher(), Quit(), (profile, result) => started.Add($"{profile.Id}:{result.Pid}"));

        await app.LaunchAsync(Work + "\\");

        Assert.Equal(["Work:4242"], started);
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.LaunchAsync(Path.Combine(local, "ClaudeProfile-None")));
        Assert.Equal(GracefulQuit.Graceful, await app.StopAsync(int.MaxValue, "claude"));
    }

    [Fact]
    public void Pending_notices_are_shown_once_and_files_of_gone_profiles_dropped()
    {
        var interrupted = new InterruptedSessions(Path.Combine(tmp.Path, ".switcher"));
        interrupted.Save("Nobody", "Nobody", []); // nothing working and no folder yet
        interrupted.Save("Account 2", "DL1", [new WorkingSession("local_a", "Left unfinished", @"C:\w", "c1")]);
        interrupted.Save("Gone", "Gone", [new WorkingSession("local_b", "Orphan", null, null)]);

        var pending = interrupted.TakePending([new ProfileListItem("Account 2", "DL1", tmp.Path, false, null, null)]);

        Assert.Equal(["Left unfinished"], Assert.Single(pending).Titles);
        Assert.Empty(Directory.GetFiles(interrupted.Folder));
    }
}
