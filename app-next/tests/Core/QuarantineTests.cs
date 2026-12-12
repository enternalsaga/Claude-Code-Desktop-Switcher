using System.Diagnostics;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-48: the quarantine over a temp root with a fake clock. No real quarantine root is ever touched.</summary>
public sealed class QuarantineTests : IDisposable
{
    private readonly StorageFixture f = new();
    private readonly List<string> log = [];
    private readonly List<string> cloud = [];
    private DateTimeOffset now = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
    private Func<string, ulong?> serial = QuarantineStore.VolumeSerialOf;

    public void Dispose()
    {
        // the fixture deletes what it can reach by the normal API; read-only and long files first
        foreach (var file in Directory.GetFiles(@"\\?\" + f.Temp.Path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            File.SetAttributes(file, FileAttributes.Normal);
        f.Dispose();
    }

    private string Root => f.In("q", QuarantineStore.FolderName);

    private QuarantineStore Store() => new(new(_ => Root, () => [Root], path => serial(path), () => cloud, () => now, log.Add));

    private StorageMachine Machine(QuarantineStore store) => f.Probes with
    {
        Recycle = path =>
        {
            f.Recycled.Add(path);
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else File.Delete(path);
        },
        Quarantine = store,
    };

    // the fixture's chat with a file whose full path is over the limit of the Recycle Bin
    private StorageSession LongSession()
    {
        var session = f.Session();
        var folder = Path.Combine(f.Projects, "D--p", StorageFixture.Id);
        var deep = Path.Combine(folder, new string('d', 120), new string('e', 120));
        Directory.CreateDirectory(deep);
        File.WriteAllText(Path.Combine(deep, "custom-title.json"), "{}");
        return session;
    }

    private StorageResult Delete(QuarantineStore store, StorageSession session) =>
        Assert.Single(new StorageArchiver(f.Roots, Machine(store), f.Work).Delete([session], new()));

    private SortedDictionary<string, string> Tree() => f.Files();

    private static string NewFile(string path, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static void Junction(string link, string target)
    {
        using var run = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        run.WaitForExit();
        Assert.True(Directory.Exists(link));
    }

    [Fact]
    public void ALongPathTakesTheWholeChatIntoOneGroupWithTheManifestOfD51()
    {
        var store = Store();
        var session = LongSession();

        var result = Delete(store, session);

        Assert.True(result.Ok, result.Reason);
        Assert.Equal($"Quarantined until {now.AddDays(14).ToLocalTime():yyyy-MM-dd}.", result.Reason);
        Assert.Empty(f.Recycled);
        Assert.All(session.Parts, p => Assert.False(File.Exists(p.Path) || Directory.Exists(p.Path)));
        Assert.True(new DirectoryInfo(Root).Attributes.HasFlag(FileAttributes.Hidden));
        var entries = store.Entries();
        Assert.Equal(3, entries.Count);
        Assert.Single(entries.Select(e => e.Group).Distinct());
        foreach (var e in entries)
        {
            var m = e.Manifest;
            Assert.Equal((1, "sessionjanus", "Fix the build"), ((int)m["schema"]!, (string)m["source"]!, (string)m["label"]!));
            Assert.Equal((now.ToUnixTimeSeconds(), now.AddDays(14).ToUnixTimeSeconds()), ((long)m["quarantinedAt"]!, (long)m["purgeAfter"]!));
            Assert.StartsWith("sj-", (string)m["runId"]!);
            Assert.Equal(Path.GetFileName(e.RunDir), (string)m["runId"]!);
            Assert.Equal(QuarantineStore.VolumeSerialOf(Root), (ulong?)m["volumeSerial"]!);
            Assert.Contains(session.Parts, p => p.Path.Equals((string)m["originalPath"]!, StringComparison.OrdinalIgnoreCase));
            Assert.True((long)m["bytes"]! > 0);
        }
        // only the folder with the deep file has paths of 260 and more
        var dir = Assert.Single(entries, e => (int)e.Manifest["longCount"]! > 0);
        Assert.EndsWith(StorageFixture.Id, dir.OriginalPath);
    }

    [Fact]
    public void AMixedRunSendsTheOtherChatsToTheRecycleBin()
    {
        var store = Store();
        var longOne = LongSession();
        var plain = NewFile(Path.Combine(f.Projects, "D--p", "short.jsonl"));
        var other = longOne with { Key = "claude:short", Id = "short", Title = "Short", Parts = [new StoragePart("transcript", plain, "file", 1)], Profiles = [] };

        var results = new StorageArchiver(f.Roots, Machine(store), f.Work).Delete([longOne, other], new());

        Assert.All(results, r => Assert.True(r.Ok, r.Reason));
        Assert.Equal([plain], f.Recycled);
        Assert.Equal("", results[1].Reason);
        Assert.Equal("Fix the build", Assert.Single(store.Groups()).Label);
    }

    [Theory]
    [InlineData("volume")]
    [InlineData("cloud")]
    [InlineData("junction-inside")]
    [InlineData("junction-parent")]
    [InlineData("drive")]
    public void WhatCannotBeQuarantinedIsRefusedAndNothingMoves(string why)
    {
        var store = Store();
        var session = LongSession();
        var folder = session.Parts[1].Path;
        var expected = why;
        switch (why)
        {
            case "volume":
                // the chat on one volume, whatever holds the root on another
                serial = path => path.StartsWith(f.In(".claude"), StringComparison.OrdinalIgnoreCase) || path.StartsWith(f.SessionRoot, StringComparison.OrdinalIgnoreCase) ? 1UL : 2UL;
                expected = "is not on the volume of";
                break;
            case "cloud":
                cloud.Add(f.In(".claude"));
                expected = "OneDrive";
                break;
            case "junction-inside":
                var target = f.In("elsewhere");
                Directory.CreateDirectory(target);
                Junction(Path.Combine(folder, "link"), target);
                expected = "junction or link";
                break;
            case "junction-parent":
                // the projects folder reached through a junction
                var real = f.In("real-claude");
                Directory.Move(f.In(".claude"), real);
                Junction(f.In(".claude"), real);
                expected = "junction or link";
                break;
            default:
                f.Bin = new(DriveType.Network, false, 0, 1000);
                expected = "is not a fixed drive";
                break;
        }
        var before = Tree();

        var result = Delete(store, session);

        Assert.False(result.Ok);
        Assert.Contains(expected, result.Reason);
        Assert.Equal(before, Tree());
        Assert.Empty(store.Entries());
        Assert.Empty(f.Recycled);
    }

    [Fact]
    public void AnOpenFileRollsTheWholeGroupBack()
    {
        var store = Store();
        var session = LongSession();
        var before = Tree();

        // the transcript moves first; a handle inside the folder then stops the second rename
        StorageResult result;
        using (new FileStream(f.ToolFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            result = Delete(store, session);

        Assert.False(result.Ok);
        Assert.Contains("inUse", result.Reason);
        Assert.Equal(before, Tree());
        Assert.Empty(store.Entries());
        Assert.Empty(Directory.GetDirectories(Root));
    }

    [Fact]
    public void RestorePutsTheWholeGroupBack()
    {
        var store = Store();
        var session = LongSession();
        var before = Tree();
        Assert.True(Delete(store, session).Ok);

        store.Restore(Assert.Single(store.Groups()).Id, _ => null);

        Assert.Equal(before, Tree());
        Assert.Empty(store.Entries());
        Assert.Empty(Directory.GetDirectories(Root));
    }

    [Theory]
    [InlineData("exists")]
    [InlineData("parent-gone")]
    [InlineData("profile-open")]
    public void RestoreIsRefusedAsAWholeAndTheItemsStay(string why)
    {
        var store = Store();
        var session = LongSession();
        Assert.True(Delete(store, session).Ok);
        Func<string, string?> refusal = _ => null;
        var expected = why;
        switch (why)
        {
            case "exists":
                NewFile(f.Transcript);
                expected = "exists again";
                break;
            case "parent-gone":
                Directory.Delete(Path.Combine(f.Projects, "D--p"), true);
                expected = "is gone";
                break;
            default:
                refusal = path => path.StartsWith(f.SessionRoot, StringComparison.OrdinalIgnoreCase) ? "close Work first" : null;
                expected = "close Work first";
                break;
        }

        var refused = Assert.Throws<StorageException>(() => store.Restore(Assert.Single(store.Groups()).Id, refusal));

        Assert.Contains(expected, refused.Message);
        Assert.Equal(3, store.Entries().Count);
        Assert.All(store.Entries(), e => Assert.True(File.Exists(Path.Combine(e.Item, Path.GetFileName(e.OriginalPath))) || Directory.Exists(Path.Combine(e.Item, Path.GetFileName(e.OriginalPath)))));
    }

    // an entry written by hand, as DiskAtlas would leave it
    private string Foreign(int n, DateTimeOffset purgeAfter, string source = "diskatlas", string? original = null)
    {
        var run = Path.Combine(Root, "da-run");
        var item = Path.Combine(run, n.ToString());
        NewFile(Path.Combine(item, "a.txt"));
        File.WriteAllText(item + ".json", new JsonObject
        {
            ["schema"] = 1, ["source"] = source, ["originalPath"] = original ?? f.In("gone", "x"), ["bytes"] = 1,
            ["quarantinedAt"] = "2026-12-01T00:00:00+00:00", ["purgeAfter"] = purgeAfter.ToString("o"), ["runId"] = "da-run",
            ["longCount"] = 0, ["volumeSerial"] = 1,
        }.ToJsonString());
        return item;
    }

    [Fact]
    public void PurgeDeletesOnlyWhatIsExpiredWhoeverPutItThere()
    {
        var store = Store();
        Assert.True(Delete(store, LongSession()).Ok);
        var expired = Foreign(1, now.AddDays(-1));
        var fresh = Foreign(2, now.AddDays(1));

        Assert.Equal(new PurgeOutcome(1, 0), store.Purge());
        Assert.False(Directory.Exists(expired) || File.Exists(expired + ".json"));
        Assert.True(Directory.Exists(fresh));
        Assert.Equal(4, store.Entries().Count);

        now = now.AddDays(14);
        Assert.Equal(new PurgeOutcome(4, 0), store.Purge());
        Assert.Empty(store.Entries());
        Assert.Empty(Directory.GetDirectories(Root));
    }

    [Fact]
    public void PurgeClearsReadOnlyAndUnlinksAJunctionWithoutItsTarget()
    {
        var item = Foreign(1, now.AddDays(-1));
        File.SetAttributes(Path.Combine(item, "a.txt"), FileAttributes.ReadOnly);
        var kept = NewFile(f.In("outside", "keep.txt"));
        Junction(Path.Combine(item, "link"), f.In("outside"));

        Assert.Equal(new PurgeOutcome(1, 0), Store().Purge());

        Assert.False(Directory.Exists(item));
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void WhatCannotBeDeletedStaysMarkedAndIsTriedAgain()
    {
        var store = Store();
        var item = Foreign(1, now.AddDays(-1));
        NewFile(Path.Combine(item, "held.txt"));

        // FileShare.Read: the folder can still be renamed by the claim, but this file cannot be deleted
        using (new FileStream(Path.Combine(item, "held.txt"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        { }
        var held = new FileStream(Path.Combine(item, "held.txt"), FileMode.Open, FileAccess.Read, FileShare.Read);
        var first = store.Purge();
        held.Dispose();

        // an open handle either stops the claim or the delete; in both the item and its manifest stay
        Assert.Equal(0, first.Purged);
        Assert.True(File.Exists(item + ".json"));
        Assert.True(File.Exists(Path.Combine(item, "held.txt")));

        Assert.Equal(new PurgeOutcome(1, 0), store.Purge());
        Assert.False(File.Exists(item + ".json"));
    }

    [Fact]
    public void AReadOnlyFolderThatCannotBeEmptiedIsPurgePartial()
    {
        var store = Store();
        var item = Foreign(1, now.AddDays(-1));
        NewFile(Path.Combine(item, "sub", "locked.txt"));
        // a current directory cannot be deleted, but it does not stop its parent from being renamed
        using var sleeper = Process.Start(new ProcessStartInfo("cmd.exe", "/c echo ready& ping -n 30 127.0.0.1 >nul")
            { CreateNoWindow = true, RedirectStandardOutput = true, WorkingDirectory = Path.Combine(item, "sub") })!;
        // the process takes the handle of its folder while it starts: purge only once it is up
        sleeper.StandardOutput.ReadLine();
        PurgeOutcome first;
        try { first = store.Purge(); }
        finally
        {
            sleeper.Kill(entireProcessTree: true);
            sleeper.WaitForExit();
        }

        Assert.Equal(0, first.Purged);
        Assert.True(File.Exists(item + ".json"));
        if (first.Partial > 0) Assert.True(store.Entries().Single().Partial);

        Assert.Equal(new PurgeOutcome(1, 0), store.Purge());
        Assert.Empty(store.Entries());
    }

    [Fact]
    public void AStrayManifestIsRefusedAndOneWhoseItemIsGoneIsDropped()
    {
        var store = Store();
        var astray = Foreign(1, now.AddDays(-1), original: Path.Combine(Root, "da-run", "1"));
        var gone = Foreign(2, now.AddDays(-1));
        Directory.Delete(gone, true);
        var newer = Foreign(3, now.AddDays(-1));
        File.WriteAllText(newer + ".json", File.ReadAllText(newer + ".json").Replace("\"schema\":1", "\"schema\":2"));

        store.Purge();

        Assert.True(Directory.Exists(astray) && File.Exists(astray + ".json"));
        Assert.Contains($"quarantine: the manifest {astray}.json is not valid and is left alone", log);
        Assert.False(File.Exists(gone + ".json"));
        Assert.True(Directory.Exists(newer));
    }

    // one quarantined chat of one file, so that there is one item to fight over
    private (string Original, QuarantineEntry Entry) One(QuarantineStore store)
    {
        var original = NewFile(Path.Combine(f.Projects, "D--p", "one.jsonl"));
        store.Move(store.NewBatch(), "one", "One", [original]);
        return (original, Assert.Single(store.Entries()));
    }

    [Theory]
    [InlineData("diskatlas-4242")]
    [InlineData("sessionjanus-999999")]
    public void AFreshClaimOfAnotherAppOrPidIsSkippedAndNothingIsTouched(string holder)
    {
        // the age of a claim comes from the file system, so these tests run on the real time
        now = DateTimeOffset.UtcNow;
        var store = Store();
        var (original, e) = One(store);
        var claim = e.Item + ".purging-" + holder;
        Directory.Move(e.Item, claim);
        // a holder that renames without touching the folder's own time
        Directory.SetLastWriteTimeUtc(claim, now.UtcDateTime.AddDays(-30));

        var group = Assert.Single(store.Groups());
        Assert.True(group.Elsewhere);
        var refused = Assert.Throws<StorageException>(() => store.Restore("one", _ => null));
        Assert.Contains("already purged, or in progress in another app", refused.Message);
        now = now.AddMinutes(30);
        Assert.Equal(new PurgeOutcome(0, 0), store.PurgeNow("PURGE"));

        Assert.True(File.Exists(Path.Combine(claim, "one.jsonl")));
        Assert.True(File.Exists(e.ManifestPath));
        Assert.False(File.Exists(original));
    }

    [Theory]
    [InlineData("purging")]
    [InlineData("restoring")]
    public void AClaimOlderThanAnHourIsTakenOver(string verb)
    {
        now = DateTimeOffset.UtcNow;
        var store = Store();
        var (original, e) = One(store);
        var claim = $"{e.Item}.{verb}-diskatlas-4242";
        Directory.Move(e.Item, claim);
        now = now.AddMinutes(61);

        // the dead holder's claim does not hide the chat
        var group = Assert.Single(store.Groups());
        Assert.False(group.Partial || group.Elsewhere);
        store.Restore("one", _ => null);

        Assert.True(File.Exists(original));
        Assert.False(Directory.Exists(claim) || File.Exists(e.ManifestPath));
        // the new claim is named after the item, not after the claim it takes over
        Assert.Contains(log, l => l.EndsWith($" as {e.Item}.restoring-sessionjanus-{Environment.ProcessId}"));
    }

    [Fact]
    public void APurgeTakesOverAStaleClaimUnderACleanName()
    {
        now = DateTimeOffset.UtcNow;
        var store = Store();
        var (_, e) = One(store);
        Directory.Move(e.Item, e.Item + ".purging-sessionjanus-999999");
        now = now.AddMinutes(61);

        Assert.Equal(new PurgeOutcome(1, 0), store.PurgeNow("PURGE"));

        Assert.Contains(log, l => l.EndsWith($" as {e.Item}.purging-sessionjanus-{Environment.ProcessId}"));
        Assert.Empty(Directory.GetDirectories(Root));
    }

    [Fact]
    public void WhatADeadPurgePartlyDeletedIsNotRestored()
    {
        now = DateTimeOffset.UtcNow;
        var store = Store();
        var folder = Path.Combine(f.Projects, "D--p", "two");
        NewFile(Path.Combine(folder, "a.txt"));
        NewFile(Path.Combine(folder, "b.txt"));
        store.Move(store.NewBatch(), "two", "Two", [folder]);
        var e = Assert.Single(store.Entries());
        var claim = e.Item + ".purging-diskatlas-4242";
        Directory.Move(e.Item, claim);
        File.Delete(Path.Combine(claim, "two", "a.txt"));
        now = now.AddMinutes(61);

        Assert.Contains("already deleted", Assert.Throws<StorageException>(() => store.Restore("two", _ => null)).Message);

        // given back its own name, marked, and still there for the purge
        Assert.True(File.Exists(Path.Combine(e.Item, "two", "b.txt")));
        Assert.False(Directory.Exists(folder));
        Assert.True(Assert.Single(store.Groups()).Partial);
        Assert.Equal(new PurgeOutcome(1, 0), store.PurgeNow("PURGE"));
    }

    // another process holds the folder the way a claim does (DELETE access, delete not shared): ours must not get it
    [Fact]
    public void AClaimHeldOpenByAnotherProcessStopsRestoreAndPurge()
    {
        var store = Store();
        var (original, e) = One(store);
        var script = $$"""
            Add-Type -Namespace W -Name K -MemberDefinition '[DllImport("kernel32.dll", CharSet=CharSet.Unicode)] public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string n, uint a, uint s, IntPtr p, uint d, uint f, IntPtr t);'
            $h = [W.K]::CreateFileW('{{e.Item.Replace("'", "''")}}', 0x10000, 3, [IntPtr]::Zero, 3, 0x02200000, [IntPtr]::Zero)
            if ($h.IsInvalid) { 'failed' } else { 'held' }
            [void][Console]::ReadLine()
            $h.Dispose()
            """;
        using var other = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)))
            { CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true })!;
        try
        {
            Assert.Equal("held", other.StandardOutput.ReadLine());
            Assert.Contains("in progress in another app", Assert.Throws<StorageException>(() => store.Restore("one", _ => null)).Message);
            Assert.Equal(new PurgeOutcome(0, 0), store.PurgeNow("PURGE"));
            Assert.True(File.Exists(Path.Combine(e.Item, "one.jsonl")) && File.Exists(e.ManifestPath));
            Assert.False(File.Exists(original));
        }
        finally
        {
            other.StandardInput.WriteLine();
            other.WaitForExit();
        }

        Assert.Equal(new PurgeOutcome(1, 0), store.PurgeNow("PURGE"));
    }

    [Fact]
    public void AnItemThatAnotherAppPurgedIsShownAsGoneAndItsManifestCleared()
    {
        var store = Store();
        var (_, e) = One(store);
        Directory.Delete(e.Item, true);

        Assert.True(Assert.Single(store.Groups()).Elsewhere);
        Assert.Contains("already purged, or in progress in another app", Assert.Throws<StorageException>(() => store.Restore("one", _ => null)).Message);

        now = now.AddDays(15);
        Assert.Equal(new PurgeOutcome(0, 0), store.Purge());
        Assert.Empty(store.Groups());
    }

    [Fact]
    public void ANewerSchemaIsLeftUntouchedByEveryAct()
    {
        var store = Store();
        var (original, e) = One(store);
        File.WriteAllText(e.ManifestPath, File.ReadAllText(e.ManifestPath).Replace("\"schema\":1", "\"schema\":2"));

        Assert.Empty(store.Groups());
        Assert.Throws<StorageException>(() => store.Restore("one", _ => null));
        now = now.AddDays(15);
        Assert.Equal(new PurgeOutcome(0, 0), store.Purge());
        Assert.Equal(new PurgeOutcome(0, 0), store.PurgeNow("PURGE"));

        Assert.True(File.Exists(Path.Combine(e.Item, "one.jsonl")) && File.Exists(e.ManifestPath));
        Assert.False(File.Exists(original));
    }

    // DiskAtlas's D51 rules: such a manifest is not an item at all. It is left as it is, and only its path is logged
    [Theory]
    [InlineData("schema-missing")]
    [InlineData("schema-zero")]
    [InlineData("schema-text")]
    [InlineData("purge-missing")]
    [InlineData("purge-null")]
    [InlineData("original-inside-root")]
    public void AnInvalidManifestIsNeverListedRestoredOrPurged(string why)
    {
        var store = Store();
        var (original, e) = One(store);
        var manifest = (JsonObject)e.Manifest.DeepClone();
        switch (why)
        {
            case "schema-missing": manifest.Remove("schema"); break;
            case "schema-zero": manifest["schema"] = 0; break;
            case "schema-text": manifest["schema"] = "1"; break;
            case "purge-missing": manifest.Remove("purgeAfter"); break;
            case "purge-null": manifest["purgeAfter"] = null; break;
            default: manifest["originalPath"] = Path.Combine(Root, "da-run", "one.jsonl"); break;
        }
        File.WriteAllText(e.ManifestPath, manifest.ToJsonString());
        var written = File.ReadAllText(e.ManifestPath);
        log.Clear();

        Assert.Empty(store.Groups());
        Assert.Throws<StorageException>(() => store.Restore("one", _ => null));
        now = now.AddDays(15);
        Assert.Equal(new PurgeOutcome(0, 0), store.Purge());
        Assert.Equal(new PurgeOutcome(0, 0), store.PurgeNow("PURGE"));

        Assert.True(File.Exists(Path.Combine(e.Item, "one.jsonl")));
        Assert.Equal(written, File.ReadAllText(e.ManifestPath));
        Assert.False(File.Exists(original));
        Assert.All(log, l => Assert.Equal($"quarantine: the manifest {e.ManifestPath} is not valid and is left alone", l));
        Assert.NotEmpty(log);
    }

    // DiskAtlas's _numbers_valid (trash/quarantine.py): purgeAfter is required, and every number present is a real integer
    private static bool NumbersValid(JsonObject raw)
    {
        static bool IsInt(JsonNode? value) => value is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number &&
                                              v.ToJsonString().All(c => char.IsAsciiDigit(c) || c == '-');
        return IsInt(raw["purgeAfter"]) && new[] { "bytes", "quarantinedAt", "longCount", "volumeSerial" }
            .All(name => !raw.ContainsKey(name) || IsInt(raw[name]));
    }

    [Fact]
    public void WhatMoveWritesPassesTheNumberRulesOfDiskAtlas()
    {
        var store = Store();
        Assert.True(Delete(store, LongSession()).Ok);

        foreach (var e in store.Entries())
        {
            var written = (JsonObject)JsonNode.Parse(File.ReadAllText(e.ManifestPath))!;
            Assert.All(new[] { "purgeAfter", "quarantinedAt", "bytes", "longCount", "volumeSerial" }, name => Assert.True(written.ContainsKey(name), name));
            Assert.True(NumbersValid(written), written.ToJsonString());
        }
    }

    // items written before the dates became numbers, and numbers as DiskAtlas writes them
    [Theory]
    [InlineData("iso")]
    [InlineData("seconds")]
    public void ADateInEitherFormIsReadAndTheManifestIsNotRewritten(string form)
    {
        var store = Store();
        var (_, e) = One(store);
        var manifest = (JsonObject)e.Manifest.DeepClone();
        manifest["purgeAfter"] = form == "iso" ? (JsonNode)"2026-12-26T10:00:00Z" : now.AddDays(14).ToUnixTimeSeconds();
        File.WriteAllText(e.ManifestPath, manifest.ToJsonString());

        Assert.Equal(now.AddDays(14), Assert.Single(store.Groups()).PurgeAfter);
        Assert.Equal(new PurgeOutcome(0, 0), store.Purge());
        Assert.Equal(manifest.ToJsonString(), File.ReadAllText(e.ManifestPath));
        now = now.AddDays(14);
        Assert.Equal(new PurgeOutcome(1, 0), store.Purge());
    }

    [Fact]
    public void AnItemFolderOutsideItsRunIsRefused()
    {
        var store = Store();
        var (_, e) = One(store);
        // the item folder is a junction to somewhere else
        var outside = f.In("outside");
        Directory.Move(e.Item, outside);
        Junction(e.Item, outside);

        Assert.Contains("outside its run folder", Assert.Throws<StorageException>(() => store.Restore("one", _ => null)).Message);
        Assert.Equal(new PurgeOutcome(0, 0), store.PurgeNow("PURGE"));

        Assert.True(File.Exists(Path.Combine(outside, "one.jsonl")) && File.Exists(e.ManifestPath));
        Assert.Contains(log, l => l.Contains("refused"));
    }

    // two apps: each its own store, so only the claim keeps them apart
    [Fact]
    public async Task ARestoreAndAPurgeRacingOnOneItemOnlyOneActs()
    {
        // the age of a claim comes from the file system, so this runs on the real time
        now = DateTimeOffset.UtcNow;
        for (var round = 0; round < 40; round++)
        {
            var (original, e) = One(Store());
            using var start = new Barrier(2);
            var restore = Task.Run(() =>
            {
                start.SignalAndWait();
                try
                {
                    Store().Restore("one", _ => null);
                    return true;
                }
                catch (StorageException) { return false; }
            });
            var purge = Task.Run(() =>
            {
                start.SignalAndWait();
                return Store().PurgeNow("PURGE").Purged;
            });

            var restored = await restore;
            var purged = await purge;

            // both true: both acted. Both false: neither got the folder, which is safe but still unexplained
            Assert.True(restored != (purged == 1), $"round {round}: restored {restored}, purged {purged}; {string.Join(" | ", log.TakeLast(5))}");
            Assert.Equal(restored, File.Exists(original));
            Assert.False(Directory.Exists(e.Item) || File.Exists(e.ManifestPath),
                $"round {round}: restored {restored}, purged {purged}; item {Directory.Exists(e.Item)}, manifest {File.Exists(e.ManifestPath)}; {string.Join(" | ", log.TakeLast(5))}");
            File.Delete(original);
        }
    }

    // a reader that does not share delete, as DiskAtlas or an antivirus may open a manifest
    private static FileStream Reading(QuarantineEntry e) => new(e.ManifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);

    private static void TakeOut(QuarantineStore store, string how)
    {
        if (how == "purge") Assert.Equal(1, store.PurgeNow("PURGE").Purged);
        else store.Restore("one", _ => null);
    }

    [Theory]
    [InlineData("purge")]
    [InlineData("restore")]
    public void AManifestSomebodyIsReadingIsDeletedOnceLetGo(string how)
    {
        FileStream? reader = null;
        // the reader lets go when the store says it will try again, so no timing decides this
        var store = new QuarantineStore(new(_ => Root, () => [Root], path => serial(path), () => cloud, () => now, line =>
        {
            log.Add(line);
            if (line.Contains("trying again")) reader?.Dispose();
        }));
        var (_, e) = One(store);
        using (reader = Reading(e)) TakeOut(store, how);

        Assert.False(File.Exists(e.ManifestPath));
        Assert.False(Directory.Exists(e.RunDir)); // the claimed folder went with it
        Assert.Empty(store.Groups());
    }

    [Theory]
    [InlineData("purge")]
    [InlineData("restore")]
    public void AManifestThatStaysReadIsClearedByALaterPass(string how)
    {
        now = DateTimeOffset.UtcNow;
        var store = Store();
        var (original, e) = One(store);
        using (Reading(e)) TakeOut(store, how);

        Assert.True(File.Exists(e.ManifestPath));
        Assert.Equal(how == "restore", File.Exists(original));
        Assert.Contains(log, l => l.Contains("stayed") || l.Contains("was not tidied up"));

        now += TimeSpan.FromHours(2); // a restore leaves its empty claimed folder, which is stale after an hour
        store.PurgeNow("PURGE");
        Assert.False(File.Exists(e.ManifestPath));
        Assert.False(Directory.Exists(e.RunDir));
    }

    // the other app claims with a plain rename, as DiskAtlas's brief says: still only one of the two gets the item
    [Fact]
    public async Task APurgeRacingAPlainRenameOfAnotherAppOnlyOneGetsTheItem()
    {
        now = DateTimeOffset.UtcNow;
        for (var round = 0; round < 40; round++)
        {
            var (_, e) = One(Store());
            var theirs = e.Item + ".restoring-diskatlas-4242";
            using var start = new Barrier(2);
            var other = Task.Run(() =>
            {
                start.SignalAndWait();
                try
                {
                    Directory.Move(e.Item, theirs);
                    return true;
                }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            });
            var purge = Task.Run(() =>
            {
                start.SignalAndWait();
                return Store().PurgeNow("PURGE").Purged;
            });

            var claimed = await other;
            var purged = await purge;

            Assert.Equal(claimed ? 0 : 1, purged);
            Assert.Equal(claimed, File.Exists(Path.Combine(theirs, "one.jsonl")));
            if (claimed)
            {
                Directory.Delete(theirs, true);
                File.Delete(e.ManifestPath);
            }
        }
    }

    [Fact]
    public void PurgeNowNeedsTheWordAndTakesOnlyThisAppsChats()
    {
        var store = Store();
        Assert.True(Delete(store, LongSession()).Ok);
        var foreign = Foreign(1, now.AddDays(5));

        Assert.Throws<StorageException>(() => store.PurgeNow("purge"));
        Assert.Throws<StorageException>(() => store.PurgeNow(""));
        Assert.Equal(4, store.Entries().Count);

        Assert.Equal(new PurgeOutcome(3, 0), store.PurgeNow("PURGE"));
        Assert.Empty(store.Groups());
        Assert.True(Directory.Exists(foreign));
    }
}
