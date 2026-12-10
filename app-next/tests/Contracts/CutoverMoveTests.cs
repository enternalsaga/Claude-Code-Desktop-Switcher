using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>S16b and S16c: the app run from its source, the claude:// handler and the Settings cutover, on temp folders and a registry double.</summary>
public sealed class CutoverMoveTests : IDisposable
{
    private readonly TempFolder temp = new();
    private readonly SignInTests.MemoryRegistry registry = new();
    private static readonly RouterKeys Keys = RouterKeys.Windows;

    public void Dispose() => temp.Dispose();

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(temp.Path, name)).FullName;

    /// <summary>The answer's result, or null when the bridge answered with an error.</summary>
    private static async Task<CutoverResult?> Ask(Dispatcher calls, string method)
    {
        var json = await calls.DispatchAsync(JsonSerializer.Serialize(new { id = 1, method }));
        return JsonDocument.Parse(json!).RootElement.TryGetProperty("result", out var result)
            ? result.Deserialize<CutoverResult>(JsonSerializerOptions.Web) : null;
    }

    [Theory]
    [InlineData(@"H:\repo\.worktrees\work\app-next", true)]
    [InlineData(@"H:\repo\.Worktrees\x", true)]
    [InlineData(@"H:\repo\app-next", false)]
    public void A_worktree_is_no_place_for_a_shortcut(string appRoot, bool refused)
    {
        var app = AppInstallPath.Resolve(appRoot);
        Assert.Equal(refused, app.Refusal is not null);
        Assert.Equal(refused ? null : appRoot + @"\SessionManager.ps1", app.Script);
    }

    [Fact]
    public void A_refused_command_writes_no_shortcut_but_still_names_the_script_for_a_window()
    {
        var command = new LauncherCommand(@"C:\s\ClaudeSwitcher.ps1", @"C:\Windows", true, "Install first.");
        Assert.Equal("Install first.", Assert.Throws<IOException>(() => command.Link("-Tray")).Message);
        var relaunch = command.Relaunch("default");
        Assert.Contains("ClaudeSwitcher.ps1", relaunch);
        Assert.Throws<IOException>(() => ShortcutRetarget.Run([temp.Path], command, apply: true));
        Assert.Empty(ShortcutRetarget.Run([temp.Path], command, apply: false));
    }

    [Fact]
    public void The_router_command_leaves_the_move_to_the_cutover()
    {
        var old = temp.Write("ClaudeSwitcher.ps1", "");
        var command = new LauncherCommand(@"H:\app-next\SessionManager.ps1", @"C:\Windows", true);
        var ours = RouterRegistration.PowerShellCommand(command.Script, command.SystemRoot, true);
        Assert.Equal(ours, ProfileMachine.RouterCommand(registry, command, old));
        Assert.EndsWith(@"-File ""H:\app-next\SessionManager.ps1"" -HandleLink ""%1""", ours);
        registry.SetValue(Keys.ProgIdCommandKey, "", RouterRegistration.PowerShellCommand(old, command.SystemRoot, false));
        Assert.Contains("ClaudeSwitcher.ps1", ProfileMachine.RouterCommand(registry, command, old));
    }

    [Fact]
    public async Task The_cutover_lists_first_and_then_moves_shortcuts_and_the_handler()
    {
        var home = Folder(".switcher");
        var desktop = Folder("desktop");
        var startup = Folder("startup");
        var old = new LauncherCommand(Path.Combine(home, "ClaudeSwitcher.ps1"), @"C:\Windows", false);
        var (target, arguments, _) = old.Link("-Tray");
        var link = Path.Combine(startup, "Claude Profile Switcher.lnk");
        ShellLinks.Save(link, new(target, arguments, target + ",0", "", temp.Path, 7));
        var script = RouterRegistration.PowerShellCommand(old.Script, old.SystemRoot, false);
        new RouterRegistration(registry, Keys, home, script, () => null).Register();

        var calls = new Dispatcher(new WriteGate(() => false), _ => { });
        var app = AppInstallPath.Resolve(@"H:\.worktrees\app-next");
        CutoverEndpoints.Register(calls, () => new([desktop, startup], startup, home, @"C:\Windows", registry, () => null, app));
        var blocked = (await Ask(calls, "cutover.plan"))!;
        Assert.NotNull(blocked.Blocked);
        Assert.Equal(["startup", "links", "links"], blocked.Rows.Select(r => r.Kind));
        Assert.Null(await Ask(calls, "cutover.apply"));

        app = AppInstallPath.Resolve(@"H:\repo\app-next");
        var ours = new LauncherCommand(app.Script!, @"C:\Windows", true);
        var plan = (await Ask(calls, "cutover.plan"))!;
        Assert.Null(plan.Blocked);
        Assert.All(plan.Rows, r => Assert.Equal("move", r.Status));
        Assert.Equal(script, registry.GetValue(Keys.ProgIdCommandKey, ""));

        var done = (await Ask(calls, "cutover.apply"))!;
        Assert.All(done.Rows, r => Assert.Equal("moved", r.Status));
        Assert.Equal(ours.Link("-Tray").Arguments, ShellLinks.Read(link).Arguments);
        Assert.Equal(RouterRegistration.PowerShellCommand(ours.Script, ours.SystemRoot, true), registry.GetValue(Keys.SchemeCommandKey, ""));
        Assert.Equal(RouterRegistration.PowerShellCommand(ours.Script, ours.SystemRoot, true), registry.GetValue(Keys.ProgIdCommandKey, ""));
        Assert.All((await Ask(calls, "cutover.plan"))!.Rows, r => Assert.Equal("left", r.Status));
    }

    [Theory]
    [InlineData(new[] { "-HandleLink", "claude://login/x" }, true)]
    [InlineData(new[] { "-handlelink" }, true)]
    [InlineData(new[] { "-HandleLink", "claude://a", "-Launch" }, false)]
    [InlineData(new[] { "-Tray", "-HandleLink" }, false)]
    public void HandleLink_comes_alone(string[] args, bool alone) => Assert.Equal(alone, HostOptions.IsHandleLinkAlone(args));

    [Fact]
    public void AddAccount_is_a_host_option() => Assert.True(HostOptions.Parse(["-addaccount"]).AddAccount);
}
