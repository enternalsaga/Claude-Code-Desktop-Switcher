using Switcher.Core;

namespace Switcher.Tests.Core;

public class ProfileStoreTests
{
    [Fact]
    public void ListsDefaultAndTheProfilesWithTheirLabelsAndStoreFolders()
    {
        using var temp = new TempFolder();
        var local = Path.Combine(temp.Path, "Local");
        const string package = @"Packages\Claude_test\LocalCache";
        foreach (var d in new[]
                 {
                     package + @"\Roaming\Claude", @"ClaudeProfile-Work", package + @"\Local\ClaudeProfile-Work\claude-code-sessions",
                     @"ClaudeProfiles\Old", @"ClaudeProfiles\.switcher", @"Claude-Data\Claude_test\claude-code-sessions",
                 }) Directory.CreateDirectory(Path.Combine(local, d));
        temp.Write(@"Local\ClaudeProfiles\settings.json", "{\"Labels\":{\"work\":\"Đề án\",\"Default\":\"Main\"}}");

        var list = new ProfileStore(local, Path.Combine(temp.Path, "Roaming")).List();

        Assert.Equal(["Default", "Old", "Work"], list.Select(p => p.Id));
        Assert.Equal(["Main", "Old", "Đề án"], list.Select(p => p.Name));
        Assert.Equal(Path.Combine(local, @"Claude-Data\Claude_test\claude-code-sessions"), list[0].SessionRoot);
        Assert.Equal(Path.Combine(local, @"ClaudeProfiles\Old"), list[1].Path);
        var work = list[2];
        Assert.Equal(Path.Combine(local, package, @"Local\ClaudeProfile-Work\claude-code-sessions"), work.SessionRoot);
        Assert.Contains(Path.Combine(local, package, @"Local\ClaudeProfile-Work"), work.UsageDirs);
    }
}
