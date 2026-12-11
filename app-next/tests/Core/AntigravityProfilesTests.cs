using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Isolated Antigravity profiles in a temp user folder, with made-up process lists: nothing is started.</summary>
public sealed class AntigravityProfilesTests : IDisposable
{
    private readonly AntigravityFixture fx = new();
    private readonly SettingsStore settings;
    private readonly AgyProfiles profiles;

    public AntigravityProfilesTests()
    {
        settings = new SettingsStore(fx.At("settings.json"));
        profiles = new AgyProfiles(fx.At("Programs"), fx.At("user"), settings, exe => fx.Map.AntigravityProfiles(exe, fresh: true), _ => "1.2.3");
        fx.Temp.Write(@"Programs\Antigravity\Antigravity.exe", "");
        fx.Temp.Write(@"Programs\Antigravity IDE\Antigravity IDE.exe", "");
        // across the boundary of the first chunk read
        Server(new string('x', (1 << 20) - 10) + "AGY_CLI_FORCE_FILE_TOKEN_STORAGE" + "tail");
        Directory.CreateDirectory(fx.At("user"));
    }

    public void Dispose() => fx.Dispose();

    private void Server(string content) => fx.Temp.Write(@"Programs\Antigravity\resources\bin\language_server.exe", content);

    private string In(string relative) => Path.Combine(profiles.Root, relative);

    private void Run(int id, string? userDataDir) => fx.Processes.Add(new(id, 1,
        userDataDir is null ? "Antigravity.exe" : $"Antigravity.exe --user-data-dir=\"{userDataDir}\"", fx.AppExe));

    private static void Junction(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true })!)
            mklink.WaitForExit();
        Assert.True(new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    [Fact]
    public void TheListHasTheAppsAndEachWholeProfile()
    {
        var work = profiles.Create("Work");
        Directory.CreateDirectory(In(@"Half\home"));
        Directory.CreateDirectory(In(@"spike-1\home"));
        Directory.CreateDirectory(In(@"spike-1\electron"));
        Run(5, null);
        Run(9, work.UserDataDir);

        var list = profiles.Get();

        Assert.Equal(["app", "ide", "Work"], list.Select(p => p.Id));
        Assert.Equal([("app", true), ("ide", true), ("app", false)], list.Select(p => (p.Kind, p.IsDefault)));
        Assert.Equal([5, null, 9], list.Select(p => p.Pid));
        Assert.Equal(In(@"Work\home\.gemini\antigravity"), list[2].DataDir);
        Assert.Equal((In(@"Work\home"), In(@"Work\electron")), (list[2].IsolatedHome, list[2].UserDataDir));
        Assert.Contains(profiles.Get(includeTest: true), p => p.Id == "spike-1");
        Assert.Equal("Work", profiles.Resolve("work")!.Id);
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("a/b", "cannot contain")]
    [InlineData(".hidden", "start with a dot")]
    [InlineData("trail ", "end with a dot or space")]
    [InlineData("con", "reserved name on Windows")]
    [InlineData("12345678901234567890123456789012345678901", "too long")]
    [InlineData("Spike2", "test profiles")]
    [InlineData("APP", "reserved name")]
    [InlineData("ide", "reserved name")]
    [InlineData("antigravity ide", "already exists")]
    [InlineData("WORK", "already exists")]
    [InlineData("Home account", "already exists")]
    public void ANameThatCannotBeUsedCreatesNothing(string name, string why)
    {
        profiles.Rename(profiles.Create("Work"), "Home account");

        Assert.Contains(why, profiles.NameProblem(name));
        Assert.Contains(why, Assert.Throws<AgyException>(() => profiles.Create(name)).Message);
        Assert.Equal(["Work"], Directory.GetDirectories(profiles.Root).Select(Path.GetFileName));
    }

    [Fact]
    public void ALabelIsKeptBesideTheOtherHarnesses()
    {
        settings.Set("Harnesses", JsonNode.Parse("""{"codex":{"Labels":{"x":"y"}},"antigravity":{"Other":1}}""")!);
        var work = profiles.Create("Work");

        profiles.Rename(work, "Second");
        profiles.Rename(profiles.Resolve("app")!, "Main");

        Assert.Equal(["Main", "Antigravity IDE", "Second"], profiles.Get().Select(p => p.Name));
        Assert.Equal("Work", profiles.Resolve("Second")!.Id);
        var bag = settings.Get("Harnesses")!;
        Assert.Equal("y", bag["codex"]!["Labels"]!["x"]!.ToString());
        Assert.Equal("1", bag["antigravity"]!["Other"]!.ToString());
        Assert.Throws<AgyException>(() => profiles.Rename(profiles.Resolve("ide")!, "Editor"));
    }

    [Fact]
    public void CreateNeedsAnInstallThatKeepsTheSignInApart()
    {
        Server("an older language server");

        Assert.Contains("cannot keep a second account", Assert.Throws<AgyException>(() => profiles.Create("Work")).Message);
        Assert.False(Directory.Exists(profiles.Root));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Work")]
    [InlineData(@"Work\home")]
    [InlineData(@"Work\home\.gemini")]
    [InlineData(@"Work\home\.gemini\antigravity\conversations")]
    [InlineData(@"Work\home\.gemini\antigravity\brain\0001")]
    public void AJunctionAnywhereOnThePathIsRefused(string linked)
    {
        var sentinel = fx.Temp.Write(@"outside\keep.txt", "keep");
        var link = linked.Length == 0 ? profiles.Root : In(linked);
        Junction(link, fx.At("outside"));
        try
        {
            Assert.Throws<AgyException>(() => AgyPaths.Check(profiles.Root, Path.Combine(link, "keep.txt")));
            Assert.Throws<AgyException>(() => AgyPaths.Check(profiles.Root, link));
            if (linked.Length < @"Work\home\.gemini".Length) Assert.Throws<AgyException>(() => profiles.Create("Work"));
            Assert.Equal("keep", File.ReadAllText(sentinel));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void APathOutsideTheRootOrNotYetThere()
    {
        Assert.Throws<AgyException>(() => AgyPaths.Check(profiles.Root, In(@"..\other")));
        Assert.Throws<AgyException>(() => AgyPaths.Check(profiles.Root, profiles.Root + "-more"));
        AgyPaths.Check(profiles.Root, In(@"Work\home\new\file.db"));
    }

    [Fact]
    public void ProfilesInsideOneAnotherAreRefused()
    {
        var work = profiles.Create("Work");
        var inner = work with { Id = "Inner", IsolatedHome = Path.Combine(work.IsolatedHome!, "sub"), UserDataDir = null };

        AgyPaths.CheckOverlaps([work, profiles.Create("Home")]);
        Assert.Throws<AgyException>(() => AgyPaths.CheckOverlaps([work, inner]));
    }

    [Fact]
    public void RemoveDeletesOnlyThatProfileAndFollowsNoJunction()
    {
        var sentinel = fx.Temp.Write(@"outside\keep.txt", "keep");
        var work = profiles.Create("Work");
        profiles.Create("Home");
        profiles.Rename(work, "Second");
        var locked = fx.Temp.Write(@"user\.agy-profiles\Work\home\.gemini\antigravity\brain\a.txt", "x");
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        Junction(In(@"Work\home\.gemini\antigravity\brain\linked"), fx.At("outside"));

        profiles.Remove(work, fx.Guard);

        Assert.False(Directory.Exists(In("Work")));
        Assert.True(Directory.Exists(In(@"Home\home")));
        Assert.Equal("keep", File.ReadAllText(sentinel));
        Assert.DoesNotContain("Second", settings.Get("Harnesses")!.ToJsonString());
    }

    [Fact]
    public void RemoveIsRefusedForTheAppsAndForAProfileThatMayRun()
    {
        var work = profiles.Create("Work");
        foreach (var id in new[] { "app", "ide" })
            Assert.Throws<AgyException>(() => profiles.Remove(profiles.Resolve(id)!, fx.Guard));

        Run(9, work.UserDataDir);
        Assert.Contains("is running", Assert.Throws<AgyException>(() => profiles.Remove(work, fx.Guard)).Message);

        fx.Processes.Clear();
        fx.Processes.Add(new(7, 1, null, fx.AppExe));
        Assert.Contains("could not be checked", Assert.Throws<AgyException>(() => profiles.Remove(work, fx.Guard)).Message);
        Assert.True(Directory.Exists(In(@"Work\home")));
    }

    [Fact]
    public void ARemoveOfALinkedHomeIsRefused()
    {
        var sentinel = fx.Temp.Write(@"outside\keep.txt", "keep");
        var work = profiles.Create("Work");
        Directory.Delete(work.IsolatedHome!);
        Junction(work.IsolatedHome!, fx.At("outside"));
        try
        {
            Assert.Throws<AgyException>(() => profiles.Remove(work, fx.Guard));
            Assert.Equal("keep", File.ReadAllText(sentinel));
        }
        finally { Directory.Delete(work.IsolatedHome!); }
    }
}
