using System.Globalization;
using System.Text;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The list cases of tests\ProfileLayout.Tests.ps1, and the golden comparison with Get-ProfileList.</summary>
public sealed class ProfilesTests : IDisposable
{
    private readonly TempFolder tmp = new();
    private readonly string local;
    private readonly ProfilePaths paths;

    public ProfilesTests()
    {
        local = Path.Combine(tmp.Path, "Local");
        paths = new ProfilePaths(local, Path.Combine(tmp.Path, @"Roaming\Claude"), msix: false);
    }

    public void Dispose() => tmp.Dispose();

    private void Folder(string relative) => Directory.CreateDirectory(Path.Combine(local, relative));

    private ProfilesList List(Dictionary<string, int>? running = null) => new(paths,
        new SettingsStore(Path.Combine(paths.ProfileRoot, "settings.json")), () => running ?? []);

    [Fact]
    public void Listing_finds_both_places_once_each_and_never_the_switchers_own_folder()
    {
        Folder(@"ClaudeProfiles\.switcher");
        Folder(@"ClaudeProfiles\Busy");
        tmp.Write(@"Local\ClaudeProfiles\Busy\config.json", "{}");
        Folder("ClaudeProfile-Work");
        Folder("ClaudeProfileSwitcher");
        Assert.Equal(["Default", "Busy", "Work"], List().Get(skipStatus: true).Select(p => p.Id));
    }

    [Fact]
    public void Skipping_status_asks_for_no_processes_and_gives_no_pid_or_time()
    {
        Folder("ClaudeProfile-Work");
        tmp.Write(@"Local\ClaudeProfile-Work\config.json", "{}");
        var list = new ProfilesList(paths, new SettingsStore(Path.Combine(paths.ProfileRoot, "settings.json")), () => throw new InvalidOperationException("asked"));
        Assert.All(list.Get(skipStatus: true), p => Assert.Equal((null, null), (p.Pid, p.LastUsed)));
    }

    [Fact]
    public void A_missing_local_folder_gives_only_Default()
    {
        Assert.Equal(["Default"], List().Get().Select(p => p.Id));
        Assert.Null(ProfilesList.LastUsed(Path.Combine(local, "nowhere")));
    }

    [Fact]
    public void Golden_the_same_list_as_PowerShell_also_under_vi_VN()
    {
        var golden = Path.Combine(TempFolder.AppFolder(), @"tests\Golden\Profiles\list.json");
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(golden, Encoding.UTF8));
        var work = "Công";
        foreach (var folder in new[] { "ClaudeProfile-work", "ClaudeProfile-Alpha", "ClaudeProfile-" + work, "ClaudeProfileSwitcher", @"ClaudeProfiles\.switcher", @"ClaudeProfiles\Busy", @"ClaudeProfiles\work" })
            Folder(folder);
        var start = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(tmp.Write(@"Local\ClaudeProfiles\Busy\config.json", "{}"), start);
        tmp.Write(@"Local\ClaudeProfiles\settings.json", doc.RootElement.GetProperty("settings").GetString()!);
        foreach (var (file, minutes) in new[] { (@"ClaudeProfile-Alpha\Preferences", 1), (@"ClaudeProfile-Alpha\Network\Cookies", 90), (@"ClaudeProfile-work\window-state.json", 5), (@"ClaudeProfile-work\other.txt", 500) })
            File.SetLastWriteTimeUtc(tmp.Write(@"Local\" + file, "{}"), start.AddMinutes(minutes));

        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("vi-VN");
        try
        {
            // the running map ignores case, as RunningMap.Claude does
            var running = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [Path.Combine(local, "claudeprofile-alpha")] = 4242 };
            var profiles = List(running).Get();
            ParityAssert.Golden("Profiles", "list", new
            {
                settings = doc.RootElement.GetProperty("settings").GetString(),
                profiles = profiles.Select(p => p with { Path = p.Path.Replace(tmp.Path, "~") }),
            });
        }
        finally { CultureInfo.CurrentCulture = before; }
    }
}
