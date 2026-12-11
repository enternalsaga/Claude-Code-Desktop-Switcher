using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The cases of tests\HarnessCodexProfiles.Tests.ps1 and the chat list of HarnessCodexChats.Tests.ps1.</summary>
public sealed class CodexProfilesTests : IDisposable
{
    private readonly CodexFixture fx = new();

    public void Dispose() => fx.Dispose();

    private static JsonNode Golden(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "Codex", name + ".json")))!;

    [Fact]
    public void Profiles_are_listed_with_labels_and_the_window_they_have_open()
    {
        var work = fx.Profiles.Create("Work");
        Directory.CreateDirectory(fx.At(@".codex-profiles\spike1"));
        fx.Settings.Set("Harnesses", JsonNode.Parse("""{"claude":{"Keep":1},"codex":{"Other":2}}"""));
        fx.Profiles.Rename(work, "Office");
        var exe = @"C:\Program Files\WindowsApps\OpenAI.Codex_1_x64__p\app\ChatGPT.exe";
        fx.Processes.Add(new ProcessInfo(10, 1, $"\"{exe}\"", exe));
        fx.Processes.Add(new ProcessInfo(11, 1, $"\"{exe}\" --user-data-dir=\"{work.UserDataDir}\\\"", exe));

        var list = fx.Profiles.Get();

        Assert.Equal(["Default", "Work"], list.Select(p => p.Id));
        Assert.Equal(["Default", "Office"], list.Select(p => p.Name));
        Assert.Equal([10, 11], list.Select(p => p.Pid ?? 0));
        Assert.Equal(fx.At(".codex"), list[0].CodexHome);
        Assert.Equal("spike1", fx.Profiles.Resolve("SPIKE1")!.Id);
        Assert.Equal("Work", fx.Profiles.Resolve("office")!.Id);
        var bag = fx.Settings.Get("Harnesses")!;
        Assert.Equal((1, 2, "Office"), ((int)bag["claude"]!["Keep"]!, (int)bag["codex"]!["Other"]!, (string)bag["codex"]!["Labels"]!["Work"]!));
    }

    [Fact]
    public void Names_are_refused_as_PowerShell_refuses_them()
    {
        fx.Profiles.Create("Work");
        var names = Golden("names").AsArray().Select(n => n!["name"]!.ToString()).ToList();

        ParityAssert.Golden("Codex", "names", names.Select(name => new { name, problem = fx.Profiles.NameProblem(name) }));
    }

    [Fact]
    public void Only_an_idle_extra_profile_is_removed()
    {
        var work = fx.Profiles.Create("Work");
        var locked = fx.Temp.Write(@".codex-profiles\Work\git\object", "x");
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        var exe = @"C:\x\OpenAI.Codex_1\app\ChatGPT.exe";
        fx.Processes.Add(new ProcessInfo(5, 1, $"\"{exe}\" --user-data-dir={work.UserDataDir}", exe));

        Assert.StartsWith("profile-running", Assert.Throws<CodexException>(() => fx.Profiles.Remove(work)).Message);
        Assert.Throws<CodexException>(() => fx.Profiles.Remove(fx.Profiles.Get()[0]));
        fx.Processes.Clear();
        Assert.Contains("outside", Assert.Throws<CodexException>(() => fx.Profiles.Remove(work with { CodexHome = fx.At("elsewhere") })).Message);
        fx.Profiles.Remove(work);
        Assert.False(Directory.Exists(work.CodexHome));
    }

    [Fact]
    public void Launch_and_sign_in_use_the_profiles_home()
    {
        Assert.Throws<CodexException>(() => fx.App.Start(fx.Profiles.Get()[0]));
        fx.Install();
        Assert.Equal("OpenAI.Codex_fake!Codex", fx.App.Find().Aumid);

        Assert.Equal("started", fx.App.Start(fx.Profiles.Get()[0]));
        Assert.Equal(("explorer.exe", @"shell:AppsFolder\OpenAI.Codex_fake!Codex"), (fx.Started[0].File, fx.Started[0].Arguments));

        Assert.Equal("cancelled", fx.App.AddAccount("Second"));
        Assert.False(Directory.Exists(fx.At(@".codex-profiles\Second")));
        fx.SignsIn = true;
        fx.Started.Clear();
        Assert.Equal("started", fx.App.AddAccount("Second"));
        var launch = fx.Started[^1];
        Assert.Equal(fx.At(@".codex-profiles\Second"), launch.Environment!["CODEX_HOME"]);
        Assert.Equal($"--user-data-dir=\"{launch.Environment["CODEX_ELECTRON_USER_DATA_PATH"]}\"", launch.Arguments);
    }

    [Fact]
    public void Chats_are_listed_as_PowerShell_lists_them()
    {
        var profile = fx.ChatHome();
        var golden = Golden("chats");

        var list = CodexChats.List(profile).Select(c => new
        {
            c.ChatId, c.Title, c.Cwd, c.Activity, c.Parent, c.Source, c.ModelProvider,
            rolloutPath = c.RolloutPath.Replace(profile.CodexHome, "{root}"), c.HasRollout,
        });

        ParityAssert.Golden("Codex", "chats", new { sql = golden["sql"], files = golden["files"], list });
        Assert.Equal("Named chat", CodexChats.ThreadRow(profile, "aaaaaaaa-0000-0000-0000-000000000001")!["name"]);
        Assert.Null(CodexChats.ThreadRow(profile, "x' or '1'='1"));
        Assert.Empty(CodexChats.List(profile with { CodexHome = fx.At("nowhere") }));
    }

    [Fact]
    public void The_provider_of_a_home_is_read_as_PowerShell_reads_it()
    {
        var results = Golden("configs").AsArray().Select((c, i) =>
        {
            var text = c!["text"]!.ToString();
            var home = Path.GetDirectoryName(fx.Temp.Write($@"cfg{i}\config.toml", text))!;
            return new
            {
                text, provider = CodexChats.ConfigProvider(home),
                openai = CodexChats.ProviderSupported(home, "OpenAI"), local = CodexChats.ProviderSupported(home, "codex_local_access"),
            };
        }).ToList();

        ParityAssert.Golden("Codex", "configs", results);
    }

    [Fact]
    public void Finding_a_profile_asks_nothing_about_processes()
    {
        using var fx = new CodexFixture();
        var asked = 0;
        var profiles = new CodexProfiles(fx.Temp.Path, fx.Settings, () => { asked++; return new Dictionary<string, int>(); }, new ProfileGuard(fx.Map));
        Directory.CreateDirectory(Path.Combine(profiles.Root, "work"));

        Assert.Equal("work", profiles.Resolve("work")?.Id);
        Assert.Equal(2, profiles.Known().Count);
        profiles.Create("other");
        Assert.Equal(0, asked);
        profiles.Get();
        Assert.Equal(1, asked);
    }
}
