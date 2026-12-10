using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>
/// tests\TaskbarIdentity.Tests.ps1 and the golden comparison with ClaudeSwitcher.ps1. Windows and shortcuts are the test's own:
/// a hidden window and temp folders, never the Start menu, the desktop or Claude.
/// </summary>
public sealed class IdentityTests : IDisposable
{
    private readonly TempFolder tmp = new();

    public void Dispose() => tmp.Dispose();

    private string At(string relative) => Path.Combine(tmp.Path, relative);

    private static ProfileListItem Item(string id, string name, bool isDefault = false) => new(id, name, @"C:\p", isDefault, null, null);

    private static LauncherCommand Launcher(string script = @"C:\Tools\Claude Switcher\ClaudeSwitcher.ps1") => new(script, @"C:\Windows", Headless: true);

    private static readonly string AnyExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    private ProfileIcons Icons() => new(At("icons"), () => AnyExe, _ => Color.Teal);

    [Fact]
    public void Identities_are_valid_stable_distinct_and_follow_the_badge_letter()
    {
        foreach (var (id, name) in new[] { ("Work", "Work"), ("Account 2", "Account 2"), (new string('x', 40), "Long"), ("Caf-e 1", "#1 cafe") })
        {
            var aumid = TaskbarIdentity.Aumid(id, name);
            Assert.Matches("^[A-Za-z0-9.]+$", aumid);
            Assert.True(aumid.Length <= 128);
            Assert.Equal(aumid, TaskbarIdentity.Aumid(id, name));
        }
        Assert.Equal(TaskbarIdentity.Aumid("Work", "Work"), TaskbarIdentity.Aumid("Work", "Wonder"));
        Assert.NotEqual(TaskbarIdentity.Aumid("Work", "Work"), TaskbarIdentity.Aumid("Work", "Personal"));
        Assert.NotEqual(TaskbarIdentity.Aumid("Account 2", "Account 2"), TaskbarIdentity.Aumid("Account2", "Account2"));
    }

    [Fact]
    public void Golden_the_same_lines_identities_and_texts_as_PowerShell_also_under_vi_VN()
    {
        var golden = Path.Combine(TempFolder.AppFolder(), @"tests\Golden\Launch\launch.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(golden, Encoding.UTF8));
        var root = doc.RootElement;
        var json = root.GetProperty("settings").GetString()!;
        var settings = new SettingsStore(tmp.Write("settings.json", json));

        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("vi-VN");
        try
        {
            var lines = root.GetProperty("lines").EnumerateArray().Select(c =>
            {
                string id = c.GetProperty("id").GetString()!, path = c.GetProperty("path").GetString()!, link = c.GetProperty("link").GetString()!;
                return new { id, path, link, extra = LaunchArgs.Extra(settings, id), line = LaunchArgs.Line(settings, id, path, link) };
            }).ToList();
            var identities = root.GetProperty("identities").EnumerateArray().Select(c =>
            {
                string id = c.GetProperty("id").GetString()!, name = c.GetProperty("name").GetString()!;
                return new { id, name, letter = TaskbarIdentity.BadgeLetter(name), aumid = TaskbarIdentity.Aumid(id, name) };
            }).ToList();
            var launcher = Launcher() with { SystemRoot = "~win" };
            var links = root.GetProperty("links").EnumerateArray().Select(c =>
            {
                var scriptArgs = c.GetProperty("scriptArgs").GetString()!;
                var (target, arguments, _) = launcher.Link(scriptArgs, window: true);
                return new { scriptArgs, target, arguments };
            }).ToList();
            var colors = root.GetProperty("colors").EnumerateArray().Select(c =>
            {
                var id = c.GetProperty("id").GetString()!;
                var color = TaskbarIdentity.BadgeColor(settings, id, ["Old", "Kept", "New", "Newer"]);
                return new { id, rgb = $"{color.R},{color.G},{color.B}" };
            }).ToList();

            var vietnamese = root.GetProperty("interrupted").GetProperty("profileName").GetString()!;
            var interrupted = new InterruptedSessions(At(".switcher"));
            interrupted.Save("Account 2", vietnamese, [new WorkingSession("local_a", vietnamese, @"C:\w", null)]);
            var saved = JsonNode.Parse(File.ReadAllText(interrupted.FileFor("Account 2")))!;
            Assert.Matches(new Regex(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d$"), (string)saved["savedAt"]!);
            saved.AsObject().Remove("savedAt");
            saved["fileName"] = Path.GetFileName(interrupted.FileFor("Account 2"));

            ParityAssert.Golden("Launch", "launch", new
            {
                settings = json,
                lines,
                identities,
                relaunch = launcher.Relaunch("Account 2"),
                links,
                colors,
                notices = new
                {
                    busy = InterruptedSessions.RestartPrompt("DL1", 3, "moved", [new("a", "One", null, null), new("b", vietnamese, null, null)]),
                    idle = InterruptedSessions.RestartPrompt("DL1", 1, "pulled", []),
                    graceful = InterruptedSessions.NoticeText("DL1", ["One", vietnamese], GracefulQuit.Graceful),
                    forced = InterruptedSessions.NoticeText("DL1", ["One", vietnamese], GracefulQuit.Forced),
                },
                interrupted = saved,
            });
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    // tests\AppIcon.Tests.ps1, the pure part
    [Fact]
    public void The_switchers_own_id_and_icon_come_from_Apxn_only_when_usable()
    {
        Assert.Equal("ClaudeProfileSwitcher", AppIdentity.Aumid(null));
        Assert.Equal("ClaudeProfileSwitcher", AppIdentity.Aumid("!!!"));
        Assert.Equal("Apxn.claudeswitcher", AppIdentity.Aumid("claude-switcher"));
        Assert.True(AppIdentity.Aumid(new string('a', 300)).Length <= 128);
        var png = tmp.Write("icon.png", "x");
        Assert.Equal(png, AppIdentity.IconFile(png));
        Assert.All([null, "", tmp.Path, At("missing.ico"), tmp.Write("icon.txt", "x")], path => Assert.Null(AppIdentity.IconFile(path)));
    }

    [Fact]
    public void The_badged_icon_has_every_frame_and_a_new_letter_replaces_the_old_file()
    {
        var icons = Icons();
        var first = icons.PathFor(Item("Work", "Work"));
        Assert.Equal(At(@"icons\Work-W.ico"), first);
        var bytes = File.ReadAllBytes(first);
        Assert.Equal(5, BitConverter.ToUInt16(bytes, 4));
        Assert.Equal([16, 24, 32, 48, 0], Enumerable.Range(0, 5).Select(i => (int)bytes[6 + 16 * i]));
        using (var icon = new Icon(first, 32, 32))
        using (var pixels = icon.ToBitmap())
            Assert.Equal(Color.Teal.ToArgb(), pixels.GetPixel(17, 23).ToArgb()); // inside the badge, beside the letter

        File.WriteAllText(At(@"icons\Workshop-W.ico"), "another profile");
        Assert.Equal(At(@"icons\Work-P.ico"), icons.PathFor(Item("Work", "Personal")));
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(At(@"icons\Workshop-W.ico")));
        Assert.Equal(At(@"icons\Default.ico"), icons.PathFor(Item("Default", "Main", isDefault: true)));
        Assert.NotEqual(0, icons.Handle(Item("Work", "Work")));
        Assert.Equal(icons.Handle(Item("Work", "Work")), icons.Handle(Item("Work", "Wonder")));
    }

    [Fact]
    public void Shortcuts_run_the_launcher_and_carry_the_identity()
    {
        var install = new InstallInfo("Msix", AnyExe, "1", "Claude_test!Claude", At("data"));
        var shortcuts = new ProfileShortcuts(Icons(), Launcher(), install, At(".switcher"));
        var directory = At("menu");

        var work = shortcuts.Profile(Item("Account 2", "DL1"), directory);
        var link = ShellLinks.Read(work);
        Assert.Equal(Path.Combine(directory, "Claude - DL1.lnk"), work);
        Assert.Equal(@"C:\Windows\System32\conhost.exe", link.Target, ignoreCase: true);
        Assert.EndsWith(@"-File ""C:\Tools\Claude Switcher\ClaudeSwitcher.ps1"" -Launch ""Account 2""", link.Arguments);
        Assert.Equal(("Open Claude with the 'DL1' account", At(".switcher")), (link.Description, link.WorkingDirectory));
        Assert.Equal(At(@"icons\Account 2-D.ico") + ",0", link.IconLocation);
        Assert.Equal(TaskbarIdentity.Aumid("Account 2", "DL1"), ShellLinks.GetIdentity(work));

        var main = shortcuts.Profile(Item("Default", "Default", isDefault: true), directory);
        Assert.Equal(@"shell:AppsFolder\Claude_test!Claude", ShellLinks.Read(main).Arguments);
        Assert.Null(ShellLinks.GetIdentity(main));
        Assert.False(shortcuts.Ensure(Item("Account 2", "DL1"), directory));

        Assert.EndsWith("-Tray", ShellLinks.Read(shortcuts.Switcher(directory, startInTray: true)).Arguments);
        Assert.EndsWith("-AddAccount", ShellLinks.Read(shortcuts.AddAccount(directory)).Arguments);
        Assert.Equal([work], ProfileShortcuts.Remove("DL1", [directory, At("nowhere")]));
        Assert.False(File.Exists(work));
    }

    [Fact]
    public void The_profile_writes_move_the_shortcuts_to_the_new_name_where_they_were()
    {
        var install = new InstallInfo("Classic", AnyExe, "1", null, At("data"));
        var made = new ProfileShortcuts(Icons(), Launcher(), install, At(".switcher"));
        var (menu, desk) = (At("menu"), At("desk"));
        IProfileShortcuts shortcuts = new LauncherProfileShortcuts(made, [menu, desk]);
        shortcuts.Create(Item("Account 2", "DL1"), menu);

        var removed = shortcuts.Remove("DL1");
        Assert.Equal([Path.Combine(menu, "Claude - DL1.lnk")], removed);
        foreach (var link in removed) shortcuts.Create(Item("Account 2", "XMA"), Path.GetDirectoryName(link)!);

        Assert.True(File.Exists(Path.Combine(menu, "Claude - XMA.lnk")));
        Assert.False(Directory.Exists(desk));
    }

    private sealed class FakeIcons : IProfileIcons
    {
        public string PathFor(ProfileListItem profile) => @"C:\i.ico";
        public nint Handle(ProfileListItem profile) => 99;
    }

    private sealed class FakeWindows : ITaskbarWindows
    {
        public bool Visible;
        public string? Identity;
        public nint Icon;
        public readonly List<string> Calls = [];
        public IReadOnlyList<nint> ForProcess(int pid, bool includeHidden) => pid == 20 && (includeHidden || Visible) ? [1] : [];
        public bool IsVisible(nint window) => Visible;
        public string? GetIdentity(nint window) => Identity;
        public void SetIdentity(nint window, string id, string relaunchCommand, string displayName, string iconResource)
        {
            Identity = id;
            Calls.Add($"{displayName}|{iconResource}|{relaunchCommand.EndsWith("-Launch \"Work\"", StringComparison.Ordinal)}");
        }
        public nint GetIcon(nint window) => Icon;
        public void SetIcon(nint window, nint icon) { Icon = icon; Calls.Add("icon"); }
        public void RebuildButton(nint window) => Calls.Add("rebuild");
    }

    [Fact]
    public void A_watch_tags_the_hidden_window_then_ends_when_it_shows_and_rebuilds_once_for_a_new_shortcut()
    {
        var windows = new FakeWindows();
        var stamper = new IdentityStamper(windows, new FakeIcons(), Launcher());
        var start = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        var running = 0;
        var watch = new IdentityWatch(stamper, Item("Work", "Work"), 10, rebuild: true, () => running, pid => pid == 20, start);

        Assert.False(watch.Step(start));             // the started process is gone and the profile is not running yet
        running = 20;
        Assert.False(watch.Step(start.AddMilliseconds(500))); // looked up at most once a second
        Assert.Null(windows.Identity);
        Assert.False(watch.Step(start.AddSeconds(1.5)));      // tagged while hidden
        Assert.Equal(["Claude - Work|C:\\i.ico,0|True", "icon"], windows.Calls);

        windows.Visible = true;
        Assert.False(watch.Step(start.AddSeconds(2)));
        Assert.True(watch.Step(start.AddSeconds(8)));
        Assert.Equal("rebuild", windows.Calls[^1]);
        Assert.True(new IdentityWatch(stamper, Item("Work", "Work"), 20, false, () => 0, _ => true, start).Step(start.AddSeconds(26)));

        windows.Calls.Clear();
        windows.Icon = 5; // the process that tagged it has exited, and its icon handle with it
        Assert.True(stamper.Update(Item("Work", "Work"), 20));
        Assert.Equal(["icon"], windows.Calls);
        Assert.True(stamper.Update(Item("Default", "Main", isDefault: true), 20));
        Assert.Equal(["icon"], windows.Calls);
    }

    // a window of this test, never shown
    [Fact]
    public void A_window_takes_the_identity_and_the_relaunch_command()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new System.Windows.Forms.Form(); // ShowInTaskbar = false would give it an owner
                var name = new StringBuilder(256);
                _ = GetClassName(form.Handle, name, name.Capacity);
                var windows = new WindowsTaskbarWindows(name.ToString());

                Assert.Contains(form.Handle, windows.ForProcess(Environment.ProcessId, includeHidden: true));
                Assert.DoesNotContain(form.Handle, windows.ForProcess(Environment.ProcessId, includeHidden: false));
                Assert.Null(windows.GetIdentity(form.Handle));
                var want = TaskbarIdentity.Aumid("Work", "Work");
                windows.SetIdentity(form.Handle, want, Launcher().Relaunch("Work"), "Claude - Work", @"C:\i.ico,0");
                Assert.Equal(want, windows.GetIdentity(form.Handle));
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) Assert.Fail(failure.ToString());
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int size);
}
