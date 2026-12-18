using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>UI-59: is a source newer than the build the app runs from? Temp folders only.</summary>
public sealed class BuildFreshnessTests : IDisposable
{
    private static readonly DateTime Old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), Built = new(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
        New = new(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc);

    private readonly TempFolder temp = new();
    private string Stamp => Path.Combine(temp.Path, @"host\bin\Release\built.stamp");

    public BuildFreshnessTests()
    {
        foreach (var folder in new[] { "host", "core", @"ui\src", @"host\bin\Release" }) Directory.CreateDirectory(Path.Combine(temp.Path, folder));
        File.WriteAllText(Stamp, "");
        File.SetLastWriteTimeUtc(Stamp, Built);
        temp.Write("Directory.Build.targets", "");
        temp.Write(@"host\Program.cs", "");
        Everything(Old);
    }

    public void Dispose() => temp.Dispose();

    // every source and folder (not the stamp) gets one time
    private void Everything(DateTime time)
    {
        foreach (var entry in Directory.GetFileSystemEntries(temp.Path, "*", SearchOption.AllDirectories))
        {
            if (entry == Stamp) continue;
            if (Directory.Exists(entry)) Directory.SetLastWriteTimeUtc(entry, time);
            else File.SetLastWriteTimeUtc(entry, time);
        }
        Directory.SetLastWriteTimeUtc(temp.Path, time);
    }

    [Fact]
    public void A_build_with_no_newer_source_is_not_stale() => Assert.False(BuildFreshness.IsStale(temp.Path, Stamp));

    [Theory]
    [InlineData(@"host\Program.cs")]
    [InlineData(@"core\deep\A.cs")]
    [InlineData(@"ui\src\app.tsx")]
    [InlineData(@"ui\index.html")]
    [InlineData(@"ui\vite.config.ts")]
    [InlineData(@"ui\package.json")]
    [InlineData(@"ui\tsconfig.json")]
    [InlineData("Directory.Build.targets")]
    public void A_newer_file_that_goes_into_the_build_makes_it_stale(string changed)
    {
        var file = temp.Write(changed, "");
        File.SetLastWriteTimeUtc(file, New);

        Assert.True(BuildFreshness.IsStale(temp.Path, Stamp));
    }

    [Fact]
    public void A_deleted_file_shows_on_its_folder()
    {
        File.Delete(Path.Combine(temp.Path, @"host\Program.cs"));
        Directory.SetLastWriteTimeUtc(Path.Combine(temp.Path, "host"), New);

        Assert.True(BuildFreshness.IsStale(temp.Path, Stamp));
    }

    [Fact]
    public void Build_output_is_no_source()
    {
        var output = new[] { temp.Write(@"host\bin\out.dll", ""), temp.Write(@"core\obj\gen.cs", ""), temp.Write(@"core\deep\obj\gen.cs", "") };
        // making them touched the folders above: everything is old again, and only the output is new
        Everything(Old);
        foreach (var file in output) File.SetLastWriteTimeUtc(file, New);
        foreach (var folder in new[] { @"host\bin", @"core\obj", @"core\deep\obj" }) Directory.SetLastWriteTimeUtc(Path.Combine(temp.Path, folder), New);

        Assert.False(BuildFreshness.IsStale(temp.Path, Stamp));
    }

    [Fact]
    public void Without_a_stamp_there_is_nothing_to_say()
    {
        File.SetLastWriteTimeUtc(temp.Write(@"host\Program.cs", ""), New);
        File.Delete(Stamp);

        Assert.False(BuildFreshness.IsStale(temp.Path, Stamp));
    }

    [Fact]
    public void An_unreadable_tree_says_nothing()
    {
        Directory.Delete(Path.Combine(temp.Path, "core"));
        Directory.Delete(Path.Combine(temp.Path, "ui"), recursive: true);

        Assert.False(BuildFreshness.IsStale(temp.Path, Stamp));
    }

    [Fact]
    public void The_stamp_lies_beside_the_folder_the_exe_runs_from()
    {
        Assert.Equal(Path.Combine(temp.Path, @"host\bin\Release\built.stamp"),
            BuildFreshness.StampPath(Path.Combine(temp.Path, @"host\bin\Release\net10.0-windows10.0.19041.0") + Path.DirectorySeparatorChar));
    }
}
