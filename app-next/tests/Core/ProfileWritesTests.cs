using System.Globalization;

namespace Switcher.Tests.Core;

/// <summary>Plan and apply: what a plan leaves alone, what an apply checks again, and the junction.</summary>
public class ProfileWritesTests
{
    [Fact]
    public void APlanWritesNothingAndApplyChecksAgain()
    {
        using var f = new ProfileWritesFixture();
        var plan = f.Writes.PlanAddAccount();
        Assert.Equal(("would-do", "Account 2", f.At("ClaudeProfile-Account 2")), (plan.Status, plan.Name, plan.Path));
        Assert.False(Directory.Exists(plan.Path));

        Assert.Equal("done", f.Writes.Apply(plan).Status);
        Assert.True(Directory.Exists(plan.Path));
        var again = f.Writes.Apply(plan);
        Assert.Equal(("skipped", "A profile named 'Account 2' already exists."), (again.Status, again.Reason));
        Assert.Equal("not-in-plan", f.Writes.Apply(f.Writes.PlanCreate("Other") with { Path = f.At("elsewhere") }).Reason);
    }

    [Fact]
    public void RenameChangesOnlyTheLabelAndPutsShortcutsBack()
    {
        using var f = new ProfileWritesFixture();
        f.Seed(@"f|ClaudeProfile-Work\config.json");
        f.Settings.Set("OpenLinksIn", "Work");
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("vi-VN");
        try
        {
            Assert.Equal("done", f.Writes.Apply(f.Writes.PlanRename("Work", "Đề án")).Status);
        }
        finally { CultureInfo.CurrentCulture = culture; }

        Assert.True(Directory.Exists(f.At("ClaudeProfile-Work")));
        Assert.Equal(["Work"], f.Shortcuts);
        Assert.Equal([@"Đề án|D:\Desk"], f.Made);
        var written = File.ReadAllBytes(f.Settings.Path);
        Assert.Equal([0xEF, 0xBB, 0xBF], written[..3]);
        Assert.Equal("Work", f.Settings.GetString("OpenLinksIn"));
        Assert.True(File.Exists(f.Settings.Path + ".bak"));
        Assert.Single(Directory.GetFiles(Path.Combine(f.Home, "backups"), "*settings.json*", SearchOption.AllDirectories));
        Assert.Equal("row-gone", f.Writes.PlanRename("Gone", "x").Reason);
    }

    [Fact(DisplayName = "removal is refused while the profile runs or the process list cannot be read")]
    public void RemovalNeedsAClosedProfile()
    {
        using var f = new ProfileWritesFixture();
        f.Seed(@"f|ClaudeProfile-Work\config.json");
        var plan = f.Writes.PlanRemove("Work");
        f.Running.Add(f.At("ClaudeProfile-Work"));
        Assert.Equal("profile-running", f.Writes.Apply(plan).Status);
        f.Running.Clear();
        f.CannotList = true;
        Assert.Equal("cannot-check", f.Writes.Apply(plan).Status);
        Assert.True(File.Exists(f.At(@"ClaudeProfile-Work\config.json")));
        f.Seed(@"f|ClaudeProfiles\Old\config.json");
        Assert.All(f.Writes.MoveLegacy(), r => Assert.Equal("cannot-check", r.Status));
        Assert.True(File.Exists(f.At(@"ClaudeProfiles\Old\config.json")));
    }

    [Fact]
    public void RemovingTakesReadOnlyFilesButNeverWhatAJunctionPointsTo()
    {
        using var f = new ProfileWritesFixture();
        f.Seed(@"f|ClaudeProfiles\Work\config.json");
        f.Seed(@"f|ClaudeProfiles\Work\ro.txt");
        f.Seed(@"f|keep\mine.txt");
        File.SetAttributes(f.At(@"ClaudeProfiles\Work\ro.txt"), FileAttributes.ReadOnly);
        Assert.Equal("done", Assert.Single(f.Writes.MoveLegacy()).Status);
        // the junction left behind resolves to the moved profile
        Assert.True(File.Exists(f.At(@"ClaudeProfiles\Work\config.json")));
        Switcher.Core.Junction.Create(f.At(@"ClaudeProfile-Work\link"), f.At("keep"));

        Assert.Equal("done", f.Writes.Apply(f.Writes.PlanRemove("Work")).Status);
        Assert.False(Directory.Exists(f.At("ClaudeProfile-Work")));
        Assert.False(Directory.Exists(f.At(@"ClaudeProfiles\Work")));
        Assert.True(File.Exists(f.At(@"keep\mine.txt")));
    }

    [Fact]
    public void AMoveWithoutItsJunctionIsStillDoneAndLogged()
    {
        using var f = new ProfileWritesFixture();
        f.Seed(@"f|ClaudeProfiles\Old\config.json");
        var writes = f.Make((_, _) => throw new IOException("no junctions here"));
        Assert.Equal("done", Assert.Single(writes.MoveLegacy()).Status);
        Assert.True(File.Exists(f.At(@"ClaudeProfile-Old\config.json")));
        Assert.Contains("could not leave a junction", Assert.Single(f.Log));
    }
}
