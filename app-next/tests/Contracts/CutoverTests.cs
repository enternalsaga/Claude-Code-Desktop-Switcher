using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;
using Xunit;

namespace Switcher.Tests.Contracts;

public class CutoverTests
{
    private const string App = @"C:\Code\app-next\SessionManager.ps1";
    private const string Script = @"-NoProfile -ExecutionPolicy Bypass -File ""C:\Tools\Claude Switcher\ClaudeSwitcher.ps1""";
    private const string ConHost = @"C:\Windows\System32\conhost.exe";
    private const string PowerShell = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";

    [Fact]
    public void The_command_line_takes_launch_and_tray_beside_the_development_switches()
    {
        Assert.Equal(new HostOptions(null, 0, false, "codex:work"), HostOptions.Parse(["-Launch", "codex:work"]));
        Assert.Equal(new HostOptions(null, 0, false, Tray: true), HostOptions.Parse(["-tray"]));
        Assert.Equal(new HostOptions("http://localhost:5173", 9, false), HostOptions.Parse(["--dev-url", "http://localhost:5173", "--cdp-port", "9", "--no-devtools"]));
        Assert.Null(HostOptions.Parse(["-Launch"]).Launch);
    }

    private static string Run(string args) => $@"-NoProfile -ExecutionPolicy Bypass -File ""{App}"" {args}".TrimEnd();

    [Fact]
    public void A_shortcut_of_the_app_runs_its_script()
    {
        var headless = new LauncherCommand(App, @"C:\Windows", Headless: true);
        Assert.Equal((ConHost, $@"--headless ""{PowerShell}"" {Run("-Launch \"Work\"")}", 1), headless.Link("-Launch \"Work\""));
        Assert.Equal($@"""{ConHost}"" --headless ""{PowerShell}"" {Run("-Launch \"Account 2\"")}", headless.Relaunch("Account 2"));

        var plain = new LauncherCommand(App, @"C:\Windows", Headless: false);
        Assert.Equal((PowerShell, "-WindowStyle Hidden " + Run("-Launch \"Work\""), 1), plain.Link("-Launch \"Work\""));
        Assert.Equal((PowerShell, Run(""), 7), plain.Link("", window: true));
    }

    [Fact]
    public async Task A_launch_goes_to_the_running_instance_which_answers_with_what_went_wrong()
    {
        var name = $@"Local\SwitcherTest-{Guid.NewGuid():N}";
        Assert.False(SingleInstance.TryForward("Work", out _, name));
        using var first = SingleInstance.TryStart(name);
        var asked = new List<string>();
        first!.Serve(value =>
        {
            asked.Add(value);
            return value == "nobody" ? Task.FromException(new InvalidOperationException("There is no such profile.\r\nProfiles: Default")) : Task.CompletedTask;
        });

        var (taken, failure) = await Task.Run(() => (SingleInstance.TryForward("codex:wörk 2", out var f, name), f));
        var (_, refused) = await Task.Run(() => (SingleInstance.TryForward("nobody", out var f, name), f));

        Assert.True(taken);
        Assert.Null(failure);
        Assert.Equal("There is no such profile.\r\nProfiles: Default", refused);
        Assert.Equal(["codex:wörk 2", "nobody"], asked);
    }

    [Fact]
    public void Only_the_scripts_shortcuts_are_retargeted_and_they_keep_their_identity()
    {
        using var temp = new TempFolder();
        string Link(string name, string target, string arguments, int show = 1)
        {
            var path = Path.Combine(temp.Path, name + ".lnk");
            ShellLinks.Save(path, new(target, arguments, @"C:\icons\a.ico,0", name, temp.Path, show));
            return path;
        }
        var claude = Link("Claude - Work", ConHost, $@"--headless ""{PowerShell}"" {Script} -Launch ""Account 2""");
        ShellLinks.SetIdentity(claude, "ClaudeProfileSwitcher.ProfileWork");
        var switcher = Link("Claude Profile Switcher", PowerShell, Script, show: 7);
        var tray = Link("Startup", PowerShell, "-WindowStyle Hidden " + Script + " -Tray");
        var add = Link("Claude - Add account", ConHost, $@"--headless ""{PowerShell}"" {Script} -AddAccount");
        var other = Link("Notes", PowerShell, @"-File ""C:\Tools\notes.ps1"" -Launch ""Work""");
        var explorer = Link("Claude - Default", @"C:\Windows\explorer.exe", @"shell:AppsFolder\Claude!App");
        var folders = new[] { temp.Path, Path.Combine(temp.Path, "missing") };
        var moved = Link("Claude - Moved", ConHost, $@"--headless ""{PowerShell}"" {Run("-Tray")}");
        var launcher = new LauncherCommand(App, @"C:\Windows", true);
        var before = File.ReadAllBytes(claude);

        var plan = ShortcutRetarget.Run(folders, launcher, apply: false);

        Assert.Equal(before, File.ReadAllBytes(claude));
        Assert.Equal([(add, "would-retarget"), (moved, "left"), (claude, "would-retarget"), (switcher, "would-retarget"), (tray, "would-retarget")],
            plan.Select(p => (p.Path, p.Status)).OrderBy(p => Path.GetFileName(p.Path), StringComparer.Ordinal));

        var done = ShortcutRetarget.Run(folders, launcher, apply: true);

        Assert.Equal(4, done.Count(p => p.Status == "retargeted"));
        var work = ShellLinks.Read(claude);
        Assert.Equal((ConHost, launcher.Link("-Launch \"Account 2\"").Arguments, @"C:\icons\a.ico,0"), (work.Target, work.Arguments, work.IconLocation));
        Assert.Equal("ClaudeProfileSwitcher.ProfileWork", ShellLinks.GetIdentity(claude));
        Assert.Equal((ConHost, launcher.Link("").Arguments, 1), (ShellLinks.Read(switcher).Target, ShellLinks.Read(switcher).Arguments, ShellLinks.Read(switcher).ShowCommand));
        Assert.Equal(launcher.Link("-Tray").Arguments, ShellLinks.Read(tray).Arguments);
        Assert.Equal(PowerShell, ShellLinks.Read(other).Target, ignoreCase: true);
        Assert.Equal((ConHost, launcher.Link("-AddAccount").Arguments), (ShellLinks.Read(add).Target, ShellLinks.Read(add).Arguments));
        Assert.EndsWith("explorer.exe", ShellLinks.Read(explorer).Target, StringComparison.OrdinalIgnoreCase);
        // a second run finds them all moved
        Assert.All(ShortcutRetarget.Run(folders, launcher, apply: true), p => Assert.Equal("left", p.Status));
    }
}
