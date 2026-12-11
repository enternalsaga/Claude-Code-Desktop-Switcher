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
