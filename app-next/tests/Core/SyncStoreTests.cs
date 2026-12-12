using System.Diagnostics;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>
/// The "Drive" and the switcher home are temp folders, the passphrase is made up and the key derivation is lowered to 1000
/// rounds. One settings file stands for two machines: the machine id is swapped between them.
/// </summary>
public sealed class SyncStoreTests : IDisposable, IDriveFsSource
{
    private const string Pass = "test-only fake passphrase", IdA = "aaaaaaaa-0000-4000-8000-000000000001", IdB = "bbbbbbbb-0000-4000-8000-000000000002";
    private static readonly byte[] Key = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();

    private readonly TempFolder tmp = new();
    private readonly SettingsStore settings;
    private readonly List<string> log = [];
    private readonly SyncStore store;
    private readonly string drive;

    public SyncStoreTests()
    {
        settings = new SettingsStore(Path.Combine(tmp.Path, "settings.json"));
        drive = Path.Combine(tmp.Path, "drive");
        store = new SyncStore(drive, new SyncSettings(settings, this), Path.Combine(tmp.Path, "switcher"), log.Add, retryDelayMs: 5);
        Use(IdA);
    }

    public void Dispose() => tmp.Dispose();

    public string? ReadPreferences() => null;
    public string VolumeLabel(string mount) => "";
    public IReadOnlyList<string> DriveVolumes() => [];

    private void Use(string machine) => settings.Set("Sync.MachineId", machine);

    private string Bundle(string chatId, string title, long activity)
    {
        var path = Path.Combine(tmp.Path, Guid.NewGuid().ToString("N") + ".zip");
        HarnessBundle.Create(path, new JsonObject { ["harness"] = "claude", ["chatId"] = chatId, ["title"] = title, ["lastActivityAt"] = activity },
            [new BundleInput("transcript", "transcript.md", Content: "# " + title)]);
        return path;
    }

    private SyncRow Push(string chatId, long activity, string? previous = null, string title = "Fake title") =>
        store.Push(Bundle(chatId, title, activity), Key, new SyncPushChat(chatId, title, activity, "Default"), previous);

    private string OnDrive(SyncRow row) => Path.Combine(drive, row.Path.Replace('/', '\\'));

    private string Index(string machine) => Path.Combine(drive, "index", machine + ".jsonl");

    private static string Reason(Action act) => Assert.Throws<SyncException>(act).Message;

    [Fact]
    public void The_first_machine_makes_sync_json_and_later_ones_check_it()
    {
        var kdf = store.Initialize(Pass, 1000, 1000);
        var main = Path.Combine(drive, "sync.json");
        Assert.DoesNotContain(Pass, File.ReadAllText(main));
        Assert.Equal(kdf, store.Initialize(Pass, minIterations: 1000));
        Assert.StartsWith("sync-invalid", Reason(() => store.Initialize(Pass)));
        Assert.Equal("wrong-passphrase", Reason(() => store.Initialize("another fake passphrase", minIterations: 1000)));

        var copy = Path.Combine(drive, "sync (1).json");
        File.Copy(main, copy);
        Assert.Equal(kdf, store.Initialize(Pass, minIterations: 1000));
        var other = SyncCrypto.NewKdf("some other passphrase", 1000);
        File.WriteAllText(copy, new JsonObject
        {
            ["format"] = "harness-sync", ["version"] = 1,
            ["kdf"] = new JsonObject { ["salt"] = other.Salt, ["iterations"] = 1000, ["keyCheck"] = other.KeyCheck },
        }.ToJsonString());
        Assert.StartsWith("sync-conflict", Reason(() => store.Initialize(Pass, minIterations: 1000)));
        File.Delete(copy);
        File.WriteAllText(main, "not json");
        Assert.StartsWith("sync-invalid", Reason(() => store.Initialize(Pass, minIterations: 1000)));
        Assert.Empty(Directory.GetFiles(drive, "*.tmp-*", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_push_writes_an_encrypted_bundle_a_row_and_the_state()
    {
        var first = Push("local_c1", 1000, title: "Quarterly plan");
        Assert.Equal(("claude:local_c1", "claude", IdA, 1000d), (first.ChatKey, first.Harness, first.MachineId, first.LastActivityAt));
        Assert.Null(first.PreviousBundleId);
        Assert.Equal($"bundles/claude/claude_local_c1/{first.BundleId}.hbundle.zip.enc", first.Path);
        Assert.Equal("HSE1"u8.ToArray(), File.ReadAllBytes(OnDrive(first))[..4]);
        Assert.Equal(new FileInfo(OnDrive(first)).Length, first.Size);
        Assert.DoesNotContain("Quarterly", File.ReadAllText(Index(IdA)));

        var second = Push("local_c1", 2000);
        Assert.Equal(first.BundleId, second.PreviousBundleId);
        Assert.Equal(2, File.ReadAllLines(Index(IdA)).Length);
        Assert.Equal(new SyncStateEntry(second.BundleId, "local_c1", "claude", "Default", 2000), store.State()["claude:local_c1"]);

        Assert.StartsWith("bundle-invalid", Reason(() => Push(@"..\..\x", 1)));
        Assert.False(Directory.Exists(Path.Combine(drive, "x")));
        Assert.Empty(Directory.GetFiles(drive, "*.tmp-*", SearchOption.AllDirectories));
    }

    [Fact]
    public void The_catalog_takes_the_latest_head_and_ignores_what_is_not_a_row()
    {
        var replaced = Push("local_c1", 1000, title: "One");
        Use(IdB);
        var mine = Push("local_c1", 900, previous: replaced.BundleId, title: "One");   // pushed over it on purpose, though older
        Push("local_c2", 3000, title: "Two");
        Use(IdA);

        var good = File.ReadAllLines(Index(IdA))[0];
        string With(string name, JsonNode? value)
        {
            var row = JsonNode.Parse(good)!.AsObject();
            row["bundleId"] = Guid.NewGuid().ToString();
            row["chatKey"] = "claude:evil";
            row[name] = value;
            return row.ToJsonString();
        }
        File.AppendAllLines(Index(IdA),
        [
            With("path", "../../x.enc"), With("path", "C:/Windows/x.enc"), With("bundleId", "not-a-guid"), With("chatKey", "../../x"),
            With("harness", ".."), With("sha256", "zz"), With("machineId", IdB), With("lastActivityAt", "soon"), With("size", -1), "{not json",
        ]);
        File.WriteAllText(Index(IdA) + ".tmp-0123", With("size", 1));
        File.WriteAllText(Path.Combine(drive, "index", IdA + " (1).jsonl"), With("size", 1));

        var catalog = store.Catalog(Key);
        Assert.Equal(["claude:local_c2", "claude:local_c1"], catalog.Select(c => c.Row.ChatKey));
        Assert.Equal((mine.BundleId, "One", Environment.MachineName), (catalog[1].Row.BundleId, catalog[1].Title, catalog[1].MachineName));
        Assert.Contains(log, l => l.StartsWith("Skipped 10 bad line(s)", StringComparison.Ordinal));
        Assert.Equal("claude:local_c1", store.Catalog(new byte[64])[1].Title);
    }

    [Fact]
    public void A_received_bundle_is_checked_before_it_is_handed_out()
    {
        var bundle = Bundle("local_c1", "t", 1);
        var row = store.Push(bundle, Key, new SyncPushChat("local_c1", "t", 1, "Default"));

        var zip = store.Receive(row, Key);
        Assert.Equal(File.ReadAllBytes(bundle), File.ReadAllBytes(zip));
        Assert.Equal([zip], Directory.GetFiles(Path.GetDirectoryName(zip)!));
        SyncStore.RemoveReceived(bundle);
        Assert.True(File.Exists(bundle));
        SyncStore.RemoveReceived(zip);
        Assert.False(Directory.Exists(Path.GetDirectoryName(zip)));

        SyncRow With(string name, string value)
        {
            var json = row.Json.DeepClone().AsObject();
            json[name] = value;
            return new SyncRow(json);
        }
        Assert.Equal("sha-mismatch", Reason(() => store.Receive(With("sha256", new string('0', 64)), Key)));
        Assert.Equal("bundle-path-invalid", Reason(() => store.Receive(With("path", "../../x.enc"), Key)));
        Assert.Equal("mac-mismatch", Reason(() => store.Receive(row, new byte[64])));
        File.Delete(OnDrive(row));
        Assert.Equal("bundle-missing", Reason(() => store.Receive(row, Key)));
    }

    [Fact]
    public void Divergence_allows_an_update_only_for_a_chat_that_did_not_move()
    {
        var row = new SyncRow(new JsonObject { ["chatKey"] = "claude:c", ["bundleId"] = "new" });
        var state = new Dictionary<string, SyncStateEntry> { ["claude:c"] = new("old", "c", "claude", "Default", 5000) };
        Assert.Equal("new", SyncStore.Divergence(row, false, null, state));
        Assert.Equal("diverged", SyncStore.Divergence(row, true, 5000, new Dictionary<string, SyncStateEntry>()));
        Assert.Equal("update", SyncStore.Divergence(row, true, 5000, state));
        Assert.Equal("diverged", SyncStore.Divergence(row, true, 5001, state));
        state["claude:c"] = state["claude:c"] with { LastBundleId = "new" };
        Assert.Equal("same", SyncStore.Divergence(row, true, 9999, state));
    }

    [Fact]
    public void A_damaged_state_file_is_an_empty_state()
    {
        var path = Path.Combine(tmp.Path, "switcher", "sync-state.json");
        Assert.Empty(store.State());
        store.SetState("claude:c", new("b", "c", "claude", "p", 7));
        Assert.Equal(7, store.State()["claude:c"].LocalActivityAtSync);
        File.WriteAllText(path, "{broken");
        Assert.Empty(store.State());
        Assert.Single(log);
    }

    [Fact]
    public void Old_bundles_go_except_those_another_machine_built_on()
    {
        var mine = Enumerable.Range(1, 5).Select(i => Push("local_c9", 100 * i)).ToList();
        Use(IdB);
        var theirs = Push("local_c9", 55, previous: mine[0].BundleId);
        Use(IdA);
        var theirIndex = File.ReadAllText(Index(IdB));

        store.RemoveOld();

        Assert.Equal([true, false, true, true, true], mine.Select(r => File.Exists(OnDrive(r))));
        Assert.True(File.Exists(OnDrive(theirs)));
        Assert.Equal(theirIndex, File.ReadAllText(Index(IdB)));
        Assert.Equal(4, File.ReadAllLines(Index(IdA)).Length);
        store.RemoveOld();
        Assert.Equal(4, File.ReadAllLines(Index(IdA)).Length);
    }

    [Fact]
    public void A_locked_file_is_tried_again()
    {
        store.SetState("claude:c", new("b", "c", "claude", "p", 7));
        var path = Path.Combine(tmp.Path, "switcher", "sync-state.json");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => store.State());
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        // Let go by a thread of its own, once the new file waits beside the held one. A timer of the thread pool can come after
        // every try is spent; the long pause between tries is what a loaded machine has to let this thread run.
        var release = new Thread(() =>
        {
            var end = DateTime.UtcNow + TestWait.Guard;
            while (DateTime.UtcNow < end && !Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "sync-state.json.tmp-*").Any()) Thread.Sleep(1);
            Thread.Sleep(50);
            held.Dispose();
        });
        release.Start();
        new SyncStore(drive, new SyncSettings(settings, this), Path.GetDirectoryName(path)!, retryDelayMs: 500)
            .SetState("claude:d", new("b", "d", "claude", "p", null));
        release.Join();
        Assert.Equal(2, store.State().Count);
    }

    // both ways: each app pushes a chat into the same folder, and each reads the other's row, title and state
    [Fact]
    public void The_folder_is_shared_with_PowerShell()
    {
        var src = Path.Combine(TempFolder.AppFolder(), "..", "src");
        var home = Path.Combine(tmp.Path, "switcher");
        var fromCore = Push("local_core", 1000, title: "Made by Core");
        var bundle = Bundle("local_ps", "Made by PowerShell", 2000);
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            . '{{Path.Combine(src, "..", "tests", "_TestHelper.ps1")}}'
            . (Import-TestFunctions -Files @('{{Path.Combine(src, "..", "ClaudeSwitcher.ps1")}}') -Names @('Get-Setting', 'Set-Setting'))
            foreach ($f in 'Core', 'Sync.Crypto', 'Sync.Config', 'Sync.Store', 'Sync.Plan') { . "{{src}}\Harness.$f.ps1" }
            $script:ProfileRoot = '{{tmp.Path}}'; $script:SettingsPath = '{{settings.Path}}'; $script:SwitcherHome = '{{home}}'
            Set-Setting 'Sync.MachineId' '{{IdB}}'
            $key = [byte[]](0..63)
            $row = @(Get-SyncCatalog -Root '{{drive}}' -Key $key | Where-Object chatKey -eq 'claude:local_core')[0]
            $state = (Get-SyncState)['claude:local_core']
            "$($row.Title)|$($row.bundleId)|$($state.lastBundleId)|$($state.localActivityAtSync)"
            [void](Push-SyncBundle -Root '{{drive}}' -BundlePath '{{bundle}}' -Key $key -Chat ([pscustomobject]@{ ChatId = 'local_ps'; Title = 'x'; Activity = 2000; Profile = [pscustomobject]@{ Id = 'Default' } }))
            """;
        using var ps = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script])
            { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = ps.StandardOutput.ReadToEnd().Trim();
        var error = ps.StandardError.ReadToEnd();
        ps.WaitForExit();

        Assert.Equal("", error);
        Assert.Equal($"Made by Core|{fromCore.BundleId}|{fromCore.BundleId}|1000", output);
        var theirs = store.Catalog(Key)[0];
        Assert.Equal(("claude:local_ps", "Made by PowerShell", IdB), (theirs.Row.ChatKey, theirs.Title, theirs.Row.MachineId));
        Assert.Equal(theirs.Row.BundleId, store.State()["claude:local_ps"].LastBundleId);
        Assert.Equal(1000, store.State()["claude:local_core"].LocalActivityAtSync);
        SyncStore.RemoveReceived(store.Receive(theirs.Row, Key));
    }
}
