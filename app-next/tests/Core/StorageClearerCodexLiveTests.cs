using System.Runtime.InteropServices;
using System.Text;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Clear of a Codex chat while another process works on the same CODEX_HOME.</summary>
public sealed partial class StorageClearerCodexFilesTests
{
    // exclusive-open, as on a real machine: a handle held by the test counts
    private StorageMachine RealLocks() => Probes() with { Locked = StorageGuard.ThisComputer(() => []).Locked };

    private StorageResult ClearLive(StorageGuardOptions? options = null) => Assert.Single(
        new StorageClearer(f.Roots with { CodexHomes = [new("Default", "Default", Home)] }, RealLocks()) { BusyTimeoutMs = 200 }
            .Clear([Session() with { Parts = [new("rollout", Rollout(A), "file", new FileInfo(Rollout(A)).Length)] }],
                options ?? new(IncludeRecent: [Session().Key])));

    private void Wal() => CodexFixture.Execute(HistoryFile, "pragma journal_mode = wal");

    [Fact]
    public void DatabasesAnotherProcessHoldsAreNoReasonToRefuse()
    {
        Seed("paginated");
        using var state = new FileStream(StateFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var history = new FileStream(HistoryFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        var result = ClearLive(new(new StorageRunning(Codex: ["Default"]), IncludeRecent: [Session().Key]));

        Assert.True(result.Ok, result.Reason);
        Assert.Equal(["0000"], Cached(HistoryFile, A));
    }

    [Fact]
    public void AHeldRolloutIsAnOpenChat()
    {
        Seed("paginated");
        var rollout = File.ReadAllBytes(Rollout(A));
        using var held = new FileStream(Rollout(A), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        var result = ClearLive();

        Assert.Equal((false, true, "The chat is open in Codex"), (result.Ok, result.Skipped, result.Reason));
        Assert.Equal(["1111"], Cached(HistoryFile, A));
        Assert.Empty(f.Recycled);
        held.Dispose();
        Assert.Equal(rollout, File.ReadAllBytes(Rollout(A)));
    }

    [Fact]
    public void AWriteLockThatIsKeptMakesCodexBusyAndNothingChanges()
    {
        Seed("paginated");
        Wal();
        var rollout = File.ReadAllBytes(Rollout(A));
        using (new Held(HistoryFile, "begin immediate"))
        {
            var result = ClearLive();

            Assert.Equal((false, true, "Codex is busy; try again"), (result.Ok, result.Skipped, result.Reason));
        }
        Assert.Equal(rollout, File.ReadAllBytes(Rollout(A)));
        Assert.Equal(["1111"], Cached(HistoryFile, A));
        Assert.Equal([$"MANGO {A}"], Query(StateFile, $"select title from threads where id='{A}'"));
        Assert.Empty(f.Recycled);
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void AReaderThatKeepsTheLogOnlyPutsTheEraseOff()
    {
        Seed("paginated");
        Wal();
        using var reading = new Held(HistoryFile, "begin; select count(*) from thread_items");

        var result = ClearLive();

        Assert.True(result.Ok, result.Reason);
        Assert.EndsWith("; deleted text is erased from the file at Codex's next checkpoint", result.Reason);
        Assert.Empty(result.Warnings);
        Assert.Equal(2, File.ReadAllLines(Rollout(A)).Length);
    }

    private const string Edges = "create table thread_spawn_edges (parent_thread_id text, child_thread_id text, status text);" +
        "create table thread_read_receipts (thread_id text, first_unread_turn text);" +
        "create table thread_dynamic_tools (thread_id text, name text); create table thread_attachments (thread_id text, payload text)";

    private void SeedPointers()
    {
        CodexFixture.Execute(StateFile, Edges);
        CodexFixture.Execute(StateFile,
            $"insert into thread_spawn_edges values ('{A}', 'x', 'open'), ('x', '{A}', 'open'), ('{B}', 'y', 'open');" +
            string.Concat(new[] { "thread_read_receipts", "thread_dynamic_tools", "thread_attachments" }
                .Select(table => $"insert into {table} values ('{A}', 'MANGO'), ('{B}', 'MANGO');")));
    }

    private List<string> Pointers() => Query(StateFile,
        "select parent_thread_id || child_thread_id from thread_spawn_edges union all select thread_id from thread_read_receipts " +
        "union all select thread_id from thread_dynamic_tools union all select thread_id from thread_attachments");

    private StorageRemoval Delete() => new StorageRemover(f.Roots with { CodexHomes = [new("Default", "Default", Home)] }, Probes())
        .Remove(Session() with { Parts = [new("threads-row", StateFile, "row", Files: 0)] }, recycle: true);

    [Fact]
    public void DeletingAThreadWithoutARolloutRemovesItsRowsForGood()
    {
        Seed("paginated");
        SeedPointers();
        File.Delete(Rollout(A));

        Assert.Equal([A], Delete().Removed);

        Assert.Equal([B], Query(StateFile, "select id from threads"));
        Assert.Equal([B + "y", B, B, B], Pointers());
        Assert.Equal(["0000"], Cached(HistoryFile, A));
        Assert.Equal(["1111"], Cached(HistoryFile, B));
        Assert.True(File.Exists(Rollout(B)));
        Assert.Empty(f.Recycled);
    }

    [Fact]
    public void ABusyCacheLeavesAThreadThatWasToBeDeletedAsItWas()
    {
        Seed("paginated");
        SeedPointers();
        File.Delete(Rollout(A));
        Wal();
        using (new Held(HistoryFile, "begin immediate"))
            Assert.Equal("Codex is busy; try again", Assert.ThrowsAny<IOException>(() => Delete()).Message);

        Assert.Equal(2, Query(StateFile, "select id from threads").Count);
        Assert.Equal(9, Pointers().Count);
        Assert.Equal(["1111"], Cached(HistoryFile, A));
    }

    [Fact]
    public void ADeleteThatFindsCodexBusyIsSkipped()
    {
        Seed("paginated");
        File.Delete(Rollout(A));
        Wal();
        using var held = new Held(HistoryFile, "begin immediate");

        var result = Assert.Single(new StorageArchiver(f.Roots with { CodexHomes = [new("Default", "Default", Home)] }, Probes(), f.In("work"))
            .Delete([Session() with { Parts = [new("threads-row", StateFile, "row", Files: 0)] }], new()));

        Assert.Equal((false, true, "Codex is busy; try again"), (result.Ok, result.Skipped, result.Reason));
    }

    [Fact]
    public void AnArchiveNeverRemovesAThreadItHoldsNothingOf()
    {
        Seed("paginated");
        File.Delete(Rollout(A));
        var session = Session() with { Parts = [new("threads-row", StateFile, "row", Files: 0)] };
        var built = ArchiveFile.Create(session, f.In("work"), "machine", "20261211T000000000", DateTimeOffset.UtcNow);
        List<string> asked = [];
        var remover = new StorageRemover(f.Roots with { CodexHomes = [new("Default", "Default", Home)] },
            Probes() with { CodexRpc = (_, method, _) => asked.Add(method) });

        Assert.Contains("only Codex's cache has this chat", Assert.Throws<StorageException>(() => remover.Remove(session, false, built.Manifest)).Message);

        Assert.Empty(asked);
        Assert.Equal(2, Query(StateFile, "select id from threads").Count);
        Assert.Equal(["1111"], Cached(HistoryFile, A));
    }

    [Fact]
    public void AThreadWithItsRolloutIsNotDeletedFromTheDatabases()
    {
        Seed("paginated");

        // not cache-only: the old path, which finds no file in these parts
        Assert.Contains("recycle-refused", Assert.Throws<StorageException>(() => Delete()).Message);

        Assert.Equal(2, Query(StateFile, "select id from threads").Count);
        Assert.Equal(["1111"], Cached(HistoryFile, A));
    }

    // Opt-in, not part of the check: SWITCHER_CODEX_DELETE = "<throwaway CODEX_HOME below %TEMP%>|<id of a thread whose rollout is gone>"
    [Fact]
    public void AThreadWithoutARolloutOfARealCodexHomeIsDeleted()
    {
        if (Environment.GetEnvironmentVariable("SWITCHER_CODEX_DELETE")?.Split('|') is not [var home, var id]) return;
        Assert.StartsWith(Path.GetTempPath(), Path.GetFullPath(home), StringComparison.OrdinalIgnoreCase);
        var remover = new StorageRemover(f.Roots with { CodexHomes = [new("Default", "Default", home)] }, Probes());

        Assert.Equal([id], remover.Remove(Session(id) with { Parts = [] }, recycle: true).Removed);

        Assert.Empty(Query(Path.Combine(home, "state_5.sqlite"), $"select id from threads where id='{id}'"));
        Assert.Equal(["0000"], Cached(Path.Combine(home, "thread_history_1.sqlite"), id));
    }

    // a second connection that stays in the transaction it opened
    private sealed class Held : IDisposable
    {
        private readonly nint db;

        public Held(string database, string sql)
        {
            Assert.Equal(0, sqlite3_open_v2(Encoding.UTF8.GetBytes(database + "\0"), out db, 2, 0));
            Assert.Equal(0, sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), 0, 0, 0));
        }

        public void Dispose() => _ = sqlite3_close(db);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] file, out nint db, int flags, nint vfs);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_exec(nint db, byte[] sql, nint callback, nint argument, nint error);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(nint db);
    }
}
