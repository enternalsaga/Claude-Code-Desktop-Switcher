using System.IO.Compression;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-50C: what DiskAtlas's archive.py guards and our zip did not.</summary>
public sealed class StorageArchiveGapsTests : IDisposable
{
    private readonly StorageFixture f = new();
    private readonly StorageGuardOptions idle = new();

    public void Dispose() => f.Dispose();

    private LocalArchiveStore Local() => new(f.Store, StorageFixture.Machine, () => f.Now);
    private DriveArchiveStore Drive() => new(f.Drive, StorageFixture.Machine, Enumerable.Range(0, 64).Select(i => (byte)i).ToArray(),
        retryDelayMs: 5, clock: () => f.Now);

    // the bytes of the files an archive of the fixture session holds
    private long Logical() => new[] { f.Transcript, f.ToolFile, f.Meta }.Sum(p => new FileInfo(p).Length);

    [Theory]
    [InlineData("scratch", false)]
    [InlineData("store", false)]
    [InlineData("drive", true)]
    public void TooLittleFreeSpaceWritesNothing(string full, bool drive)
    {
        var session = f.Session();
        var before = f.Files();
        var need = (Logical() + 3) / 4;
        IArchiveStore store = drive ? Drive() : Local();
        var archiver = new StorageArchiver(f.Roots, f.Probes, f.Work,
            folder => folder.StartsWith(f.In(full), StringComparison.OrdinalIgnoreCase) ? need - 1 : need);

        var result = Assert.Single(archiver.Archive([session], store, StorageFixture.Machine, idle));

        Assert.False(result.Ok);
        Assert.StartsWith("archive-low-space: ", result.Reason);
        Assert.Contains(f.In(full), result.Reason);
        Assert.Equal(before, f.Files());
        Assert.False(Directory.Exists(f.Work));
        Assert.Empty(store.List());
    }

    // already guarded by StorageRemover.AssertUnchanged: size and time against the manifest, the sha when the time differs
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChatChangedWhileArchivingIsKept(bool sameSize)
    {
        var session = f.Session();
        SortedDictionary<string, string>? changed = null;

        var result = Assert.Single(new StorageArchiver(f.Roots, f.Probes, f.Work).Archive([session], Local(), StorageFixture.Machine, idle,
            zipBuilt: _ =>
            {
                var text = File.ReadAllText(f.Transcript);
                File.WriteAllText(f.Transcript, sameSize ? text.Replace("Fix the build.", "Fix the tests.") : text + "one more line\n");
                File.SetLastWriteTimeUtc(f.Transcript, File.GetLastWriteTimeUtc(f.Transcript).AddSeconds(2));
                changed = f.Files();
            }));

        Assert.True(result.Ok, result.Reason);
        Assert.Contains("changed after it was archived", Assert.Single(result.Warnings));
        Assert.Equal(changed, f.Files());
    }

    [Fact]
    public void OnlyOurOwnTempZipsOfTheWorkFolderAreRemoved()
    {
        const string Zip = "claude_11111111-2222-3333-4444-555555555555.20260101T000000000.harchive.zip";
        const string Guid32 = "0123456789abcdef0123456789abcdef";
        var stale = f.Temp.Write($@"scratch\{Zip}.tmp-{Guid32}", "half a zip");
        string[] kept =
        [
            f.Temp.Write($@"scratch\{Zip}", "a zip"), f.Temp.Write($@"scratch\{Zip}.tmp-1234", "not our name"),
            f.Temp.Write($@"scratch\notes.zip.tmp-{Guid32}", "not ours"), f.Temp.Write($@"scratch\{Zip}.tmp-{Guid32}.bak", "not ours"),
            f.Temp.Write($@"scratch\sub\{Zip}.tmp-{Guid32}", "not in the work folder itself"), f.Temp.Write($@"store\{Zip}.tmp-{Guid32}", "another folder"),
        ];

        Assert.Equal(1, ArchiveFile.RemoveStaleTemps(f.Work));

        Assert.False(File.Exists(stale));
        Assert.All(kept, path => Assert.True(File.Exists(path), path));
        Assert.Equal(0, ArchiveFile.RemoveStaleTemps(f.In("no-such-folder")));
    }

    [Fact]
    public void ATempZipInUseStays()
    {
        var path = f.Temp.Write(@"scratch\claude_a.20260101T000000000.harchive.zip.tmp-0123456789abcdef0123456789abcdef", "being written");
        using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(0, ArchiveFile.RemoveStaleTemps(f.Work));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void AnArchiveOfGeminiCliIsNotRestored()
    {
        var built = ArchiveFile.Create(f.Session(), f.Work, StorageFixture.Machine, "20260101T000000000", f.Now);

        var refused = Assert.Throws<StorageException>(() => new StorageRestore(f.Roots, f.Probes)
            .Plan(built.Manifest with { Harness = "gemini" }, new Dictionary<string, string>(), new StorageRunning()));

        Assert.Equal("restore-refused: Gemini CLI is no longer supported.", refused.Message);
    }

    [Fact]
    public void TheZipIsPackedHarderThanFastest()
    {
        var session = f.Session();
        var random = new Random(1);
        var words = new[] { "build", "profile", "session", "archive", "restore", "folder", "chat", "error", "test", "file" };
        File.WriteAllLines(f.Transcript, Enumerable.Range(0, 4000).Select(i => "{\"type\":\"user\",\"n\":" + i + ",\"text\":\""
            + string.Join(' ', Enumerable.Range(0, 30).Select(_ => words[random.Next(words.Length)])) + "\"}"));

        var built = ArchiveFile.Create(session, f.Work, StorageFixture.Machine, "20260101T000000000", f.Now);

        long fastest;
        using (var memory = new MemoryStream())
        {
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            using (var target = zip.CreateEntry("files/0001", CompressionLevel.Fastest).Open())
                target.Write(File.ReadAllBytes(f.Transcript));
            memory.Position = 0;
            using var read = new ZipArchive(memory, ZipArchiveMode.Read);
            fastest = read.Entries[0].CompressedLength;
        }
        using var packed = ZipFile.OpenRead(built.ZipPath);
        var entry = packed.GetEntry(built.Manifest.Parts.Single(p => p.Role == "transcript").Entry)!;
        Assert.True(entry.CompressedLength < fastest * 0.9, $"{entry.CompressedLength} against {fastest} at Fastest");
    }

    // the archives made before UI-50C
    [Fact]
    public void AZipPackedAtFastestStillReads()
    {
        var built = ArchiveFile.Create(f.Session(), f.Work, StorageFixture.Machine, "20260101T000000000", f.Now);
        var old = f.In("old.harchive.zip");
        using (var source = ZipFile.OpenRead(built.ZipPath))
        using (var target = ZipFile.Open(old, ZipArchiveMode.Create))
            foreach (var entry in source.Entries)
            {
                using var from = entry.Open();
                using var to = target.CreateEntry(entry.FullName, CompressionLevel.Fastest).Open();
                from.CopyTo(to);
            }

        var read = ArchiveFile.Read(old);

        Assert.True(read.Verified, read.Reason);
        Assert.Equal(built.Manifest.Parts, read.Manifest!.Parts);
    }

    [Fact]
    public void AQuarterOfTheChatFreeIsEnough()
    {
        var session = f.Session();
        var need = (Logical() + 3) / 4;

        var result = Assert.Single(new StorageArchiver(f.Roots, f.Probes, f.Work, _ => need)
            .Archive([session], Local(), StorageFixture.Machine, idle));

        Assert.True(result.Ok, result.Reason);
        Assert.False(File.Exists(f.Transcript));
    }
}
