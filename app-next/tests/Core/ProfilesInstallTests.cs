using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Find-ClaudeInstall and Resolve-ClaudeInstall on temp folders; Windows is a double.</summary>
public sealed class ProfilesInstallTests : IDisposable
{
    private sealed record FakeSystem(ClaudePackage? Found, params string[] Locations) : IClaudeSystem
    {
        public ClaudePackage? Package() => Found;
        public IEnumerable<string> UninstallLocations() => Locations;
    }

    private readonly TempFolder tmp = new();

    public void Dispose() => tmp.Dispose();

    private InstallFolders Folders => new(At("Local"), At("Roaming"), At("Programs"), At("ProgramsX86"));

    private string At(string relative) => Path.Combine(tmp.Path, relative);

    private SettingsStore Settings => new(At("settings.json"));

    private InstallDetection Detection(ClaudePackage? package = null, params string[] locations) => new(new FakeSystem(package, locations), Folders);

    [Fact]
    public void The_store_package_wins_with_its_version_and_data_folder()
    {
        var exe = tmp.Write(@"pkg\app\Claude.exe", "");
        tmp.Write(@"Local\AnthropicClaude\Claude.exe", "");
        var found = Detection(new ClaudePackage(At("pkg"), "1.2.3.0", "Claude_abc")).Find()!;
        Assert.Equal(new InstallInfo("Msix", exe, "1.2.3.0", "Claude_abc!Claude", At(@"Local\Packages\Claude_abc\LocalCache\Roaming\Claude")), found);
    }

    [Fact]
    public void A_package_without_app_folder_is_searched_and_one_without_exe_falls_through()
    {
        var nested = tmp.Write(@"pkg\deeper\bin\Claude.exe", "");
        Assert.Equal(nested, Detection(new ClaudePackage(At("pkg"), "1", "f")).Find()!.Exe);
        var classic = tmp.Write(@"Local\Programs\Claude\Claude.exe", "");
        Directory.CreateDirectory(At("empty"));
        Assert.Equal(classic, Detection(new ClaudePackage(At("empty"), "1", "f")).Find()!.Exe);
    }

    [Fact]
    public void Uninstall_entries_come_first_and_the_newest_app_folder_wins()
    {
        File.SetLastWriteTimeUtc(tmp.Write(@"custom\app-1.0\Claude.exe", ""), new DateTime(2026, 1, 1));
        var newer = tmp.Write(@"custom\app-2.0\Claude.exe", "");
        tmp.Write(@"Local\AnthropicClaude\Claude.exe", "");
        var found = Detection(null, "", At("missing"), At("custom")).Find()!;
        Assert.Equal(new InstallInfo("Classic", newer, "unknown", null, At(@"Roaming\Claude")), found);
    }

    [Fact]
    public void Nothing_installed_is_null() => Assert.Null(Detection().Resolve(Settings, allowCache: true));

    [Fact]
    public void A_saved_path_beats_the_search_and_the_cache_is_read_only_when_allowed()
    {
        var package = new ClaudePackage(At("pkg"), "2", "f");
        tmp.Write(@"pkg\app\Claude.exe", "");
        var cachedExe = tmp.Write(@"old\Claude.exe", "");
        Settings.Set("InstallCache", new JsonObject { ["Kind"] = "Msix", ["Exe"] = cachedExe, ["Version"] = "1", ["AppUserModelId"] = "f!Claude", ["DefaultProfilePath"] = At("data") });
        var before = File.ReadAllBytes(At("settings.json"));

        Assert.Equal("1", Detection(package).Resolve(Settings, allowCache: true)!.Version);
        Assert.Equal("2", Detection(package).Resolve(Settings)!.Version);
        Assert.Equal(before, File.ReadAllBytes(At("settings.json"))); // resolving writes nothing

        var saved = tmp.Write(@"mine\Claude.exe", "");
        Settings.Set("ClaudePath", saved);
        Assert.Equal(("Classic", saved), (Detection(package).Resolve(Settings)!.Kind, Detection(package).Resolve(Settings)!.Exe));
    }

    // reads this computer's package list, changes nothing
    [Fact]
    public void Windows_can_be_asked_about_the_package()
    {
        var system = new WindowsClaudeSystem();
        if (system.Package() is { } package) Assert.True(Directory.Exists(package.InstallLocation));
        Assert.All(system.UninstallLocations(), location => Assert.NotEmpty(location));
    }
}
