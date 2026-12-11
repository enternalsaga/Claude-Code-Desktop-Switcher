using System.Text.Json.Nodes;
using Switcher.Core;
using ZstdSharp;

namespace Switcher.Tests.Core;

/// <summary>Clear of a Codex chat by editing its files, over a temp CODEX_HOME built after the codex 0.174 schema.</summary>
public sealed partial class StorageClearerCodexFilesTests : IDisposable
{
    private const string A = "01a260aa-5382-7840-a5e7-a949e56ae8dd", B = "01a260aa-a689-7dd3-b47c-81f98d1e7447";
    internal static string Migrations(int count) =>
        "create table _sqlx_migrations (version bigint primary key, description text, installed_on timestamp, success boolean, checksum blob, execution_time bigint);" +
        string.Concat(Enumerable.Range(1, count).Select(n => $"insert into _sqlx_migrations (version) values ({n});"));
    internal static readonly string State = Migrations(64) +
        "create table threads (id text primary key, rollout_path text, title text, first_user_message text, preview text, history_mode text)";
    internal static readonly string History = Migrations(9) +
        "create table thread_history_projection_state (thread_id text primary key, next_rollout_byte_offset integer, next_rollout_ordinal integer);" +
        "create table thread_items (thread_id text, turn_id text, item_id text, rollout_ordinal integer, created_at_ms integer, item_json text, " +
        "item_type text, updated_at_ordinal integer, started_at_ms integer, completed_at_ms integer);" +
        "create table thread_realtime_items (thread_id text, item_id text, rollout_ordinal integer, created_at_ms integer, item_type text, item_json text);" +
        "create table thread_turns (thread_id text, turn_id text, rollout_ordinal integer, status text, error_json text, started_at integer, " +
        "completed_at integer, duration_ms integer, first_user_item_id text, final_agent_item_id text, rollout_byte_offset integer, " +
        "rollout_end_ordinal integer, rollout_end_byte_offset integer, root_turn_id text)";

    private readonly StorageFixture f = new();

    public void Dispose() => f.Dispose();

    private string Home => f.In("codex");
    private string StateFile => Path.Combine(Home, "state_5.sqlite");
    private string HistoryFile => Path.Combine(Home, "thread_history_1.sqlite");
    private string Rollout(string id) => Path.Combine(Home, "sessions", "2026", $"rollout-{id}.jsonl");

    private void Seed(string mode, string? state = null, string? history = null)
    {
        CodexFixture.Execute(Directory.CreateDirectory(Home).FullName + @"\state_5.sqlite", state ?? State);
        CodexFixture.Execute(HistoryFile, history ?? History);
        foreach (var id in new[] { A, B })
        {
            f.Temp.Write($@"codex\sessions\2026\rollout-{id}.jsonl", string.Concat(Lines(id, mode).Select(l => l + "\n")));
            CodexFixture.Execute(StateFile,
                $"insert into threads values ('{id}', '{Rollout(id).Replace("'", "''")}', 'MANGO {id}', 'MANGO', 'MANGO', '{mode}')");
            CodexFixture.Execute(HistoryFile,
                $"insert into thread_items (thread_id, item_json) values ('{id}', 'MANGO'); insert into thread_turns (thread_id) values ('{id}');" +
                $"insert into thread_realtime_items (thread_id) values ('{id}'); insert into thread_history_projection_state values ('{id}', 9, 9)");
        }
    }

    private static string[] Lines(string id, string mode)
    {
        var user = mode == "legacy"
            ? """{"timestamp":"t","type":"event_msg","payload":{"type":"user_message","message":"Remember MANGO","images":["x"],"text_elements":[]}}"""
            : """{"timestamp":"t","type":"event_msg","payload":{"type":"item_completed","item":{"type":"UserMessage","id":"i1","content":[{"type":"text","text":"Remember MANGO"},{"type":"image","url":"MANGO"}]}}}""";
        return
        [
            $$$"""{"timestamp":"t","type":"session_meta","payload":{"id":"{{{id}}}","cwd":"D:\\p"}}""",
            """{"timestamp":"t","type":"event_msg","payload":{"type":"task_started"}}""",
            user,
            """{"timestamp":"t","type":"response_item","payload":{"text":"MANGO is the word"}}""",
        ];
    }

    private static StorageSession Session(string id = A) => new("codex:" + id, "codex", id, "A chat", @"D:\p", null, 100, [], [new("Default", "Default")]);

    private StorageMachine Probes(Action<string>? recycle = null) => f.Probes with
    {
        Recycle = recycle ?? (path => { f.Recycled.Add(path); File.Delete(path); }),
    };

    private StorageResult Clear(StorageMachine? machine = null, ICodexReset? codex = null) =>
        Assert.Single(new StorageClearer(f.Roots with { CodexHomes = [new("Default", "Default", Home)] }, machine ?? Probes(), codex)
            .Clear([Session()], new()));

    private static List<string> Query(string database, string sql)
    {
        using var reader = new SqliteReader(database);
        return reader.Query(sql).Select(r => r.Values.First()?.ToString() ?? "").ToList();
    }

    private static List<string> Cached(string database, string id) => Query(database,
        $"select (select count(*) from thread_items where thread_id='{id}') || (select count(*) from thread_turns where thread_id='{id}') || " +
        $"(select count(*) from thread_realtime_items where thread_id='{id}') || (select count(*) from thread_history_projection_state where thread_id='{id}')");

    private IEnumerable<string> Leftovers() => Directory.EnumerateFiles(Home, "*.clearing*", SearchOption.AllDirectories);

    [Theory]
    [InlineData("paginated")]
    [InlineData("legacy")]
    public void OnlyThatChatIsEmptied(string mode)
    {
        Seed(mode);
        var other = File.ReadAllBytes(Rollout(B));
        var meta = File.ReadLines(Rollout(A)).First();

        var result = Clear();

        Assert.True(result.Ok, result.Reason);
        Assert.False(result.FreesNoSpace);
        Assert.Equal("the preview in Codex's list still shows the first message", result.Reason);
        var lines = File.ReadAllLines(Rollout(A));
        Assert.Equal(2, lines.Length);
        Assert.Equal(meta, lines[0]);
        Assert.DoesNotContain("MANGO", lines[1]);
        var payload = JsonNode.Parse(lines[1])!["payload"]!;
        Assert.Equal("(cleared)", mode == "legacy" ? (string?)payload["message"] : (string?)payload["item"]!["content"]![0]!["text"]);
        Assert.Equal(other, File.ReadAllBytes(Rollout(B)));
        Assert.Equal(["0000"], Cached(HistoryFile, A));
        Assert.Equal(["1111"], Cached(HistoryFile, B));
        Assert.Equal(["(cleared)|(cleared)|MANGO"], Query(StateFile, $"select title || '|' || first_user_message || '|' || preview from threads where id='{A}'"));
        Assert.Equal([$"MANGO {B}"], Query(StateFile, $"select title from threads where id='{B}'"));
        Assert.Equal([Rollout(A)], f.Recycled);
        Assert.Empty(result.Warnings);
        Assert.Empty(Leftovers());

        Assert.Equal("already-empty", Clear().Reason);
    }

    [Theory]
    [InlineData("alter table thread_items add column more text", null)]
    [InlineData("create table thread_notes (thread_id text)", null)]
    [InlineData(null, "alter table threads drop column first_user_message")]
    [InlineData("insert into _sqlx_migrations (version) values (10)", null)]
    [InlineData(null, "insert into _sqlx_migrations (version) values (65)")]
    public void AnUnknownSchemaIsLeftToCodex(string? history, string? state)
    {
        Seed("paginated", history: history is null ? null : History + "; " + history);
        if (state is not null) CodexFixture.Execute(StateFile, state);
        var before = (File.ReadAllBytes(Rollout(A)), File.ReadAllBytes(StateFile), File.ReadAllBytes(HistoryFile));

        // no app-server here: reaching the revert path is what the reason says
        var result = Clear();

        Assert.Equal((false, true, "clear-not-available: this Codex version cannot reset a chat"), (result.Ok, result.Skipped, result.Reason));
        Assert.Equal(before.Item1, File.ReadAllBytes(Rollout(A)));
        Assert.Equal(before.Item2, File.ReadAllBytes(StateFile));
        Assert.Equal(before.Item3, File.ReadAllBytes(HistoryFile));
        Assert.Empty(f.Recycled);
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void ARolloutWithoutAUserMessageIsLeftToCodex()
    {
        Seed("paginated");
        File.WriteAllText(Rollout(A), Lines(A, "paginated")[0] + "\n");

        Assert.Equal("clear-not-available: this Codex version cannot reset a chat", Clear().Reason);
        Assert.Empty(f.Recycled);
    }

    [Fact]
    public void TheSharedDatabasesAreEditedWhereTheyAreAndNeverCopied()
    {
        Seed("paginated");
        var shared = new[] { StateFile, HistoryFile };
        var before = shared.Select(File.ReadAllBytes).ToList();
        var rollout = File.ReadAllBytes(Rollout(A));
        List<byte[]> backups = [];
        // a handle that does not share delete: a file swapped in for either database would fail the clear
        using var held = new FileStream(StateFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var heldToo = new FileStream(HistoryFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        var result = Clear(Probes(path =>
        {
            foreach (var folder in Directory.GetDirectories(Path.GetTempPath(), "switcher-clear-*"))
                foreach (var file in Directory.GetFiles(folder))
                    try { backups.Add(File.ReadAllBytes(file)); }
                    catch (IOException) { } // another test's, already gone
            f.Recycled.Add(path);
            File.Delete(path);
        }));

        Assert.True(result.Ok, result.Reason);
        Assert.Equal([Rollout(A)], f.Recycled);
        Assert.Contains(backups, b => b.SequenceEqual(rollout));
        Assert.DoesNotContain(backups, b => before.Any(b.SequenceEqual));
    }

    [Fact]
    public void TheDeletedTextIsNotLeftInTheHistoryFile()
    {
        Seed("paginated");
        // in wal mode, as Codex writes it; long enough to fill pages that are freed as a whole
        CodexFixture.Execute(HistoryFile, "pragma journal_mode = wal;" +
            $"insert into thread_items (thread_id, item_json) values ('{A}', replace(hex(zeroblob(20000)), '00', 'GONEMARK'));" +
            $"insert into thread_items (thread_id, item_json) values ('{A}', 'GONEMARK');" +
            $"insert into thread_items (thread_id, item_json) values ('{B}', 'KEPTMARK')");
        string Bytes() => string.Concat(new[] { HistoryFile, HistoryFile + "-wal" }.Where(File.Exists)
            .Select(file => System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file))));
        Assert.Contains("GONEMARK", Bytes());

        Assert.True(Clear().Ok);

        Assert.DoesNotContain("GONEMARK", Bytes());
        Assert.Contains("KEPTMARK", Bytes());
    }

    [Fact]
    public void TheHistoryCacheIsNotReadAsAWholeToCheckIt()
    {
        // a row that integrity_check, and nothing a delete does, would report: NULL in a column that says NOT NULL
        Seed("paginated");
        CodexFixture.Execute(HistoryFile,
            $"insert into thread_realtime_items (thread_id, item_type) values ('{B}', null); pragma writable_schema = on;" +
            "update sqlite_master set sql = replace(sql, 'item_type text,', 'item_type text not null,') where name = 'thread_realtime_items'");
        Assert.NotEqual(["ok"], Query(HistoryFile, "pragma integrity_check"));

        var result = Clear();

        Assert.True(result.Ok, result.Reason);
        Assert.Equal(["0000"], Cached(HistoryFile, A));
    }

    [Fact]
    public void TheHistoryCacheIsNotRebuilt()
    {
        Seed("paginated");
        // enough for many pages: a VACUUM would give them back and shrink the file
        CodexFixture.Execute(HistoryFile, $"insert into thread_items (thread_id, item_json) values ('{A}', hex(zeroblob(500000)))");
        var size = new FileInfo(HistoryFile).Length;

        Assert.True(Clear().Ok);

        Assert.Equal(["0000"], Cached(HistoryFile, A));
        Assert.Equal(size, new FileInfo(HistoryFile).Length);
    }

    [Fact]
    public void ARolloutThatCannotBeSwappedStaysAsItWas()
    {
        Seed("paginated");
        var rollout = File.ReadAllBytes(Rollout(A));
        var state = File.ReadAllBytes(StateFile);

        var result = Clear(Probes(_ => throw new IOException("in use")));

        Assert.Equal((false, false, "in use"), (result.Ok, result.Skipped, result.Reason));
        Assert.Equal(rollout, File.ReadAllBytes(Rollout(A)));
        Assert.Equal(state, File.ReadAllBytes(StateFile));
        // the cache was already committed; Codex rebuilds it from the rollout
        Assert.Equal(["0000"], Cached(HistoryFile, A));
        Assert.Equal(["1111"], Cached(HistoryFile, B));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void ATitleThatCannotBeUpdatedIsOnlyAWarning()
    {
        Seed("paginated");
        CodexFixture.Execute(StateFile, "create trigger no before update on threads begin select raise(abort, 'no'); end");

        var result = Clear();

        Assert.True(result.Ok, result.Reason);
        Assert.StartsWith("The chat is cleared, but its title could not be updated", Assert.Single(result.Warnings));
        Assert.Equal(2, File.ReadAllLines(Rollout(A)).Length);
        Assert.Equal([$"MANGO {A}"], Query(StateFile, $"select title from threads where id='{A}'"));
    }

    // as Codex leaves an older chat: threads.rollout_path still names the .jsonl, only the .jsonl.zst is there
    private string Compress(string id)
    {
        using var compressor = new Compressor();
        File.WriteAllBytes(Rollout(id) + ".zst", compressor.Wrap(File.ReadAllBytes(Rollout(id))).ToArray());
        File.Delete(Rollout(id));
        return Rollout(id) + ".zst";
    }

    [Theory]
    [InlineData("paginated")]
    [InlineData("legacy")]
    public void ACompressedRolloutIsClearedAndStaysCompressed(string mode)
    {
        Seed(mode);
        var packed = Compress(A);
        var other = File.ReadAllBytes(Compress(B));

        var result = Clear();

        Assert.True(result.Ok, result.Reason);
        var lines = CodexRollout.ReadText(packed).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains("session_meta", lines[0]);
        Assert.Contains("(cleared)", lines[1]);
        Assert.DoesNotContain("MANGO", lines[1]);
        Assert.Equal([0x28, 0xB5, 0x2F, 0xFD], File.ReadAllBytes(packed).Take(4).Select(b => (int)b));
        Assert.False(File.Exists(Rollout(A)));
        Assert.Equal(other, File.ReadAllBytes(Rollout(B) + ".zst"));
        Assert.Equal([packed], f.Recycled);
        Assert.Equal(["0000"], Cached(HistoryFile, A));
        Assert.Empty(Leftovers());
        Assert.Equal("already-empty", Clear().Reason);
    }

    [Fact]
    public void AHeldCompressedRolloutIsAnOpenChat()
    {
        Seed("paginated");
        var packed = Compress(A);
        var before = File.ReadAllBytes(packed);
        using (new FileStream(packed, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var result = Clear(RealLocks());

            Assert.Equal((false, true, "The chat is open in Codex"), (result.Ok, result.Skipped, result.Reason));
        }
        Assert.Equal(before, File.ReadAllBytes(packed));
        Assert.Equal(["1111"], Cached(HistoryFile, A));
        Assert.Empty(f.Recycled);
    }

    [Theory]
    [InlineData("not zstd at all")]
    [InlineData("")]
    public void ADamagedCompressedRolloutIsLeftToCodex(string content)
    {
        Seed("paginated");
        var packed = Compress(A);
        File.WriteAllText(packed, content);

        Assert.Equal("clear-not-available: this Codex version cannot reset a chat", Clear().Reason);
        Assert.Equal(content, File.ReadAllText(packed));
        Assert.Empty(f.Recycled);
        Assert.Equal(["1111"], Cached(HistoryFile, A));
        Assert.Empty(Leftovers());
    }

    // the plain rollout beside a .zst of the same chat
    private string Both()
    {
        var plain = File.ReadAllBytes(Rollout(A));
        var packed = Compress(A);
        File.WriteAllBytes(Rollout(A), plain);
        return packed;
    }

    [Fact]
    public void ACompressedTwinGoesWithThePlainRollout()
    {
        Seed("paginated");
        var packed = Both();
        var clearer = new StorageClearer(f.Roots with { CodexHomes = [new("Default", "Default", Home)] }, Probes());
        Assert.Equal(new FileInfo(Rollout(A)).Length + new FileInfo(packed).Length, clearer.Preview(Session(), new()).Bytes);

        var result = Clear();

        Assert.True(result.Ok, result.Reason);
        Assert.Equal(2, File.ReadAllLines(Rollout(A)).Length);
        Assert.False(File.Exists(packed));
        Assert.Equal([Rollout(A), packed], f.Recycled);
        Assert.Equal("already-empty", Clear().Reason);
    }

    [Fact]
    public void ATwinLeftBesideAClearedRolloutStillGoes()
    {
        Seed("paginated");
        var packed = Compress(A);
        var old = File.ReadAllBytes(packed);
        Assert.True(Clear().Ok);
        // plain beside the old .zst, as if the clear had left it there
        File.WriteAllText(Rollout(A), CodexRollout.ReadText(packed));
        File.WriteAllBytes(packed, old);

        var result = Clear();

        Assert.True(result.Ok, result.Reason);
        Assert.False(File.Exists(packed));
    }

    [Fact]
    public void AHeldTwinIsAnOpenChat()
    {
        Seed("paginated");
        var packed = Both();
        using var held = new FileStream(packed, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        Assert.Equal("The chat is open in Codex", Clear(RealLocks()).Reason);
        Assert.Empty(f.Recycled);
    }

    [Fact]
    public void BothFormsComeBackWhenTheSwapFails()
    {
        Seed("paginated");
        var packed = Both();
        var before = (File.ReadAllBytes(Rollout(A)), File.ReadAllBytes(packed));

        var result = Clear(Probes(path =>
        {
            if (path == packed) throw new IOException("in use");
            File.Delete(path);
        }));

        Assert.Equal((false, "in use"), (result.Ok, result.Reason));
        Assert.Equal(before.Item1, File.ReadAllBytes(Rollout(A)));
        Assert.Equal(before.Item2, File.ReadAllBytes(packed));
    }

    [Fact]
    public void ThePlanOfACompressedChatIsItsOwnBytes()
    {
        Seed("paginated");
        var packed = Compress(A);
        var clearer = new StorageClearer(f.Roots with { CodexHomes = [new("Default", "Default", Home)] }, Probes());

        var preview = clearer.Preview(Session(), new(new StorageRunning(Codex: ["Default"])));

        Assert.Equal(("", new FileInfo(packed).Length, false), (preview.Refusal, preview.Bytes, preview.FreesNoSpace));
    }

    private const string CacheOnly = "only Codex's cached copy existed; it is removed";

    private StorageResult ClearGone(StorageGuardOptions? options = null) => Assert.Single(
        new StorageClearer(f.Roots with { CodexHomes = [new("Default", "Default", Home)] }, Probes()) { BusyTimeoutMs = 200 }
            .Clear([Session()], options ?? new()));

    [Fact]
    public void AThreadWithoutARolloutLosesItsCacheRowsAndTitle()
    {
        Seed("paginated");
        File.Delete(Rollout(A));
        var other = File.ReadAllBytes(Rollout(B));

        var result = ClearGone(new(new StorageRunning(Codex: ["Default"])));

        Assert.Equal((true, true, CacheOnly), (result.Ok, result.FreesNoSpace, result.Reason));
        Assert.Empty(result.Warnings);
        Assert.Equal(["0000"], Cached(HistoryFile, A));
        Assert.Equal(["1111"], Cached(HistoryFile, B));
        Assert.Equal(["(cleared)|(cleared)"], Query(StateFile, $"select title || '|' || first_user_message from threads where id='{A}'"));
        Assert.Equal([$"MANGO {B}"], Query(StateFile, $"select title from threads where id='{B}'"));
        Assert.Equal(other, File.ReadAllBytes(Rollout(B)));
        Assert.False(File.Exists(Rollout(A)));
        Assert.Empty(f.Recycled);
        Assert.Equal("already-empty", ClearGone().Reason);
    }

    [Fact]
    public void ACacheThatIsBusyLeavesAThreadWithoutARolloutAsItWas()
    {
        Seed("paginated");
        File.Delete(Rollout(A));
        CodexFixture.Execute(HistoryFile, "pragma journal_mode = wal");
        using (new Held(HistoryFile, "begin immediate"))
        {
            var result = ClearGone();

            Assert.Equal((false, true, "Codex is busy; try again"), (result.Ok, result.Skipped, result.Reason));
        }
        Assert.Equal(["1111"], Cached(HistoryFile, A));
        Assert.Equal([$"MANGO {A}"], Query(StateFile, $"select title from threads where id='{A}'"));
    }

    [Fact]
    public void AThreadWithoutARolloutFreesNoSpaceInThePlanWhileCodexRuns()
    {
        Seed("paginated");
        File.Delete(Rollout(A));
        var clearer = new StorageClearer(f.Roots with { CodexHomes = [new("Default", "Default", Home)] }, Probes());

        var preview = clearer.Preview(Session(), new(new StorageRunning(Codex: ["Default"])));

        Assert.Equal(("", 0L, true), (preview.Refusal, preview.Bytes, preview.FreesNoSpace));
        Assert.Equal(["1111"], Cached(HistoryFile, A));
    }

    // Opt-in, not part of the check: SWITCHER_CODEX_CLEAR = "<throwaway CODEX_HOME below %TEMP%>|<thread id>,...[|zst]";
    // zst compresses the rollouts of those threads first, as Codex does with older ones
    [Fact]
    public void TheFilesOfARealCodexHomeAreCleared()
    {
        if (Environment.GetEnvironmentVariable("SWITCHER_CODEX_CLEAR")?.Split('|') is not [var home, var threads, .. var options]) return;
        Assert.StartsWith(Path.GetTempPath(), Path.GetFullPath(home), StringComparison.OrdinalIgnoreCase);
        var packed = new List<string>();
        if (options is ["zst"])
            foreach (var id in threads.Split(','))
                foreach (var plain in Directory.GetFiles(Path.Combine(home, "sessions"), $"*-{id}.jsonl", SearchOption.AllDirectories))
                {
                    using var compressor = new Compressor();
                    File.WriteAllBytes(plain + ".zst", compressor.Wrap(File.ReadAllBytes(plain)).ToArray());
                    File.Delete(plain);
                    packed.Add(plain);
                }
        var machine = StorageGuard.ThisComputer(() => []) with { Clock = () => DateTimeOffset.UtcNow.AddDays(1) };
        var clearer = new StorageClearer(f.Roots with { CodexHomes = [new("Default", "Default", home)] }, machine);
        var sessions = threads.Split(',').Select(id => Session(id)).ToList();

        Assert.All(clearer.Clear(sessions, new()), r => Assert.True(r.Ok, r.Reason));
        Assert.All(clearer.Clear(sessions, new()), r => Assert.Equal("already-empty", r.Reason));
        if (options is ["zst"]) Assert.Equal(sessions.Count, packed.Count);
        foreach (var plain in packed)
        {
            Assert.False(File.Exists(plain));
            Assert.DoesNotContain("OLDMARK", CodexRollout.ReadText(plain + ".zst"));
        }
    }
}
