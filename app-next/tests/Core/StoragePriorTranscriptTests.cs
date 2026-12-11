using System.Text.Json;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>
/// UI-27: a resumed Desktop chat has a new transcript and its record lists the old ones in priorCliSessionIds. They belong to
/// the chat, not to a "CLI only" row of their own. Temp folders only.
/// </summary>
public sealed class StoragePriorTranscriptTests : IDisposable
{
    private const string Current = "00000000-0000-4000-8000-000000000005";
    private static readonly string[] Prior = [.. Enumerable.Range(1, 4).Select(i => $"00000000-0000-4000-8000-00000000000{i}")];
    private static readonly DateTime Old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly StorageFixture f = new();

    public void Dispose() => f.Dispose();

    private StorageRoots Roots => new(f.Projects, [new("Work", "Work", f.SessionRoot, true), new("Two", "Two", f.In("Two", "claude-code-sessions"), false)], [], []);

    // the fixture's recycle bin takes files only; a session also has folders
    private StorageMachine Probes => f.Probes with
    {
        Recycle = path =>
        {
            f.Recycled.Add(path);
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else File.Delete(path);
        },
    };

    private LocalArchiveStore Local() => new(f.Store, "this", () => f.Now);

    private string Transcript(string id) => Path.Combine(f.Projects, "D--p", id + ".jsonl");

    // the day says which message is the newest; every transcript has a tool output big enough to trim
    private void Chat(string id, int day)
    {
        var at = $"2026-11-{day:00}T10:00:00Z";
        var path = f.Temp.Write($@".claude\projects\D--p\{id}.jsonl",
            $$$"""{"type":"user","cwd":"D:\\p","sessionId":"{{{id}}}","timestamp":"{{{at}}}","message":{"role":"user","content":"Fix the build."}}""" + "\n" +
            $$$"""{"type":"assistant","timestamp":"{{{at}}}","message":{"role":"assistant","content":[{"type":"tool_use","id":"t1","name":"Bash","input":{"command":"make"}}]}}""" + "\n" +
            $$$"""{"type":"user","timestamp":"{{{at}}}","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","content":"{{{new string('z', 20000)}}}"}]}}""" + "\n");
        var tool = f.Temp.Write($@".claude\projects\D--p\{id}\tool-results\big.txt", new string('y', 20000));
        File.SetLastWriteTimeUtc(path, Old);
        File.SetLastWriteTimeUtc(tool, Old);
    }

    private void Record(string profile, string name, string current, int activityDay, params string[] prior)
    {
        var at = new DateTimeOffset(2026, 11, activityDay, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var path = f.Temp.Write($@"{profile}\claude-code-sessions\acc\org\{name}.json",
            $$"""{"cliSessionId":"{{current}}","title":"watch","cwd":"D:\\p","lastActivityAt":{{at}},"priorCliSessionIds":[{{string.Join(',', prior.Select(p => $"\"{p}\""))}}]}""");
        File.SetLastWriteTimeUtc(path, Old);
    }

    // the owner's chat: five transcripts, the third one with the newest message
    private StorageSession Five()
    {
        for (var i = 0; i < Prior.Length; i++) Chat(Prior[i], i == 2 ? 20 : i + 1);
        Chat(Current, 10);
        Record("Work", "local_1", Current, 9, Prior);
        return Assert.Single(Scan());
    }

    private List<StorageSession> Scan() => [.. StorageInventory.Get(Roots).Sessions];

    private static string Roles(StorageSession s) => string.Join(" ", s.Parts.GroupBy(p => p.Role).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}:{g.Count()}"));

    private long TranscriptBytes(params string[] ids) => ids.Sum(id => new FileInfo(Transcript(id)).Length + 20000);

    [Fact]
    public void TheEarlierTranscriptsAreOneRowWithTheirChat()
    {
        var session = Five();

        Assert.Equal("claude:" + Current, session.Key);
        Assert.Equal("Work", Assert.Single(session.Profiles).Name);
        Assert.Equal("cli-dir:1 prior-cli-dir:4 prior-transcript:4 profile-meta:1 transcript:1", Roles(session));
        Assert.Equal(StorageMetaReader.Milliseconds("2026-11-20T10:00:00Z"), session.LastActivity);
        Assert.Equal(TranscriptBytes([Current, .. Prior]) + session.Parts.Single(p => p.Role == "profile-meta").Bytes, session.Bytes);
    }

    [Fact]
    public void AnIdThatIsCurrentSomewhereStaysItsOwnRowAndTheNewestRecordOwnsTheRest()
    {
        foreach (var id in (string[])[.. Prior, Current]) Chat(id, 1);
        // the older copy of the same chat in another account
        Record("Two", "local_2", Prior[3], 5, Prior[0], Prior[1]);
        Record("Work", "local_1", Current, 9, Prior);

        var rows = Scan().ToDictionary(s => s.Id);

        Assert.Equal([Prior[3], Current], rows.Keys.Order());
        Assert.Equal("cli-dir:1 profile-meta:1 transcript:1", Roles(rows[Prior[3]]));
        Assert.Equal("cli-dir:1 prior-cli-dir:3 prior-transcript:3 profile-meta:1 transcript:1", Roles(rows[Current]));
    }

    [Fact]
    public void APriorIdWithoutATranscriptAddsNothing()
    {
        Chat(Current, 1);
        Record("Work", "local_1", Current, 9, Prior[0]);

        Assert.Equal("cli-dir:1 profile-meta:1 transcript:1", Roles(Assert.Single(Scan())));
    }

    [Fact]
    public void WithARecordThatCannotBeReadNothingIsJoinedAndNothingMayGo()
    {
        Chat(Prior[0], 1);
        Chat(Current, 1);
        Record("Work", "local_1", Current, 9, Prior[0]);
        f.Temp.Write(@"Two\claude-code-sessions\acc\org\local_2.json", "{ half");

        var orphan = Scan().Single(s => s.Id == Prior[0]);

        Assert.True(orphan.Is.DbUnreadable);
    }

    // the cache of an earlier version has no prior ids: it must be read again, not trusted
    [Fact]
    public void ACacheWrittenBeforeThisIsReadAgain()
    {
        var path = f.Temp.Write("local_old.json", """{"cliSessionId":"x","priorCliSessionIds":["y"]}""");
        var info = new FileInfo(path);
        var cache = f.Temp.Write("cache.json", JsonSerializer.Serialize(new
        {
            version = 1,
            entries = new Dictionary<string, object>
            {
                [path] = new { size = info.Length, mtimeTicks = info.LastWriteTimeUtc.Ticks, meta = new { cli = "x" } },
            },
        }));

        var meta = ScanCache.Load(cache).Get(path, info.Length, info.LastWriteTimeUtc.Ticks, StorageMetaReader.Local);

        Assert.Equal(["y"], meta.Prior!);
    }

    [Fact]
    public void ArchiveTakesEveryPartAndRestoreBringsThemBack()
    {
        var session = Five();
        var before = f.Files().Keys.Concat(Directory.GetFiles(f.In("Work"), "*", SearchOption.AllDirectories).Select(p => p[f.Temp.Path.Length..])).Distinct().Order().ToList();

        var done = Assert.Single(new StorageArchiver(Roots, Probes, f.Work).Archive([session], Local(), StorageFixture.Machine, new()));
        Assert.True(done.Ok, done.Reason);
        Assert.Empty(Directory.GetFiles(f.Projects, "*", SearchOption.AllDirectories));

        var row = Assert.Single(Local().List());
        var back = Assert.Single(new StorageRestore(Roots, Probes).Restore([new(row.Key, row)], Local()));
        Assert.True(back.Ok, back.Reason);
        Assert.Equal(before, f.Files().Keys.Order().ToList());
    }

    [Fact]
    public void DeleteRecyclesEveryPart()
    {
        var session = Five();

        var done = Assert.Single(new StorageArchiver(Roots, Probes, f.Work).Delete([session], new()));

        Assert.True(done.Ok, done.Reason);
        Assert.Equal(session.Parts.Select(p => p.Path).Order(), f.Recycled.Order());
    }

    [Fact]
    public void ClearTakesOnlyTheCurrentTranscript()
    {
        var session = Five();
        var clearer = new StorageClearer(Roots, Probes);

        Assert.Equal(TranscriptBytes(Current), clearer.Preview(session, new()).Bytes);
        Assert.True(Assert.Single(clearer.Clear([session], new())).Ok);

        Assert.Equal([Path.Combine(f.Projects, "D--p", Current), Transcript(Current)], f.Recycled);
        Assert.All(Prior, id => Assert.True(new FileInfo(Transcript(id)).Length > 20000));
    }

    [Fact]
    public void TrimCutsOnlyTheCurrentTranscript()
    {
        var session = Five();
        var before = Prior.Select(id => File.ReadAllText(Transcript(id))).ToList();

        var result = Assert.Single(new StorageTrimmer(Probes, f.Work).Trim([session], Local(), StorageFixture.Machine, inPlace: true, new()));

        Assert.True(result.Ok, result.Reason);
        Assert.Equal(2, result.Items);
        Assert.Equal(before, Prior.Select(id => File.ReadAllText(Transcript(id))));
    }

    [Fact]
    public void ACopyAndASummaryCountTheCurrentTranscriptOnly()
    {
        var session = Five();
        var current = session.Parts.Where(p => !p.Role.StartsWith("prior-", StringComparison.Ordinal)).Sum(p => p.Bytes);

        var copy = Assert.Single(new StorageTrimmer(Probes, f.Work).Trim([session], Local(), StorageFixture.Machine, inPlace: false, new()));
        var plan = Assert.Single(new StorageSummarizer(Probes, f.Work, ["claude"], (_, _, _, _) => "").Plan([session]));

        Assert.Equal(current, copy.BytesBefore);
        Assert.Equal(new FileInfo(Transcript(Current)).Length, plan.InputChars);
    }
}
