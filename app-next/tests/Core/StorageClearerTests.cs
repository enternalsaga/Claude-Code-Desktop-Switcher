using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Clear over a temp home. The Recycle Bin is a double that records and deletes inside the temp folder.</summary>
public sealed class StorageClearerTests : IDisposable
{
    private readonly StorageFixture f = new();
    private readonly StorageGuardOptions idle = new();

    public void Dispose() => f.Dispose();

    private static void Bin(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, true);
        else File.Delete(path);
    }

    private StorageMachine Probes(Action<string>? recycle = null) => f.Probes with
    {
        Recycle = recycle ?? (path => { f.Recycled.Add(path); Bin(path); }),
    };

    private IReadOnlyList<StorageResult> Clear(StorageMachine machine, params StorageSession[] sessions) =>
        new StorageClearer(f.Roots, machine).Clear(sessions, idle);

    // the fixture's session with a transcript as Claude Code writes it: lines before the first message carry no cwd
    private StorageSession Session()
    {
        var session = f.Session();
        File.WriteAllText(f.Transcript,
            """{"type":"queue-operation","operation":"enqueue","sessionId":"s1"}""" + "\n" +
            "not json\n" +
            """{"type":"user","parentUuid":null,"uuid":"u1","timestamp":"2026-01-02T03:04:05.000Z","cwd":"D:\\p","sessionId":"s1","gitBranch":"main","message":{"role":"user","content":"OLD secret prompt"}}""" + "\n" +
            """{"type":"assistant","cwd":"D:\\p","sessionId":"s1","message":{"role":"assistant","content":"OLD reply"}}""" + "\n");
        return session;
    }

    [Fact]
    public void TheTranscriptBecomesOneLineAndTheHistoryGoesToTheBin()
    {
        var session = Session();
        var record = File.ReadAllText(f.Meta);
        var folder = Path.GetDirectoryName(Path.GetDirectoryName(f.ToolFile))!;

        var result = Assert.Single(Clear(Probes(), session));

        Assert.True(result.Ok, result.Reason);
        var line = Assert.Single(File.ReadAllLines(f.Transcript));
        Assert.DoesNotContain("OLD", line);
        var node = JsonNode.Parse(line)!;
        Assert.Equal(("system", "History cleared", @"D:\p", "s1", "2026-01-02T03:04:05.000Z"),
            ((string)node["type"]!, (string)node["content"]!, (string)node["cwd"]!, (string)node["sessionId"]!, (string)node["timestamp"]!));
        Assert.NotEqual("u1", (string)node["uuid"]!);
        Assert.Equal([folder, f.Transcript], f.Recycled);
        Assert.False(Directory.Exists(folder));
        Assert.Equal(record, File.ReadAllText(f.Meta));
        Assert.Equal([f.Transcript], Directory.GetFiles(Path.GetDirectoryName(f.Transcript)!));
    }

    [Fact]
    public void ATranscriptWithoutACwdLineStaysAsItIs()
    {
        var session = f.Session(); // the fixture's lines carry no cwd
        var before = f.Files();

        var result = Assert.Single(Clear(Probes(), session));

        Assert.Equal((false, true, "no-cwd-line"), (result.Ok, result.Skipped, result.Reason));
        Assert.Equal(before, f.Files());
        Assert.Empty(f.Recycled);
    }

    [Fact]
    public void WhatWindowsWouldDeleteForGoodAndARecentSessionAreRefused()
    {
        var session = Session();
        var before = f.Files();

        f.Bin = new(DriveType.Fixed, false, 1, 1000);
        var nuke = Assert.Single(Clear(Probes(), session));
        Assert.StartsWith("recycle-refused: cannot go to the Recycle Bin", nuke.Reason);

        f.Bin = new(DriveType.Fixed, false, 0, 1000);
        f.Now = DateTimeOffset.UtcNow;
        var recent = Assert.Single(Clear(Probes(), session));
        Assert.True(recent.Skipped);
        Assert.StartsWith("Used in the last", recent.Reason);

        Assert.Equal(before, f.Files());
        Assert.Empty(f.Recycled);
        Assert.Equal([f.Transcript], Directory.GetFiles(Path.GetDirectoryName(f.Transcript)!));
    }

    [Fact]
    public void ATranscriptThatIsOnlyInTheCloudIsNotRead()
    {
        var session = Session();
        var before = f.Files();
        // Offline: the placeholder attribute a local file system lets a test set
        File.SetAttributes(f.Transcript, File.GetAttributes(f.Transcript) | FileAttributes.Offline);

        var result = Assert.Single(Clear(Probes(), session));

        Assert.True(result.Skipped);
        Assert.StartsWith("cloud-placeholder: ", result.Reason);
        Assert.Equal(before, f.Files());
        Assert.Empty(f.Recycled);
    }

    [Fact]
    public void CodexAndAntigravityAreRefused()
    {
        var session = Session();

        var results = Clear(Probes(), session with { Harness = "codex" }, session with { Harness = "antigravity" });

        Assert.Equal(["clear-not-available: Codex is not supported yet", "clear-not-available: Antigravity is not supported"],
            results.Select(r => r.Reason));
        Assert.Empty(f.Recycled);
    }

    [Theory]
    [InlineData("cli-dir")]
    [InlineData("transcript")]
    public void ARecycleThatFailsKeepsTheOriginalAndLeavesNoTempFile(string failing)
    {
        var session = Session();
        var original = File.ReadAllText(f.Transcript);
        var stuck = session.Parts.First(p => p.Role == failing).Path;

        var result = Assert.Single(Clear(Probes(path =>
        {
            if (path == stuck) throw new IOException("in use");
            Bin(path);
        }), session));

        Assert.Equal((false, "in use"), (result.Ok, result.Reason));
        Assert.Equal(original, File.ReadAllText(f.Transcript));
        Assert.Equal([f.Transcript], Directory.GetFiles(Path.GetDirectoryName(f.Transcript)!));
    }

    [Fact]
    public void OneThatFailsDoesNotStopTheNext()
    {
        var session = Session();
        var gone = session with { Key = "claude:gone", Parts = [new("transcript", Path.Combine(f.Projects, "D--p", "gone.jsonl"), "file")] };

        var results = Clear(Probes(), gone, session);

        Assert.False(results[0].Ok);
        Assert.True(results[1].Ok, results[1].Reason);
        Assert.Single(File.ReadAllLines(f.Transcript));
    }
}
