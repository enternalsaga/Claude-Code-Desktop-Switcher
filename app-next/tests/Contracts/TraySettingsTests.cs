using Switcher.Core;

namespace Switcher.Tests.Contracts;

public sealed class TraySettingsTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("switcher-tray-").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    private SettingsStore Settings(string? json = null)
    {
        var path = Path.Combine(folder, "settings.json");
        if (json is not null) File.WriteAllText(path, json);
        return new SettingsStore(path);
    }

    [Fact]
    public void TheMenuFollowsTheOldTray()
    {
        var profiles = new[]
        {
            new ProfileListItem("Default", "Default", folder, true, null, null),
            new ProfileListItem("work", "R&D", folder, false, 42, null),
        };
        using var strip = new ContextMenuStrip();
        var ran = new List<TrayCommand>();

        TrayMenu.Fill(strip.Items, TrayMenu.Items(profiles, startWithWindows: true, signInRouting: false), _ => null, i => ran.Add(i.Command));
        var rows = strip.Items.OfType<ToolStripMenuItem>().ToList();

        Assert.Equal(["Default", "R&&D", "Add account...", "Chats and Drive...", "Open Session Manager", "Start with Windows",
            "Send sign-ins to the right account", "Exit"], rows.Select(r => r.Text));
        Assert.All(rows, r => Assert.True(r.Enabled));
        Assert.True(rows[5].Checked);
        Assert.Equal("open", rows[1].ShortcutKeyDisplayString);
        Assert.True(rows[1].Font.Bold);
        rows[1].PerformClick();
        rows[2].PerformClick();
        rows[^1].PerformClick();
        Assert.Equal([TrayCommand.Launch, TrayCommand.AddAccount, TrayCommand.Exit], ran);
    }

    [Fact]
    public void TheHarnessSubmenusOfferOnlyWhatTheHarnessHas()
    {
        var work = new HarnessProfile("work", "R&D", false, true, null);
        var ide = new HarnessProfile("ide", "Antigravity IDE", false, false, null);
        using var strip = new ContextMenuStrip();
        var ran = new List<(TrayCommand, string?)>();

        TrayMenu.Fill(strip.Items, TrayMenu.Items([], false, false,
            [new("codex", "Codex", [work]), new("agy", "Antigravity", [ide]), new("x", "Broken", null)]),
            _ => null, i => ran.Add((i.Command, i.Account?.Id)));
        var rows = strip.Items.OfType<ToolStripMenuItem>().ToList();
        ToolStripMenuItem[] In(ToolStripMenuItem row) => row.DropDownItems.OfType<ToolStripMenuItem>().ToArray();

        Assert.Equal(["Add account...", "Chats and Drive...", "Codex", "Antigravity", "Broken (error)"], rows.Take(5).Select(r => r.Text));
        Assert.False(rows[4].Enabled);
        var codex = In(rows[2]);
        Assert.Equal(["R&&D", "Add Codex account...", "Add shortcut"], codex.Select(r => r.Text));
        Assert.Equal("open", codex[0].ShortcutKeyDisplayString);
        Assert.Equal(["Antigravity IDE"], In(rows[3]).Select(r => r.Text));
        codex[0].PerformClick();
        codex[1].PerformClick();
        In(codex[2])[0].PerformClick();
        In(rows[3])[0].PerformClick();
        Assert.Equal([(TrayCommand.HarnessLaunch, "work"), (TrayCommand.HarnessAddAccount, null),
            (TrayCommand.HarnessShortcut, "work"), (TrayCommand.HarnessLaunch, "ide")], ran);
    }

    [Fact]
    public async Task TheAntigravityAppOffersAnAccountAndShortcutsAndTheIdeNeither()
    {
        var app = new HarnessProfile("app", "Antigravity", true, false, null, new(true, true, false));
        var ide = new HarnessProfile("ide", "Antigravity IDE", true, false, null, new(false, false, false));
        using var strip = new ContextMenuStrip();
        var ran = new List<TrayItem>();
        TrayMenu.Fill(strip.Items, TrayMenu.Items([], false, false, [new("agy", "Antigravity", [app, ide])]), _ => null, ran.Add);
        ToolStripMenuItem[] In(ToolStripMenuItem row) => row.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
        var rows = In(strip.Items.OfType<ToolStripMenuItem>().Single(r => r.Text == "Antigravity"));

        Assert.Equal(["Antigravity", "Antigravity IDE", "Add Antigravity account...", "Add shortcut"], rows.Select(r => r.Text));
        Assert.Equal(["Antigravity"], In(rows[3]).Select(r => r.Text));
        rows[2].PerformClick();
        In(rows[3])[0].PerformClick();
        Assert.Equal([(TrayCommand.HarnessAddAccount, "agy", null), (TrayCommand.HarnessShortcut, "agy", "app")],
            ran.Select(i => (i.Command, i.Harness, i.Account?.Id)));

        var sent = new List<string>();
        var told = new List<string>();
        var replies = new Queue<string>(["""{"ok":true,"result":{"status":"started"}}""", """{"ok":true,"result":{"status":"done"}}"""]);
        var actions = new TrayActions((method, _) =>
        {
            sent.Add(method);
            return Task.FromResult<string?>(replies.Dequeue());
        }, _ => false, (text, warn) => told.Add($"{warn} {text}"), _ => "Work");
        await actions.AddHarnessAccountAsync("agy");
        await actions.HarnessShortcutAsync("agy", app);

        Assert.Equal(["agy.addAccount", "agy.shortcuts"], sent);
        Assert.StartsWith("False Sign in inside the Antigravity window", told[0]);
        Assert.Contains("Antigravity 'Antigravity'", told[1]);
    }

    [Fact]
    public async Task TheTrayReadsInstalledHarnessesAndTellsHowASignInEnded()
    {
        var sent = new List<string>();
        var told = new List<string>();
        var replies = new Queue<string>(
        [
            """{"ok":true,"result":{"installed":true,"profiles":[{"id":"Default","name":"Default","isOriginal":true,"running":false}]}}""",
            """{"ok":true,"result":{"installed":false,"profiles":[]}}""",
            """{"ok":false,"error":{"code":"internal","message":"boom"}}""",
            """{"ok":true,"result":{"installed":true,"profiles":[]}}""",
            """{"ok":true,"result":{"status":"cancelled"}}""",
        ]);
        var actions = new TrayActions((method, parameters) =>
        {
            sent.Add($"{method} {System.Text.Json.JsonSerializer.Serialize(parameters)}");
            return Task.FromResult<string?>(replies.Dequeue());
        }, _ => false, (text, warn) => told.Add($"{warn} {text}"), _ => "work");

        var first = (await actions.ReadHarnessesAsync())!;
        var second = (await actions.ReadHarnessesAsync())!;
        await actions.AddCodexAccountAsync();

        Assert.Equal("codex", Assert.Single(first).Id);
        Assert.True(first[0].Profiles![0].IsOriginal);
        Assert.Null(second[0].Profiles);
        Assert.Equal("""codex.addAccount {"name":"work"}""", sent[^1]);
        Assert.Equal("False The sign-in did not finish, so no account was added.", told[^1]);
    }

    [Fact]
    public void ALaunchRefusedByTheDispatcherHasItsMessage()
    {
        Assert.Null(TrayHost.Failure("""{"id":0,"ok":true,"result":{}}"""));
        Assert.Equal("no", TrayHost.Failure("""{"id":0,"ok":false,"error":{"code":"invalid","message":"no"}}"""));
    }

    [Fact]
    public async Task AddAccountAsksTheRoutingQuestionAndARefusalIsTold()
    {
        var sent = new List<string>();
        var told = new List<string>();
        var replies = new Queue<string>(
        [
            """{"ok":true,"result":{"status":"ask-routing","pickNeeded":false}}""",
            """{"ok":true,"result":{"status":"added","name":"Account 2","pickNeeded":false}}""",
            """{"ok":false,"error":{"code":"old-switcher-running","message":"close it"}}""",
        ]);
        var actions = new TrayActions((method, parameters) =>
        {
            sent.Add($"{method} {System.Text.Json.JsonSerializer.Serialize(parameters)}");
            return Task.FromResult<string?>(replies.Dequeue());
        }, _ => false, (text, warn) => told.Add($"{warn} {text}"));

        await actions.AddAccountAsync();
        await actions.StartWithWindowsAsync(true);

        Assert.Equal(["profile.add {}", """profile.add {"sendSignIns":false}""", """settings.set {"startWithWindows":true}"""], sent);
        Assert.Equal(["False Sign in to 'Account 2' in the new Claude window.", "True close it"], told);
    }

    [Fact]
    public void ASecondStartAsksTheFirstToShowAndLeaves()
    {
        var name = @"Local\ClaudeSwitcherNextTest-" + Guid.NewGuid().ToString("N");
        using var shown = new ManualResetEventSlim();
        using (var first = SingleInstance.TryStart(name))
        {
            first!.Listen(shown.Set);
            Assert.Null(SingleInstance.TryStart(name));
            Assert.True(shown.Wait(TimeSpan.FromSeconds(5)));
        }
        using var next = SingleInstance.TryStart(name);
        Assert.NotNull(next);
    }

    [Fact]
    public void SettingsAreReadWithoutTheDriveToken()
    {
        var link = Path.Combine(folder, "start.lnk");
        var empty = SettingsView.Read(Settings(), link);
        Assert.Equal(new SettingsSwitches(true, false, false), empty.On);
        Assert.Equal(("none", null), (empty.DriveKind, empty.Drive));
        Assert.Empty(empty.FolderRoots);

        File.WriteAllText(link, "");
        var set = SettingsView.Read(Settings("""
            {"KeepInTray":false,"SignInRouting":true,"Sync.DriveAccountToken":"secret-token","Sync.PathRoots":{"Proj":"D:\\Work","Bad":3}}
            """), link);
        Assert.Equal(new SettingsSwitches(false, true, true), set.On);
        Assert.Equal(("google", "HarnessSync"), (set.DriveKind, set.Drive));
        Assert.Equal([new PathRoot("Proj", @"D:\Work")], set.FolderRoots);

        var custom = SettingsView.Read(Settings("""{"Sync.CustomPath":"E:\\Sync","Sync.DriveAccountToken":"secret-token"}"""), link);
        Assert.Equal(("custom", @"E:\Sync"), (custom.DriveKind, custom.Drive));
    }
}
