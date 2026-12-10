using System.Text.Json;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>
/// Two machines against one temp "Drive": each has its own settings, switcher home, .claude home and profile. The passphrase
/// is made up, the key rounds are lowered and no app is looked for or closed.
/// </summary>
public sealed class SyncServiceTests : IDisposable, IDriveFsSource, IProfileState
{
    private const string Pass = "test-only fake passphrase", Cli = "11111111-1111-1111-1111-111111111111";
    private readonly TempFolder tmp = new();
    private readonly string drive, work;
    private readonly Machine a, b;
    private bool running;

    private sealed record Machine(string Name, SyncSettings Settings, SyncService Sync, string Home, string ClaudeHome, ChatProfile Profile);

    public SyncServiceTests()
    {
        drive = Directory.CreateDirectory(At("drive")).FullName;
        work = Directory.CreateDirectory(At("work")).FullName;
        a = Make("a");
        b = Make("b");
    }

    public void Dispose() => tmp.Dispose();

    public string? ReadPreferences() => null;
    public string VolumeLabel(string mount) => "";
    public IReadOnlyList<string> DriveVolumes() => [];
    public IdleResult Check(string profilePath) => running ? new IdleResult(false, [1], "running") : new IdleResult(true, [], "");
    public Task<bool> StopAsync(string profilePath, CancellationToken ct = default) => throw new InvalidOperationException("nothing is closed here");

    private string At(string relative) => Path.Combine(tmp.Path, relative);

    private Machine Make(string name)
    {
        var settings = new SyncSettings(new SettingsStore(At($@"{name}\settings.json")), this);
        var store = Directory.CreateDirectory(At($@"{name}\profile\claude-code-sessions\{name}-account\{name}-org")).FullName;
        var profile = new ChatProfile(name, "Profile " + name, At($@"{name}\profile"), At($@"{name}\profile\claude-code-sessions"), store);
        var (home, claude) = (At($@"{name}\switcher"), At($@"{name}\.claude"));
        var sync = new SyncService(settings, home, () => [profile], claude, new SafeWriter(home), this, retryDelayMs: 5);
        return new Machine(name, settings, sync, home, claude, profile);
    }

    private void Join(params Machine[] machines)
    {
        foreach (var m in machines) m.Sync.Setup(null, drive, Pass, 1000, 1000);
    }

    private void Chat(Machine m, long activity, string say = "hello", string id = "local_c1", string cli = Cli)
    {
        File.WriteAllText(Path.Combine(m.Profile.Store!, id + ".json"), JsonSerializer.Serialize(
            new { sessionId = id, cliSessionId = cli, title = "Fake chat", cwd = work, lastActivityAt = activity }));
        var project = Directory.CreateDirectory(Path.Combine(m.ClaudeHome, "projects", System.Text.RegularExpressions.Regex.Replace(work, "[^A-Za-z0-9]", "-"))).FullName;
        File.WriteAllText(Path.Combine(project, cli + ".jsonl"), JsonSerializer.Serialize(new { type = "user", message = new { content = say } }) + "\n");
    }

    private static string Key => "claude:local_c1";

    private static IReadOnlyList<SyncPushRow> Push(Machine m) => m.Sync.PushApply(m.Sync.PushPlan(m.Name, "ticked", ["local_c1"]));

    private static SyncPullRow Pull(Machine m, string? choice = null) => Assert.Single(m.Sync.PullApply(m.Sync.PullPlan(m.Name, [Key]),
        choice is null ? null : new Dictionary<string, string> { [Key] = choice }));

    private static string Action(Machine m) => Assert.Single(m.Sync.PullPlan(m.Name, [Key]).Rows).Action;

    private static string Reason(Action act) => Assert.Throws<SyncException>(act).Message;

    [Fact]
    public void Setup_keeps_the_key_here_and_puts_the_settings_back_when_it_fails()
    {
        Assert.StartsWith("sync-not-set-up", Reason(() => a.Sync.Catalog()));
        Assert.Equal((drive, true), a.Sync.Setup(null, drive, Pass, 1000, 1000));
        Assert.Equal((drive, false), b.Sync.Setup(null, drive, Pass, 1000, 1000));
        Assert.Empty(a.Sync.Catalog());

        var other = Directory.CreateDirectory(At("other")).FullName;
        b.Sync.Setup(null, other, Pass, 1000, 1000);
        Assert.Equal("wrong-passphrase", Reason(() => b.Sync.Setup(null, drive, "another fake passphrase", 1000, 1000)));
        Assert.Equal(other, b.Settings.Text("CustomPath"));
        File.Delete(Path.Combine(a.Home, "sync-key.bin"));
        Assert.StartsWith("sync-key-missing", Reason(() => a.Sync.Catalog()));
        Reason(() => a.Sync.Setup("1", drive, Pass));

        Assert.Equal(3, SyncService.SetupProblems("short", "other", false, false).Count);
        Assert.Empty(SyncService.SetupProblems("anything", "", false, true));
    }

    [Fact]
    public void A_pushed_chat_arrives_updates_and_stays_the_same()
    {
        Join(a, b);
        Chat(a, 1000);
        var plan = a.Sync.PushPlan("a", "ticked", ["local_c1", "local_gone"]);
        Assert.Equal(("push", Key), (Assert.Single(plan.Rows).Action, plan.Rows[0].ChatKey));
        Assert.False(Directory.Exists(Path.Combine(drive, "bundles")));
        Assert.Equal("pushed", Assert.Single(a.Sync.PushApply(plan)).Status);
        Assert.Empty(Directory.GetFiles(Path.Combine(a.Home, "handoff", "bundles")));
        Assert.Equal("same", Assert.Single(a.Sync.PushPlan("a", "ticked", ["local_c1"]).Rows).Action);
        Assert.Empty(a.Sync.PushPlan("a", "all-newer").Rows);

        Assert.Equal("new", Action(b));
        var got = Pull(b);
        Assert.Equal("copied", got.Status);
        Assert.True(File.Exists(Path.Combine(b.Profile.Store!, "local_c1.json")));
        Assert.Single(Directory.GetFiles(b.ClaudeHome, Cli + ".jsonl", SearchOption.AllDirectories));
        var origin = new SyncOrigins(b.Home).Get(Key)!;
        Assert.Equal((a.Settings.Machine().Id, "Profile a"), (origin.MachineId, origin.ProfileLabel));
        Assert.Equal("same", Action(b));
        Assert.Equal("same", Pull(b).Status);

        Chat(a, 2000, "again");
        Assert.Equal(["local_c1"], a.Sync.PushPlan("a", "all-newer").Rows.Select(r => r.ChatId));
        Push(a);
        Assert.Equal("update", Action(b));
        Assert.Equal("updated", Pull(b).Status);
        Assert.Contains("again", File.ReadAllText(Directory.GetFiles(b.ClaudeHome, Cli + ".jsonl", SearchOption.AllDirectories)[0]));
    }

    [Fact]
    public void A_chat_that_changed_on_both_machines_is_never_overwritten()
    {
        Join(a, b);
        Chat(a, 1000);
        Push(a);
        Pull(b);
        Chat(a, 3000, "theirs");
        Push(a);
        Chat(b, 2000, "mine");
        var mine = File.ReadAllText(Path.Combine(b.Profile.Store!, "local_c1.json"));
        Assert.Equal("diverged", Action(b));
        Assert.Empty(b.Sync.PushPlan("b", "all-newer").Rows);

        Assert.Equal("cancelled", Pull(b, "cancel").Status);
        Assert.Equal("cancelled", Pull(b, "whatever").Status);
        var handoff = Pull(b);
        Assert.Equal("handoff", handoff.Status);
        Assert.Contains($"Fake chat (from {Environment.MachineName})", handoff.Prompt);
        Assert.Contains("theirs", File.ReadAllText(handoff.Path!));
        Assert.Equal(mine, File.ReadAllText(Path.Combine(b.Profile.Store!, "local_c1.json")));

        Assert.Equal("pushed-mine", Pull(b, "push").Status);
        Assert.Equal("same", Action(b));
        Assert.Equal(b.Settings.Machine().Id, Assert.Single(a.Sync.Catalog()).Row.MachineId);
    }

    [Fact]
    public void An_apply_does_nothing_the_plan_did_not_show()
    {
        Join(a, b);
        Chat(a, 1000);
        Push(a);

        running = true;
        Assert.Equal(("skipped", "profile-running"), (Pull(b).Status, Pull(b).Reason));
        running = false;
        var plan = b.Sync.PullPlan("b", [Key]);
        Chat(b, 500, "made after the plan");
        Assert.Equal("skipped", Assert.Single(b.Sync.PullApply(plan)).Status);
        Assert.Empty(new SyncStore(drive, b.Settings, b.Home).State());

        File.Delete(Directory.GetFiles(Path.Combine(drive, "bundles"), "*.enc", SearchOption.AllDirectories).Single());
        Assert.Equal("row-gone", Assert.Single(b.Sync.PullApply(plan)).Status);
        Assert.Throws<ArgumentException>(() => a.Sync.PushPlan("a", "everything"));
    }

    [Theory]
    [InlineData("local_c1")] // another bundle of the same chat: the bundle id differs
    [InlineData("local_other")]
    public void A_bundle_that_is_not_the_rows_bundle_is_refused(string chatId)
    {
        Join(a, b);
        Chat(a, 1000);
        Push(a);
        var enc = Directory.GetFiles(Path.Combine(drive, "bundles"), "*.enc", SearchOption.AllDirectories).Single();
        var oldSha = Sha(enc);
        var zip = At("forged.zip");
        HarnessBundle.Create(zip, new JsonObject { ["harness"] = "claude", ["chatId"] = chatId, ["title"] = "Forged" },
            [new BundleInput("transcript", "transcript.md", Content: "forged")]);
        SyncCrypto.EncryptFile(zip, enc, b.Sync.Session().Key);
        var index = Directory.GetFiles(Path.Combine(drive, "index"), "*.jsonl").Single();
        File.WriteAllText(index, File.ReadAllText(index).Replace(oldSha, Sha(enc)));

        var got = Pull(b);

        Assert.Equal(("failed", "bundle-mismatch"), (got.Status, got.Reason));
        Assert.False(Directory.Exists(Path.Combine(b.Home, "handoff")));
        Assert.Empty(Directory.GetFiles(b.Profile.Store!));
    }

    private static string Sha(string file) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));

    [Fact]
    public void Only_the_newest_three_bundles_stay()
    {
        Join(a);
        for (var i = 1; i <= 3; i++)
        {
            Chat(a, 1000 * i);
            Push(a);
        }
        Chat(a, 4000);
        var plan = a.Sync.PushPlan("a", "ticked", ["local_c1"]);
        var oldest = Assert.Single(plan.Rows[0].RetentionDeletes);
        a.Sync.PushApply(plan);
        Assert.False(File.Exists(Path.Combine(drive, oldest.Replace('/', '\\'))));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(drive, "bundles"), "*.enc", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void A_transcript_reads_as_PowerShell_reads_it()
    {
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "Sync", "transcript.json")))!;
        var file = At("t.jsonl");
        File.WriteAllLines(file, golden["lines"]!.AsArray().Select(l => l!.ToString()));

        var markdown = HandoffMarkdown.Create(ClaudeExport.Entries(file), "claude", "T", @"C:\p");

        ParityAssert.Golden("Sync", "transcript", new { lines = golden["lines"]!.AsArray().Select(l => l!.ToString()).ToArray(), markdown });
    }
}
