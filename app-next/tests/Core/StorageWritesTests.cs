using System.IO.Compression;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

public sealed class StorageWritesTests : IDisposable
{
    private readonly StorageFixture f = new();
    private readonly StorageGuardOptions idle = new();

    public void Dispose() => f.Dispose();

    private LocalArchiveStore Local() => new(f.Store, StorageFixture.Machine, () => f.Now);
    private StorageArchiver Archiver() => new(f.Roots, f.Probes, f.Work);

    [Fact]
    public void ASessionInUseIsNotTouched()
    {
        var session = f.Session();
        StorageSafety Check(StorageGuardOptions options, StorageMachine? machine = null) => StorageGuard.Check(session, options, machine ?? f.Probes);

        Assert.True(Check(idle).Safe);
        Assert.Equal("live", Check(idle, f.Probes with { Locked = _ => true }).State);
        Assert.Equal("live", Check(new(new StorageRunning(CliCwds: [@"D:\p"]))).State);
        Assert.Equal("protected", Check(new(new StorageRunning(Claude: ["work"]))).State);
        f.Now = DateTimeOffset.UtcNow;
        Assert.Equal("recent", Check(idle).State);
        Assert.False(Check(idle).Safe);
        Assert.True(Check(new(IncludeRecent: [session.Key])).Safe);
    }

    [Fact]
    public void ArchiveRemovesOnlyWhatItHoldsAndRestoreBringsItBack()
    {
        var session = f.Session();
        var before = f.Files();
        var extra = Path.Combine(f.Projects, "D--p", StorageFixture.Id, "later.txt");

        var result = Assert.Single(Archiver().Archive([session], Local(), StorageFixture.Machine, idle,
            zipBuilt: _ => File.WriteAllText(extra, "written after the archive")));

        Assert.True(result.Ok, result.Reason);
        Assert.False(File.Exists(f.Transcript));
        Assert.False(File.Exists(f.Meta));
        Assert.Contains("later.txt", Assert.Single(result.Warnings));
        Assert.False(Directory.Exists(f.Work));
        var row = Assert.Single(Local().List());
        Assert.Equal((session.Key, "Fix the build"), (row.Key, row.Title));

        File.Delete(extra);
        var restored = Assert.Single(new StorageRestore(f.Roots, f.Probes).Restore([new(row.Key, row)], Local()));
        Assert.True(restored.Ok, restored.Reason);
        Assert.Equal(before, f.Files());
        Assert.Empty(Local().List());
        Assert.True(File.Exists(result.Path)); // the zip stays
    }

    [Fact]
    public void AStoreThatDamagesTheArchiveKeepsTheOriginal()
    {
        var session = f.Session();
        var before = f.Files();

        var result = Assert.Single(Archiver().Archive([session], Local(), StorageFixture.Machine, idle, placed: path => File.AppendAllText(path, "x")));

        Assert.False(result.Ok);
        Assert.StartsWith("store-verify-failed", result.Reason);
        Assert.Equal(before, f.Files());
        Assert.Empty(Local().List());
        Assert.Empty(Directory.GetFiles(f.Store, "*.zip", SearchOption.AllDirectories));
    }

    [Fact]
    public void ARestoreFromAHostileZipWritesNothing()
    {
        var built = ArchiveFile.Create(f.Session(), f.Work, StorageFixture.Machine, "20260101T000000000", f.Now);
        using (var zip = ZipFile.Open(built.ZipPath, ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry("archive.json")!;
            string text;
            using (var reader = new StreamReader(entry.Open())) text = reader.ReadToEnd();
            var manifest = JsonNode.Parse(text)!;
            manifest["parts"]![0]!["rel"] = @"..\..\evil.jsonl";
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("archive.json").Open());
            writer.Write(manifest.ToJsonString());
        }
        File.Delete(f.Transcript);

        var result = Assert.Single(new StorageRestore(f.Roots, f.Probes).Restore([new("", ZipPath: built.ZipPath)], Local()));

        Assert.False(result.Ok);
        Assert.StartsWith("restore-refused: unsafe path", result.Reason);
        Assert.Empty(result.Restored);
        Assert.False(File.Exists(f.Transcript));
    }

    [Fact]
    public void RestoreRefusesARunningProfileAndKeepsAChangedFile()
    {
        var session = f.Session();
        Archiver().Archive([session], Local(), StorageFixture.Machine, idle);
        var row = Assert.Single(Local().List());
        var restore = new StorageRestore(f.Roots, f.Probes);

        var refused = Assert.Single(restore.Restore([new(row.Key, row)], Local(), new StorageRunning(Claude: ["Work"])));
        Assert.StartsWith("restore-refused: close Work first", refused.Reason);

        f.Temp.Write($@".claude\projects\D--p\{StorageFixture.Id}.jsonl", "newer content");
        Assert.True(Assert.Single(restore.Restore([new(row.Key, row)], Local())).Ok);
        var backup = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(f.Transcript)!, "*.bak-*"));
        Assert.Equal("newer content", File.ReadAllText(backup));
    }

    [Fact]
    public void DeleteGoesToTheRecycleBinOrIsRefused()
    {
        var session = f.Session();
        var before = f.Files();
        f.Bin = new(DriveType.Fixed, false, 1, 1000);

        var refused = Assert.Single(Archiver().Delete([session], idle));
        Assert.StartsWith("recycle-refused", refused.Reason);
        Assert.Equal(before, f.Files());

        f.Bin = new(DriveType.Fixed, false, 0, 1000);
        var gone = Assert.Single(Archiver().Delete([session with { Parts = [session.Parts[0], session.Parts[2]] }], idle));
        Assert.True(gone.Ok, gone.Reason);
        Assert.Equal([f.Transcript, f.Meta], f.Recycled);
    }

    [Fact]
    public void DriveKeepsOnlyEncryptedFilesAndRestoresFromThem()
    {
        var key = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        var drive = new DriveArchiveStore(f.Drive, StorageFixture.Machine, key, retryDelayMs: 5, clock: () => f.Now);
        var session = f.Session();
        var before = f.Files();

        var result = Assert.Single(Archiver().Archive([session], drive, StorageFixture.Machine, idle));

        Assert.True(result.Ok, result.Reason);
        var index = File.ReadAllText(Path.Combine(f.Drive, "archives", StorageFixture.Machine + ".jsonl"));
        Assert.DoesNotContain("Fix the build", index);
        var other = new DriveArchiveStore(f.Drive, "bbbbbbbb-0000-4000-8000-000000000002", key, retryDelayMs: 5);
        Assert.Empty(other.List());
        var row = Assert.Single(other.List(allMachines: true));
        Assert.Equal("Fix the build", row.Title);
        Assert.StartsWith("not-own-machine", Assert.Throws<StorageException>(() => other.Remove(row)).Message);

        Assert.True(Assert.Single(new StorageRestore(f.Roots, f.Probes).Restore([new(row.Key, row)], other)).Ok);
        Assert.Equal(before, f.Files());
        drive.Remove(row);
        Assert.Empty(drive.List());
        Assert.Empty(Directory.GetFiles(f.Drive, "*.enc", SearchOption.AllDirectories));
    }

    [Fact]
    public void TrimInPlaceArchivesFirstAndKeepsTheModifiedTime()
    {
        var session = f.Session();
        var written = File.GetLastWriteTimeUtc(f.Transcript);
        var trimmer = new StorageTrimmer(f.Probes, f.Work);

        var result = Assert.Single(trimmer.Trim([session], Local(), StorageFixture.Machine, inPlace: true, idle));

        Assert.True(result.Ok, result.Reason);
        Assert.Equal(("InPlace", 2), (result.Mode, result.Items));
        Assert.Contains("trimmed; full output in archive claude:", File.ReadAllText(f.Transcript));
        Assert.Contains("Fix the build.", File.ReadAllText(f.Transcript));
        Assert.True(new FileInfo(f.ToolFile).Length < 4000);
        Assert.Equal(written, File.GetLastWriteTimeUtc(f.Transcript));
        Assert.Single(Local().List());
        Assert.Single(Directory.GetFiles(f.Store, "*.trim.json", SearchOption.AllDirectories));
    }

    [Fact]
    public void AReadOnlyCopyLeavesTheSessionAlone()
    {
        var session = f.Session();
        var before = f.Files();

        var result = Assert.Single(new StorageTrimmer(f.Probes, f.Work).Trim([session], Local(), StorageFixture.Machine, inPlace: false, idle));

        Assert.True(result.Ok, result.Reason);
        Assert.Equal(before, f.Files());
        var copy = File.ReadAllText(Assert.Single(Directory.GetFiles(f.Store, "*.trimmed.md", SearchOption.AllDirectories)));
        Assert.Contains("- tool `Bash`: make", copy);
        Assert.Contains("KB trimmed", copy);
    }

    [Fact]
    public void SummarizeNeedsAConfirmationAndArchivesBeforeItSends()
    {
        var session = f.Session();
        var sent = new List<string>();
        var summarizer = new StorageSummarizer(f.Probes, f.Work, ["claude"], (tool, prompt, folder, _) =>
        {
            Assert.Single(Local().List()); // the archive is already there
            Assert.Empty(Directory.GetFileSystemEntries(folder));
            sent.Add($"{tool}: {prompt}");
            return "## Summary\nDone.";
        });

        Assert.Throws<StorageException>(() => summarizer.Summarize([session], Local(), StorageFixture.Machine, confirmed: false, idle));
        Assert.Empty(sent);
        Assert.Equal("claude", Assert.Single(summarizer.Plan([session])).Tool);

        var result = Assert.Single(summarizer.Summarize([session], Local(), StorageFixture.Machine, confirmed: true, idle));

        Assert.True(result.Ok, result.Reason);
        Assert.StartsWith("claude: Summarize", Assert.Single(sent));
        Assert.Contains("Fix the build.", sent[0]);
        Assert.Contains("## Summary\nDone.", File.ReadAllText(result.Path!));
    }

    [Fact]
    public void ARunThatTakesTooLongIsStopped()
    {
        var shell = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var echo = StorageSummarizer.Run(shell, "/c findstr .*", "from stdin", f.Temp.Path, TimeSpan.FromSeconds(30));
        Assert.Equal((0, "from stdin"), (echo.Code, echo.Output.Trim()));
        var timeout = Assert.Throws<StorageException>(() =>
            StorageSummarizer.Run(shell, "/c ping -n 30 127.0.0.1", "", f.Temp.Path, TimeSpan.FromSeconds(1)));
        Assert.StartsWith("summarize-timeout", timeout.Message);
    }

    [Fact]
    public void TheArchiveTargetIsAFullPathOrDrive()
    {
        var settings = new SettingsStore(f.In("settings.json"));
        Assert.Null(ArchiveTargetSetting.Get(settings));
        Assert.Throws<StorageException>(() => ArchiveTargetSetting.Set(settings, "local", "archive"));
        ArchiveTargetSetting.Set(settings, "local", @"D:\Archive\");
        Assert.Equal(new ArchiveTargetSetting("local", @"D:\Archive"), ArchiveTargetSetting.Get(settings));
        ArchiveTargetSetting.Set(settings, "drive");
        Assert.Equal(new ArchiveTargetSetting("drive"), ArchiveTargetSetting.Get(settings));
    }
}
