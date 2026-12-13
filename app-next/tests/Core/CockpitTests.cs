using System.Diagnostics;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-50A: Cockpit instances, over temp folders and made-up registries only.</summary>
public sealed class CockpitTests : IDisposable
{
    private const string Cli = "99999999-8888-4777-8666-555555555555";
    private readonly StorageFixture f = new();

    public void Dispose() => f.Dispose();

    private StorageRoots Roots(IReadOnlyList<CockpitInstance>? cockpit = null)
    {
        var usual = f.Roots;
        var instances = cockpit ?? [];
        return usual with
        {
            ClaudeProfiles = [.. usual.ClaudeProfiles, .. instances.Where(i => i.Harness == "claude")
                .Select(i => new StorageClaudeRoot(i.Id, i.Name, Path.Combine(i.Dir, "projects"), false, i.Dir))],
            CodexHomes = instances.Where(i => i.Harness == "codex").Select(i => new StorageHome(i.Id, i.Name, i.Dir)).ToList(),
        };
    }

    private StorageInventoryResult Scan(StorageRoots roots) => StorageInventory.Get(roots, new ScanCache());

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
