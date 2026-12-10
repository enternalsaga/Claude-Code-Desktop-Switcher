using System.Diagnostics;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>
/// Sources, pins and mirror files are in a temp folder. The transcript reader is a double (each line of the source is one
/// user entry) and so is the Codex import.
/// </summary>
public sealed class MirrorTests : IDisposable
{
    private readonly TempFolder tmp = new();
    private DateTimeOffset now = DateTimeOffset.UtcNow;

    private string Dir => Path.Combine(tmp.Path, "live-mirror");
    private string Source => Path.Combine(tmp.Path, ".claude", "projects", "D--p", "cli-1.jsonl");

    public void Dispose() => tmp.Dispose();

    private static List<TranscriptEntry> Lines(string harness, string path, string chatId) =>
        File.ReadAllLines(path).Select(l => new TranscriptEntry("user", l)).ToList();

    private MirrorChat Chat(string id = "local_1")
    {
        tmp.Write(@".claude\projects\D--p\cli-1.jsonl", "Fix the build\n");
        return new("claude", id, "Build", @"D:\p", "Work", "cli-1", Path.Combine(tmp.Path, ".claude"));
    }

    private static JsonNode Golden(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "McpMirror", name + ".json")))!;

    private static string Text(JsonNode node, string name) => node[name]!.GetValue<string>();

    [Fact]
    public void IdsStatusTextAndThePromptAreAsInPowerShell()
    {
        foreach (var row in Golden("ids").AsArray())
            Assert.Equal(Text(row!, "id"), MirrorPins.McpId(Text(row!, "harness"), Text(row!, "source"), Text(row!, "fallback")));
        foreach (var row in Golden("status").AsArray())
            Assert.Equal(Text(row!, "text"), MirrorStatus.Text(Text(row!, "state"), Text(row!, "error"), row!["sync"]!.GetValue<bool>(), Text(row, "status"),
                syncPending: row["pending"]!.GetValue<bool>()));
        var pin = new MirrorPin { Harness = "claude", Id = "local_1", McpId = "abc", Title = "Fix the build", MirrorPath = @"C:\m\claude-local_1.md" };
        Assert.Equal(Text(Golden("prompt"), "text"), MirrorPins.HandoffPrompt(pin));
    }

    [Fact]
    public void PinsWrittenByPowerShellAreRead()
    {
        tmp.Write(@"live-mirror\pins.json", Text(Golden("pins"), "text"));
        var pin = Assert.Single(MirrorPins.Read(Dir));
        Assert.Equal(("claude", "local_1", "abc", "Work", "A \"b\" <c>"), (pin.Harness, pin.Id, pin.McpId, pin.ProfileId, pin.Title));
        Assert.Equal((true, "p1", "imported", 5_000_000_000L, 638000000000000000L), (pin.CodexSync, pin.CodexProfileId, pin.CodexSyncStatus, pin.LastSize, pin.LastTicks));
        Assert.StartsWith("2026-12-10T04:22:24", pin.CodexSyncAt);
    }

    [Fact]
    public void PinsWrittenByCoreAreReadByPowerShell()
    {
        MirrorPins.Add(Dir, Chat());
        var src = Path.Combine(Path.GetDirectoryName(TempFolder.AppFolder())!, "src", "Harness.Mirror.ps1");
        var script = tmp.Write("cross.ps1", $"$ErrorActionPreference = 'Stop'\r\n. '{src}'\r\n$p = @(Read-MirrorPins -Dir '{Dir}')\r\n" +
            "'{0}|{1}|{2}|{3}|{4}' -f $p.Count, $p[0].id, $p[0].mcpId, $p[0].codexSync, $p[0].state\r\n");
        var start = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"")
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        start.Environment.Remove("PSModulePath");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        Assert.Equal("1|local_1|cli-1|False|ok", output);
    }

    [Fact]
    public void AtMostFiveChatsArePinnedAndOnlyWithASource()
    {
        for (var i = 1; i <= 5; i++) MirrorPins.Add(Dir, Chat("local_" + i));
        Assert.Equal("already-pinned", Assert.Throws<InvalidOperationException>(() => MirrorPins.Add(Dir, Chat("local_1"))).Message);
        Assert.Equal("pin-limit", Assert.Throws<InvalidOperationException>(() => MirrorPins.Add(Dir, Chat("local_6"))).Message);
        MirrorPins.Remove(Dir, "claude", "local_5");
        Assert.Equal(4, MirrorPins.Read(Dir).Count);
        Assert.Equal("no-source", Assert.Throws<InvalidOperationException>(() => MirrorPins.Add(Dir, Chat("local_6") with { CliSessionId = "..\\x" })).Message);
        Assert.Null(MirrorPins.Source(new("antigravity", "..", DataDir: tmp.Path)));
    }

    [Fact]
    public void AMirrorIsRedactedAndRewrittenOnlyWhenItsSourceChanged()
    {
        var pin = MirrorPins.Add(Dir, Chat());
        File.AppendAllText(Source, "token ghp_abcdefghijklmnopqrstuvwxyz0123456789\n");

        Assert.Equal("written", MirrorExport.Export(pin, Lines, now));
        var mirror = File.ReadAllText(pin.MirrorPath);
        Assert.StartsWith("<!-- live mirror, updated ", mirror);
        Assert.Contains("Fix the build", mirror);
        Assert.DoesNotContain("ghp_abcdefghij", mirror);
        Assert.Equal("unchanged", MirrorExport.Export(pin, Lines, now));

        File.AppendAllText(Source, "last line\n");
        Assert.Equal("written", MirrorExport.Export(pin, Lines, now, largeThreshold: 20, tailWindow: 15));
        var tail = File.ReadAllText(pin.MirrorPath);
        Assert.Contains("> Note: Source file exceeds 50 MB", tail);
        Assert.Contains("last line", tail);
        Assert.DoesNotContain("Fix the build\n", tail[tail.IndexOf("## Recent", StringComparison.Ordinal)..]);

        File.Delete(Source);
        Assert.Equal(("missing", "missing"), (MirrorExport.Export(pin, Lines, now), pin.State));
    }

    [Fact]
    public void TheServiceExportsAfterAQuietTwoSeconds()
    {
        using var service = new MirrorService(Dir, Lines, clock: () => now);
        service.Start();
        var pin = service.Pin(Chat());
        Assert.StartsWith("Live, updated ", service.StatusText("claude", "local_1"));

        File.AppendAllText(Source, "more work\n");
        service.Changed(pin.Key);
        service.Tick();
        Assert.DoesNotContain("more work", File.ReadAllText(pin.MirrorPath));
        now += TimeSpan.FromSeconds(3);
        service.Tick();
        Assert.Contains("more work", File.ReadAllText(pin.MirrorPath));
        Assert.Equal(new FileInfo(Source).Length, Assert.Single(MirrorPins.Read(Dir)).LastSize);

        service.Unpin("claude", "local_1");
        Assert.Empty(service.Pins);
        Assert.Equal("", service.StatusText("claude", "local_1"));
    }

    [Fact]
    public void ASyncToCodexWaitsForAQuietMinuteAndBacksOffAfterAnError()
    {
        var calls = new List<string>();
        var answer = new TaskCompletionSource<string>();
        using var service = new MirrorService(Dir, Lines, (source, profile, _) =>
        {
            lock (calls) calls.Add(profile);
            return answer.Task;
        }, () => [new("default", true), new("p1", false)], () => now);
        service.Pin(Chat());

        void Run(int seconds)
        {
            now += TimeSpan.FromSeconds(seconds);
            service.Tick();
        }
        int Calls()
        {
            lock (calls) return calls.Count;
        }
        void Settle(int count) => Assert.True(SpinWait.SpinUntil(() => Calls() == count, 5000));

        service.SetCodexSync("claude", "local_1", "p1");
        Run(59);
        Assert.Equal(0, Calls());
        Run(2);
        Settle(1);
        Assert.Equal("p1", calls[0]);
        answer.SetException(new IOException("codex said no"));
        Run(1);
        Assert.Equal("codex said no", service.StatusText("claude", "local_1"));
        Run(200);
        Assert.Equal(1, Calls());
        answer = new TaskCompletionSource<string>();
        answer.SetResult("imported");
        Run(101);
        Settle(2);
        SpinWait.SpinUntil(() => { service.Tick(); return service.StatusText("claude", "local_1").StartsWith("Synced", StringComparison.Ordinal); }, 5000);
        Assert.StartsWith("Synced to Codex ", service.StatusText("claude", "local_1"));
        Assert.Equal("imported", Assert.Single(MirrorPins.Read(Dir)).CodexSyncStatus);

        service.SetCodexSync("claude", "local_1", null);
        Run(120);
        Assert.Equal(2, Calls());
    }

    [Fact]
    public void TheDefaultReaderReadsEveryHarnessAndSaysSoForAnUnknownOne()
    {
        var path = tmp.Write("a.jsonl", """{"type":"user","message":{"role":"user","content":"Hello."}}""" + "\n");
        var reader = MirrorReaders.Default();
        Assert.Equal("Hello.", Assert.Single(reader("claude", path, "x")).Text);
        var rollout = tmp.Write("r.jsonl", """{"type":"response_item","payload":{"type":"message","role":"user","content":[{"text":"From Codex."}]}}""" + "\n");
        Assert.Equal("From Codex.", Assert.Single(reader("codex", rollout, "x")).Text);
        var agy = tmp.Write("g.jsonl", """{"type":"USER_INPUT","content":"From Antigravity."}""" + "\n");
        Assert.Equal("From Antigravity.", Assert.Single(reader("antigravity", agy, "x")).Text);
        Assert.StartsWith("transcript-missing", Assert.Throws<IOException>(() => reader("other", path, "x")).Message);

        var pin = new MirrorPin { Harness = "other", Id = "c1", SourcePath = path, MirrorPath = Path.Combine(Dir, "other-c1.md") };
        MirrorPins.Write(Dir, [pin]);
        using var service = new MirrorService(Dir, reader, clock: () => now);
        service.Start();
        Assert.StartsWith("transcript-missing", service.StatusText("other", "c1"));
        Assert.False(File.Exists(pin.MirrorPath));
    }

    [Fact]
    public void AChangeOfTheFileOnDiskReachesTheQueue()
    {
        using var service = new MirrorService(Dir, Lines, clock: () => now);
        var pin = service.Pin(Chat());
        File.AppendAllText(Source, "seen by the watcher\n");
        Assert.True(SpinWait.SpinUntil(() =>
        {
            now += TimeSpan.FromSeconds(3);
            service.Tick();
            return File.ReadAllText(pin.MirrorPath).Contains("seen by the watcher");
        }, 10000));
    }
}
