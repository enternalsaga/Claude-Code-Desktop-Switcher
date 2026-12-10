using Switcher.Core;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>The claude:// handler in the cutover, on a registry double: the router's ProgID has its own row.</summary>
public sealed class CutoverRouterTests : IDisposable
{
    private const string New = @"H:\repo\app-next\SessionManager.ps1";
    private const string ClaudeCommand = "\"C:\\Program Files\\WindowsApps\\Claude\\app\\claude.exe\" -- \"%1\"";
    private static readonly RouterKeys Keys = RouterKeys.Windows;
    private readonly TempFolder temp = new();
    private readonly SignInTests.MemoryRegistry registry = new();

    public void Dispose() => temp.Dispose();

    private static string Command(string script) => RouterRegistration.PowerShellCommand(script, @"C:\Windows", true);

    private RouterRegistration Links(Func<string?>? handler = null) => new(registry, Keys, temp.Path, Command(New), handler ?? (() => null));

    private List<CutoverRow> Cut(bool apply) =>
        Cutover.Run([], temp.Path, new LauncherCommand(New, @"C:\Windows", true), registry, Links(), apply);

    // the owner's machine: Claude holds the scheme, the router's ProgID still runs the old script
    [Fact]
    public void The_router_ProgId_moves_alone_when_Claude_holds_the_scheme()
    {
        registry.SetValue(Keys.SchemeCommandKey, "", ClaudeCommand);
        registry.SetValue(Keys.ProgIdCommandKey, "", Command(@"C:\s\ClaudeSwitcher.ps1"));

        Assert.Equal([("claude:// links", "left"), ("claude:// router (ProgId)", "move")], Cut(apply: false).Select(r => (r.Path, r.Status)));
        Assert.Equal([("claude:// links", "left"), ("claude:// router (ProgId)", "moved")], Cut(apply: true).Select(r => (r.Path, r.Status)));

        Assert.Equal(Command(New), registry.GetValue(Keys.ProgIdCommandKey, ""));
        Assert.Equal(ClaudeCommand, registry.GetValue(Keys.SchemeCommandKey, ""));
        // nothing else of the registration is written
        Assert.Null(registry.GetValue(Keys.AppList, RouterKeys.AppName));
        Assert.Equal(["left", "left"], Cut(apply: false).Select(r => r.Status));
    }

    [Fact]
    public void A_missing_old_script_is_never_registered_again()
    {
        var old = Path.Combine(temp.Path, "ClaudeSwitcher.ps1");
        var command = new LauncherCommand(New, @"C:\Windows", true);
        registry.SetValue(Keys.ProgIdCommandKey, "", Command(old));
        Assert.Equal(Command(New), ProfileMachine.RouterCommand(registry, command, old));
        temp.Write("ClaudeSwitcher.ps1", "");
        Assert.Equal(Command(old), ProfileMachine.RouterCommand(registry, command, old));
    }

    // a worktree build may name neither itself nor a script that is gone
    [Fact]
    public void A_refused_build_names_the_old_script_while_it_is_there_else_the_main_checkouts()
    {
        var old = Path.Combine(temp.Path, "ClaudeSwitcher.ps1");
        Assert.Equal(New, ProfileMachine.RefusedScript(old, @"H:\repo\.worktrees\work\app-next"));
        temp.Write("ClaudeSwitcher.ps1", "");
        Assert.Equal(old, ProfileMachine.RefusedScript(old, @"H:\repo\.worktrees\work\app-next"));
    }

    // the profile writes keep one router for as long as the app runs: it may not keep the command it started with
    [Fact]
    public void A_router_built_before_the_cutover_registers_the_command_of_now()
    {
        var old = Path.Combine(temp.Path, "ClaudeSwitcher.ps1");
        temp.Write("ClaudeSwitcher.ps1", "");
        var command = new LauncherCommand(New, @"C:\Windows", true);
        registry.SetValue(Keys.ProgIdCommandKey, "", Command(old));
        var built = new RouterRegistration(registry, Keys, temp.Path, () => ProfileMachine.RouterCommand(registry, command, old), () => null);

        Cut(apply: true);
        built.Register();

        Assert.Equal(Command(New), registry.GetValue(Keys.ProgIdCommandKey, ""));
        Assert.Equal(Command(New), registry.GetValue(Keys.SchemeCommandKey, ""));
    }
}
