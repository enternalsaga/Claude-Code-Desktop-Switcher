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
    public void TheMenuFollowsTheOldTrayAndKeepsWritesDisabled()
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
        Assert.Equal(["Add account...", "Start with Windows", "Send sign-ins to the right account"], rows.Where(r => !r.Enabled).Select(r => r.Text));
        Assert.True(rows[5].Checked);
        Assert.Equal("open", rows[1].ShortcutKeyDisplayString);
        Assert.True(rows[1].Font.Bold);
        rows[1].PerformClick();
        rows[2].PerformClick(); // disabled: nothing runs
        rows[^1].PerformClick();
        Assert.Equal([TrayCommand.Launch, TrayCommand.Exit], ran);
    }

    [Fact]
    public void ALaunchRefusedByTheDispatcherHasItsMessage()
    {
        Assert.Null(TrayHost.Failure("""{"id":0,"ok":true,"result":{}}"""));
        Assert.Equal("no", TrayHost.Failure("""{"id":0,"ok":false,"error":{"code":"invalid","message":"no"}}"""));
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
