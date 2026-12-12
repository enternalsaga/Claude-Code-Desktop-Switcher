using System.Diagnostics;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-50A: Gemini CLI chats and Cockpit instances, over temp folders and made-up registries only.</summary>
public sealed class GeminiCockpitTests : IDisposable
{
    private const string Slug = "proj", Cli = "99999999-8888-4777-8666-555555555555";
    private readonly StorageFixture f = new();

    public void Dispose() => f.Dispose();

    private string Tmp => f.In(".gemini", "tmp");

    private StorageRoots Roots(IReadOnlyList<CockpitInstance>? cockpit = null)
    {
        var usual = f.Roots;
        var instances = cockpit ?? [];
        return usual with
        {
            GeminiTmp = Tmp,
            ClaudeProfiles = [.. usual.ClaudeProfiles, .. instances.Where(i => i.Harness == "claude")
                .Select(i => new StorageClaudeRoot(i.Id, i.Name, Path.Combine(i.Dir, "projects"), false, i.Dir))],
            CodexHomes = instances.Where(i => i.Harness == "codex").Select(i => new StorageHome(i.Id, i.Name, i.Dir)).ToList(),
        };
    }

    private StorageInventoryResult Scan(StorageRoots roots) => StorageInventory.Get(roots, new ScanCache());

    private StorageSession Gemini(string id) => Assert.Single(Scan(Roots()).Sessions, s => s.Harness == "gemini" && s.Id == id);

    private static string NewFile(string path, string text)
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

    // one project by slug: a chat that was resumed from .json into .jsonl, its subagent, the log and a checkpoint
    private string Project()
    {
        var project = Path.Combine(Tmp, Slug);
        NewFile(Path.Combine(project, ".project_root"), @"d:\code\proj");
        NewFile(Path.Combine(project, "chats", "session-2026-12-01T10-00-abc.json"),
            """{"sessionId":"s-1","startTime":"2026-12-01T10:00:00Z","lastUpdated":"2026-12-01T10:05:00Z","messages":[{"type":"user","content":"Fix   the\nbuild"}]}""");
        NewFile(Path.Combine(project, "chats", "session-2026-12-02T10-00-abc.jsonl"),
            """{"sessionId":"s-1","lastUpdated":"2026-12-02T10:00:00Z"}""" + "\n" +
            """{"type":"user","content":[{"text":"Fix the build"}]}""" + "\nnot json\n" +
            """{"$set":{"lastUpdated":"2026-12-03T10:00:00Z"}}""" + "\n");
        NewFile(Path.Combine(project, "chats", "s-1", "sub.jsonl"), "{}");
        NewFile(Path.Combine(project, "logs.json"), "[]");
        NewFile(Path.Combine(project, "checkpoint-a.json"), "{}");
        // never part of anything
        NewFile(Path.Combine(project, "shell_history"), "secret");
        NewFile(Path.Combine(Tmp, "bin", "chats", "session-x.json"), "{}");
        NewFile(f.In(".gemini", "oauth_creds.json"), "secret");
        return project;
    }

    [Fact]
    public void AGeminiChatIsOneSessionAndTheLogsOfItsProjectAnother()
    {
        var project = Project();

        var scan = Scan(Roots());

        var chat = Assert.Single(scan.Sessions, s => s.Id == "s-1");
        Assert.Equal(("Fix the build", @"d:\code\proj", "CLI"), (chat.Title, chat.Cwd, chat.Source));
        Assert.Equal(DateTimeOffset.Parse("2026-12-03T10:00:00Z").ToUnixTimeMilliseconds(), chat.LastActivity);
        Assert.StartsWith("gemini:s-1.", chat.Key);
        Assert.Equal(["gemini-chat", "gemini-chat", "gemini-subagents"], chat.Parts.Select(p => p.Role).Order().ToList());
        var logs = Assert.Single(scan.Sessions, s => s.Id == Slug + ".logs");
        Assert.Equal(("gemini:proj.logs", @"Gemini CLI log · d:\code\proj"), (logs.Key, logs.Title));
        Assert.Equal(["checkpoint-a.json", "logs.json"], logs.Parts.Select(p => Path.GetFileName(p.Path)).Order().ToList());
        Assert.Equal(2, scan.ByHarness["gemini"].Sessions);
        Assert.DoesNotContain(scan.Sessions.SelectMany(s => s.Parts), p => p.Path.Contains("shell_history") || p.Path.Contains(@"\bin\"));
        Assert.All(chat.Parts, p => Assert.StartsWith(project, p.Path));
    }

    [Fact]
    public void WhatIsBehindAJunctionIsNotListed()
    {
        var elsewhere = f.In("elsewhere");
        NewFile(Path.Combine(elsewhere, "chats", "session-1.json"), """{"sessionId":"away"}""");
        Directory.CreateDirectory(Tmp);
        Junction(Path.Combine(Tmp, "linked"), elsewhere);
        Directory.CreateDirectory(Path.Combine(Tmp, "other"));
        Junction(Path.Combine(Tmp, "other", "chats"), Path.Combine(elsewhere, "chats"));

        Assert.DoesNotContain(Scan(Roots()).Sessions, s => s.Harness == "gemini");
    }

    [Theory]
    [InlineData("slug", true)]
    [InlineData("hash", true)]
    [InlineData("unreadable", true)]
    [InlineData("elsewhere", false)]
    [InlineData("sub", true)]
    [InlineData("parent", true)]
    [InlineData("sibling", false)]
    public void ARunningGeminiCliBlocksTheChatsOfItsProject(string where, bool blocked)
    {
        var name = where == "hash" ? GeminiCli.ProjectHash(@"D:\code\Proj") : Slug;
        NewFile(Path.Combine(Tmp, name, "chats", "session-1.json"), """{"sessionId":"s-1"}""");
        if (where != "hash") NewFile(Path.Combine(Tmp, name, ".project_root"), @"d:\code\proj");
        var session = Gemini("s-1");
        var cwd = where switch
        {
            "unreadable" => "*", "elsewhere" => @"D:\code\other", "sub" => @"D:\code\Proj\sub", "parent" => @"D:\code",
            "sibling" => @"D:\code\proj-x", _ => @"D:\code\Proj",
        };

        var safety = StorageGuard.Check(session, new(new StorageRunning { GeminiCwds = [cwd] }, RecentMinutes: 0), f.Probes);

        Assert.Equal(!blocked, safety.Safe);
    }

    [Fact]
    public void AProjectThatCannotBeToldIsBlockedByAnyRunningGeminiCli() =>
        Assert.Contains("not known", GeminiCli.BlockReason("some-slug", null, [@"D:\x"]));

    [Fact]
    public void OnlyNodeRunningGeminiCliCountsAsOne()
    {
        var processes = new Listed(
            new(1, 0, @"node C:\npm\node_modules\@google\gemini-cli\dist\index.js", null, "node.exe"),
            new(2, 0, "node /usr/lib/node_modules/@google/gemini-cli/bundle/gemini.js", null, "node.exe"),
            new(3, 0, @"node H:\gemini-cli-notes\server.js", null, "node.exe"));

        Assert.Equal([@"D:\a", "*"], GeminiCli.Find(processes, id => id == 1 ? @"D:\a\" : id == 2 ? throw new IOException() : @"D:\c"));
    }

    [Fact]
    public void CompactSeesTheFilesOfAGeminiChatAndRespectsItsRunningCli()
    {
        Project();
        var session = Gemini("s-1");
        var compact = new StorageCompact(f.Probes with { Clock = () => DateTimeOffset.UtcNow.AddDays(40) }, _ => "NTFS");

        var idle = compact.Preview([session], new StorageGuardOptions(new StorageRunning()));
        var busy = compact.Preview([session], new StorageGuardOptions(new StorageRunning { GeminiCwds = [@"D:\code\proj"] }));

        Assert.Equal([session.Key], idle.Ready);
        Assert.Equal(session.Bytes, idle.LogicalBytes);
        Assert.Empty(busy.Ready);
        Assert.Contains("Gemini CLI", Assert.Single(busy.Skipped).Reason);
    }

    [Fact]
    public void DeleteSendsEveryPartOfAChatToTheRecycleBin()
    {
        Project();
        var session = Gemini("s-1");

        var removed = new StorageRemover(Roots(), Recycling()).Remove(session, recycle: true);

        Assert.Equal(session.Parts.Count, removed.Removed.Count);
        Assert.Equal(session.Parts.Select(p => p.Path), f.Recycled);
        Assert.True(File.Exists(Path.Combine(Tmp, Slug, "logs.json")) && File.Exists(f.In(".gemini", "oauth_creds.json")));
    }

    private StorageMachine Recycling() => f.Probes with
    {
        Recycle = path =>
        {
            f.Recycled.Add(path);
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else File.Delete(path);
        },
    };

    [Theory]
    [InlineData("forbidden")]
    [InlineData("junction")]
    [InlineData("elsewhere")]
    public void DeleteIsRefusedForWhatIsNeverTouched(string why)
    {
        var project = Project();
        var session = Gemini("s-1");
        switch (why)
        {
            case "forbidden":
                NewFile(Path.Combine(project, "chats", "s-1", "auth.json"), "x");
                break;
            case "junction":
                Directory.CreateDirectory(f.In("elsewhere"));
                Junction(Path.Combine(project, "chats", "s-1", "link"), f.In("elsewhere"));
                break;
            default:
                // a session that names a file outside the chats folder
                session = session with { Parts = [new StoragePart("gemini-chat", f.In(".gemini", "oauth_creds.json"), "file", 6)] };
                break;
        }

        Assert.Throws<StorageException>(() => new StorageRemover(Roots(), Recycling()).Remove(session, recycle: true));

        Assert.Empty(f.Recycled);
    }

    [Fact]
    public void ALongPathTakesAGeminiChatIntoQuarantine()
    {
        var project = Project();
        var deep = Path.Combine(project, "chats", "s-1", new string('d', 120), new string('e', 120));
        NewFile(Path.Combine(deep, "x.jsonl"), "{}");
        var root = f.In("q", QuarantineStore.FolderName);
        var store = new QuarantineStore(new(_ => root, () => [root], QuarantineStore.VolumeSerialOf, () => [], () => DateTimeOffset.UtcNow, _ => { }));

        var removed = new StorageRemover(Roots(), Recycling() with { Quarantine = store }).Remove(Gemini("s-1"), recycle: true);

        Assert.NotNull(removed.QuarantinedUntil);
        Assert.Empty(f.Recycled);
        Assert.Equal(3, store.Entries().Count);
    }

    [Fact]
    public void ARecheckRefusesAGeminiChatThatGainedAFile()
    {
        var project = Project();
        var roots = Roots();
        var held = Scan(roots);
        var key = held.Sessions.Single(s => s.Id == "s-1").Key;
        Assert.Single(StorageInventory.Recheck(roots, held, [key], new ScanCache()).Sessions);

        NewFile(Path.Combine(project, "chats", "session-2026-12-04T10-00-abc.jsonl"), """{"sessionId":"s-1"}""");

        Assert.Equal(StorageInventory.ChangedSinceScan, Assert.Single(StorageInventory.Recheck(roots, held, [key], new ScanCache()).Refused).Reason);
    }

    // made-up registries in the shape DiskAtlas's tests give; nothing of the real ones
    private void Registry(string harness, params string[] dirs) => NewFile(f.In(".antigravity_cockpit", harness + "_instances.json"),
        new JsonObject { ["instances"] = new JsonArray([.. dirs.Select(d => new JsonObject { ["userDataDir"] = d, ["oauthToken"] = "fake-secret" })]) }.ToJsonString());

    private string Instance(string name)
    {
        var dir = f.In("instances", name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void OnlyRealLocalInstanceFoldersAreTakenFromTheRegistries()
    {
        var work = Instance("work-0a1b2c3d");
        var twin = f.In("instances2", "work-ffffffff");
        Directory.CreateDirectory(twin);
        var target = Instance("target");
        var junction = f.In("instances", "junction");
        Junction(junction, target);
        Directory.CreateDirectory(f.In(".claude"));
        Registry("claude", work, work.ToUpperInvariant(), twin, junction, f.In("instances", "missing"), "relative/dir", f.In(".claude"), @"\\server\share\x");
        Registry("codex", Instance("cx"));

        var found = CockpitInstances.Read(f.Temp.Path, _ => { });

        Assert.Equal([("claude", "Cockpit · work", work), ("claude", "Cockpit · work (2)", twin), ("codex", "Cockpit · cx", f.In("instances", "cx"))],
            found.Select(i => (i.Harness, i.Name, i.Dir)).ToList());
        Assert.All(found, i => Assert.Equal("cockpit:" + StorageInventory.ProfileTag(i.Dir), i.Id));
    }

    [Fact]
    public void ADamagedRegistryIsNamedInTheLogAndNothingOfItIs()
    {
        NewFile(f.In(".antigravity_cockpit", "claude_instances.json"), "{broken fake-secret-marker");
        var log = new List<string>();

        Assert.Empty(CockpitInstances.Read(f.Temp.Path, log.Add));

        Assert.Contains("claude_instances.json", Assert.Single(log));
        Assert.DoesNotContain("fake-secret-marker", log[0]);
    }

    [Fact]
    public void AProcessThatNamesAnInstanceFolderHoldsThatInstance()
    {
        var processes = new Listed(
            new(1, 0, @"claude.exe --user-data-dir=""C:\i\one""", null, "claude.exe"),
            new(2, 0, @"node x.js --config C:/i/two/settings", null, "node.exe"),
            new(3, 0, @"app.exe C:\i\threefold", null, "app.exe"));

        Assert.Equal(["1", "2"], CockpitInstances.Running([("1", @"C:\i\one"), ("2", @"C:\i\two"), ("3", @"C:\i\three")], processes));
    }

    // the same transcript id under ~\.claude and under an instance: two chats
    private (StorageRoots Roots, StorageSession Session, string Transcript) CockpitChat()
    {
        var dir = Instance("work-0a1b2c3d");
        var line = """{"type":"user","message":{"role":"user","content":"In the instance"},"cwd":"D:\\p","timestamp":"2026-11-01T10:00:00Z"}""" + "\n";
        var transcript = NewFile(Path.Combine(dir, "projects", "D--p", Cli + ".jsonl"), line);
        NewFile(Path.Combine(f.Projects, "D--p", Cli + ".jsonl"), line);
        Registry("claude", dir);
        var roots = Roots(CockpitInstances.Read(f.Temp.Path, _ => { }));
        var held = Scan(roots);
        Assert.Equal(2, held.Sessions.Count(s => s.Id == Cli));
        return (roots, Assert.Single(held.Sessions, s => s.Profiles.Any(p => CockpitInstances.IsCockpit(p.Id))), transcript);
    }

    [Fact]
    public void AnInstancesChatIsItsOwnAndIsRefusedWhileTheInstanceRuns()
    {
        var (roots, session, transcript) = CockpitChat();

        Assert.Equal((transcript, "Cockpit · work"), (Assert.Single(session.Parts).Path, Assert.Single(session.Profiles).Name));
        Assert.Single(StorageInventory.Recheck(roots, Scan(roots), [session.Key], new ScanCache()).Sessions);
        var running = new StorageRunning(Claude: [session.Profiles[0].Id]);
        Assert.False(StorageGuard.Check(session, new(running, RecentMinutes: 0), f.Probes).Safe);
    }

    [Fact]
    public void AnArchivedInstanceChatIsRestoredIntoTheInstance()
    {
        var (roots, session, transcript) = CockpitChat();
        var store = new LocalArchiveStore(f.Store, StorageFixture.Machine);
        var options = new StorageGuardOptions(RecentMinutes: 0);
        var done = Assert.Single(new StorageArchiver(roots, f.Probes, f.Work).Archive([session], store, StorageFixture.Machine, options));
        Assert.True(done.Ok, done.Reason);
        Assert.False(File.Exists(transcript));
        var row = Assert.Single(store.List());

        // with the instance gone from the list, nothing is written into the usual folder instead
        var usual = File.ReadAllText(Path.Combine(f.Projects, "D--p", Cli + ".jsonl"));
        var refused = Assert.Single(new StorageRestore(Roots(), f.Probes).Restore([new(row.Key, row)], store));
        Assert.False(refused.Ok);
        Assert.Contains("Cockpit instance", refused.Reason);
        var back = Assert.Single(new StorageRestore(roots, f.Probes).Restore([new(row.Key, row)], store));

        Assert.True(back.Ok, back.Reason);
        Assert.True(File.Exists(transcript));
        Assert.Equal(usual, File.ReadAllText(Path.Combine(f.Projects, "D--p", Cli + ".jsonl")));
    }

    [Fact]
    public void ACodexInstanceIsACodexHomeAndARunningOneIsRefused()
    {
        var dir = Instance("cx");
        NewFile(Path.Combine(dir, "sessions", "2026", "11", "01", "rollout-2026-11-01T10-00-00-" + Cli + ".jsonl"), "{}\n");
        Registry("codex", dir);
        var roots = Roots(CockpitInstances.Read(f.Temp.Path, _ => { }));

        var session = Assert.Single(Scan(roots).Sessions, s => s.Harness == "codex");

        Assert.Equal("Cockpit · cx", Assert.Single(session.Profiles).Name);
        Assert.False(StorageGuard.Check(session, new(new StorageRunning(Codex: [session.Profiles[0].Id]), RecentMinutes: 0), f.Probes).Safe);
        Assert.True(StorageGuard.Check(session, new(new StorageRunning(), RecentMinutes: 0), f.Probes).Safe);
    }

    private sealed class Listed(params ProcessInfo[] all) : IProcessSource
    {
        public IReadOnlyList<ProcessInfo> Find(string? exeName) =>
            exeName is null ? all : all.Where(p => p.Name.Equals(exeName, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
