using System.Diagnostics;
using System.Security.Cryptography;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-50B. Real WOF compaction on files of a temp folder (NTFS); nothing outside it is touched.</summary>
public sealed class StorageCompactTests : IDisposable
{
    private const string Key = "claude:one";
    private readonly TempFolder temp = new();
    private readonly string transcript;
    private readonly string tool;
    private StorageRunning running = new();

    private readonly Xunit.Abstractions.ITestOutputHelper output;

    public StorageCompactTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        this.output = output;
        // compressible and well over a cluster
        transcript = temp.Write(@"s\one.jsonl", string.Concat(Enumerable.Repeat("{\"type\":\"user\",\"text\":\"hello hello\"}\n", 8000)));
        tool = temp.Write(@"s\one\tool-results\big.txt", new string('y', 200_000));
        Age(TimeSpan.FromDays(40));
    }

    public void Dispose() => temp.Dispose();

    private string Dir => Path.Combine(temp.Path, "s", "one");

    private void Age(TimeSpan age)
    {
        var then = DateTime.UtcNow - age;
        foreach (var file in Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(file, then);
        foreach (var dir in Directory.GetDirectories(temp.Path, "*", SearchOption.AllDirectories)) Directory.SetLastWriteTimeUtc(dir, then);
    }

    private StorageSession Session() => new(Key, "claude", "one", "One", null, null, 0,
        [new("transcript", transcript, "file"), new("cli-dir", Dir, "dir")], [new("Work", "Work")]);

    private StorageCompact Compact(Func<string, string>? fileSystem = null) => new(
        new StorageMachine(StorageGuard.IsLocked, _ => null, _ => throw new InvalidOperationException("nothing is deleted")), fileSystem);

    private StorageGuardOptions Options() => new(running);

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private long Disk() => StorageCompact.DiskBytes(transcript) + StorageCompact.DiskBytes(tool);

    private void Untouched()
    {
        Assert.False(StorageCompact.IsCompacted(transcript));
        Assert.False(StorageCompact.IsCompacted(tool));
    }

    [Fact]
    public void CompactAndUncompactKeepTheBytesAndTheTimes()
    {
        var (sha1, sha2, time) = (Sha(transcript), Sha(tool), File.GetLastWriteTimeUtc(transcript));
        var full = Disk();

        var packed = Compact().Compact([Session()], Options());
        output.WriteLine($"round trip: {packed.BeforeBytes} -> {packed.AfterBytes} bytes on disk");

        Assert.Empty(packed.Skipped);
        Assert.Equal(full, packed.BeforeBytes);
        Assert.Equal(Disk(), packed.AfterBytes);
        Assert.True(packed.AfterBytes < packed.BeforeBytes / 4, $"{packed.BeforeBytes} -> {packed.AfterBytes}");
        Assert.True(StorageCompact.IsCompacted(transcript));
        Assert.True(StorageCompact.IsCompacted(tool));
        Assert.Equal(sha1, Sha(transcript));
        Assert.Equal(sha2, Sha(tool));
        Assert.Equal(time, File.GetLastWriteTimeUtc(transcript));

        var back = Compact().Uncompact([Session()], Options());

        Assert.Empty(back.Skipped);
        Assert.Equal(packed.AfterBytes, back.BeforeBytes);
        Assert.Equal(full, back.AfterBytes);
        Untouched();
        Assert.Equal(sha1, Sha(transcript));
        Assert.Equal(sha2, Sha(tool));
        Assert.Equal(time, File.GetLastWriteTimeUtc(transcript));
    }

    [Fact]
    public void AUnitUsedInTheLast30DaysIsSkippedButCanBeUncompacted()
    {
        File.SetLastWriteTimeUtc(tool, DateTime.UtcNow.AddDays(-29));

        var result = Compact().Compact([Session()], Options());

        Assert.Equal([new CompactSkip(transcript, "recent")], result.Skipped);
        Untouched();

        Age(TimeSpan.FromDays(40));
        Compact().Compact([Session()], Options());
        Age(TimeSpan.Zero);

        Assert.Empty(Compact().Uncompact([Session()], Options()).Skipped);
        Untouched();
    }

    [Fact]
    public void ARecentFolderCountsToo()
    {
        Directory.SetLastWriteTimeUtc(Dir, DateTime.UtcNow);
        Assert.Equal("recent", Assert.Single(Compact().Compact([Session()], Options()).Skipped).Reason);
    }

    [Fact]
    public void AFileHeldOpenSkipsTheWholeUnit()
    {
        using var held = new FileStream(tool, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal("locked", Assert.Single(Compact().Compact([Session()], Options()).Skipped).Reason);
        Assert.False(StorageCompact.IsCompacted(transcript));
    }

    [Theory]
    [InlineData("auth.json")]
    [InlineData(".credentials.json")]
    [InlineData("state.sqlite")]
    [InlineData("x.db-wal")]
    [InlineData("history.jsonl")]
    public void AForbiddenNameRefusesTheUnit(string name)
    {
        temp.Write(@"s\one\" + name, "secret");
        Age(TimeSpan.FromDays(40));
        Assert.Equal("forbidden_file", Assert.Single(Compact().Compact([Session()], Options()).Skipped).Reason);
        Untouched();
    }

    [Fact]
    public void AJunctionRefusesTheUnit()
    {
        var outside = temp.Write(@"outside\keep.txt", new string('k', 100_000));
        var link = Path.Combine(Dir, "linked");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.GetDirectoryName(outside)}\"") { CreateNoWindow = true })!)
            mklink.WaitForExit();
        try
        {
            Age(TimeSpan.FromDays(40));
            Assert.Equal("reparse_point", Assert.Single(Compact().Compact([Session()], Options()).Skipped).Reason);
            Untouched();
            Assert.False(StorageCompact.IsCompacted(outside));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void ARunningProfileIsNotTouched()
    {
        running = new(Claude: ["Work"]);
        Assert.Contains("Close Work", Assert.Single(Compact().Compact([Session()], Options()).Skipped).Reason);
        Untouched();
    }

    [Fact]
    public void AnyOtherFileSystemIsRefused()
    {
        var error = Assert.Throws<StorageException>(() => Compact(_ => "exFAT").Compact([Session()], Options()));
        Assert.StartsWith("not_ntfs", error.Message);
        Assert.Throws<StorageException>(() => Compact(_ => "").Preview([Session()], Options()));
        Untouched();
    }

    [Fact]
    public void ThePreviewCountsAndWritesNothing()
    {
        var logical = new FileInfo(transcript).Length + new FileInfo(tool).Length;
        var idle = Compact().Preview([Session()], Options());
        Assert.Equal((1, logical, Disk(), 0, 0), (idle.Chats, idle.LogicalBytes, idle.DiskBytes, idle.Recent, idle.Locked));
        Assert.Equal([Key], idle.Ready);
        Untouched();

        using (new FileStream(tool, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(1, Compact().Preview([Session()], Options()).Locked);
        Age(TimeSpan.Zero);
        var recent = Compact().Preview([Session()], Options());
        Assert.Equal((1, 1), (recent.Chats, recent.Recent));
        Assert.Empty(recent.Ready);
    }
}
