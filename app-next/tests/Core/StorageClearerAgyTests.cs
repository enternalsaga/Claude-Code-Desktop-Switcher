using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Clear of an Antigravity conversation over a temp data folder built after the agy 1.5.28 schema.</summary>
public sealed class StorageClearerAgyTests : IDisposable
{
    private const string Id = "d02d84f4-456f-4d41-be06-e47e26241c89";
    private const string Schema =
        "create table steps (idx integer primary key, step_type integer, status integer, has_subtrajectory numeric, metadata blob, " +
        "error_details blob, permissions blob, task_details blob, render_info blob, step_payload blob, step_format integer);" +
        "create table executor_metadata (idx integer primary key, data blob);" +
        "create table gen_metadata (idx integer primary key, data blob, size integer);" +
        "create table battle_mode_infos (idx integer primary key, data blob);" +
        "create table parent_references (idx integer primary key, data blob);" +
        "create table trajectory_meta (trajectory_id text primary key, cascade_id text, trajectory_type integer, source integer);" +
        "create table trajectory_metadata_blob (id text primary key, data blob);" +
        "insert into steps (idx, step_payload) values (0, 'MANGO'), (1, 'ok');" +
        "insert into executor_metadata values (0, 'MANGO'); insert into gen_metadata values (0, 'MANGO', 5);" +
        "insert into trajectory_meta values ('t', 'c', 4, 17); insert into trajectory_metadata_blob values ('main', 'workspace');" +
        "pragma user_version = 1";

    private readonly StorageFixture f = new();

    public void Dispose() => f.Dispose();

    private string Home => f.In("agy");
    private string Database => Path.Combine(Home, "conversations", Id + ".db");
    private string Logs => Path.Combine(Home, "brain", Id, ".system_generated", "logs");

    private StorageSession Session(string schema = Schema)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Database)!);
        CodexFixture.Execute(Database, schema);
        f.Temp.Write($@"agy\brain\{Id}\.system_generated\logs\transcript.jsonl", "MANGO");
        f.Temp.Write($@"agy\brain\{Id}\.system_generated\messages\read.json", "{}");
        f.Temp.Write($@"agy\brain\{Id}\plan.md", "kept");
        return new("antigravity:" + Id, "antigravity", Id, "A chat", @"D:\p", null, 0,
            [new("conversation-db", Database, "file", new FileInfo(Database).Length)], [new("cli", "CLI")]);
    }

    private StorageMachine Probes(Action<string>? recycle = null) => f.Probes with
    {
        Recycle = recycle ?? (path => { f.Recycled.Add(path); Bin(path); }),
    };

    private static void Bin(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, true);
        else File.Delete(path);
    }

    private StorageResult Clear(StorageSession session, StorageMachine? machine = null, StorageRunning? running = null) =>
        Assert.Single(new StorageClearer(f.Roots with { AgyDirs = [new("cli", "CLI", Home)] }, machine ?? Probes())
            .Clear([session], new(running)));

    private List<string> Query(string sql)
    {
        using var database = new SqliteReader(Database);
        return database.Query(sql).Select(r => r.Values.First()?.ToString() ?? "").ToList();
    }

    private IEnumerable<string> BesideTheDatabase() => Directory.GetFiles(Path.GetDirectoryName(Database)!).Where(p => p != Database);

    private bool Holds(string text) => System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(Database)).Contains(text);

    [Fact]
    public void TheTurnsGoAndTheConversationStays()
    {
        var result = Clear(Session());

        Assert.True(result.Ok, result.Reason);
        Assert.Equal("the preview updates after the next message", result.Reason);
        Assert.False(result.FreesNoSpace);
        // before any query: opening a database in wal mode creates its sidecars
        Assert.Empty(BesideTheDatabase());
        Assert.Equal(["0"], Query("select (select count(*) from steps) + (select count(*) from executor_metadata) + (select count(*) from gen_metadata)"));
        Assert.Equal(["c"], Query("select cascade_id from trajectory_meta"));
        Assert.Equal(["workspace"], Query("select cast(data as text) from trajectory_metadata_blob"));
        Assert.Equal(["1"], Query("pragma user_version"));
        Assert.False(Holds("MANGO"));
        Assert.False(Directory.Exists(Logs));
        Assert.True(File.Exists(Path.Combine(Home, "brain", Id, "plan.md")));
        Assert.Contains(Database, f.Recycled);
        Assert.Contains(Logs, f.Recycled);
        Assert.Equal(["wal"], Query("pragma journal_mode"));
    }

    [Fact]
    public void WhatIsOnlyInTheLogIsClearedAndNoLogStays()
    {
        var session = Session("pragma journal_mode = wal; " + Schema);
        // a second connection keeps the writer from folding its log into the file when it closes
        using (var holder = new SqliteReader(Database))
        {
            holder.Query("select count(*) from steps");
            CodexFixture.Execute(Database, "insert into steps (idx, step_payload) values (2, 'WALMARK')");
        }
        Assert.True(new FileInfo(Database + "-wal").Length > 0);

        var result = Clear(session);

        Assert.True(result.Ok, result.Reason);
        Assert.Empty(BesideTheDatabase());
        Assert.False(Holds("WALMARK"));
        Assert.Contains(Database + "-wal", f.Recycled);
        Assert.Equal(["0"], Query("select count(*) from steps"));
        Assert.Equal(["c"], Query("select cascade_id from trajectory_meta"));
        Assert.Equal(["workspace"], Query("select cast(data as text) from trajectory_metadata_blob"));
    }

    [Theory]
    [InlineData("pragma user_version = 2")]
    [InlineData("create table step_notes (idx integer)")]
    [InlineData("alter table gen_metadata add column more blob")]
    public void AnUnknownFormatIsLeftAlone(string change)
    {
        var session = Session(Schema + "; " + change);
        var before = File.ReadAllBytes(Database);

        var result = Clear(session);

        Assert.Equal((false, true, "clear-not-available: unknown Antigravity storage format"), (result.Ok, result.Skipped, result.Reason));
        Assert.Equal(before, File.ReadAllBytes(Database));
        Assert.Empty(f.Recycled);
        Assert.Equal([Database], Directory.GetFiles(Path.GetDirectoryName(Database)!));
    }

    [Fact]
    public void AnOpenOrRunningConversationIsRefused()
    {
        var session = Session();
        var before = File.ReadAllBytes(Database);

        Assert.True(Clear(session, Probes() with { Locked = path => path.EndsWith(".db", StringComparison.Ordinal) }).Skipped);
        Assert.True(Clear(session, Probes() with { Locked = path => path.EndsWith(".lock", StringComparison.Ordinal) }).Skipped);

        Assert.Equal(before, File.ReadAllBytes(Database));
        Assert.Empty(f.Recycled);
    }

    [Fact]
    public void ARunningAppDoesNotHoldBackAConversationItHasNotLoaded()
    {
        var result = Clear(Session(), running: new(Antigravity: ["cli"]));

        Assert.True(result.Ok, result.Reason);
    }

    [Fact]
    public void AHeldPresenceLockIsAnOpenConversation()
    {
        var session = Session();
        var before = File.ReadAllBytes(Database);
        var presence = f.Temp.Write($@"agy\presence\{Id}.lock", "");
        var real = Probes() with { Locked = StorageGuard.ThisComputer(() => []).Locked };
        using (new FileStream(presence, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var result = Clear(session, real);

            Assert.Equal((false, true, "The conversation is open in Antigravity"), (result.Ok, result.Skipped, result.Reason));
            Assert.Equal(before, File.ReadAllBytes(Database));
        }
        // the file alone means nothing: an app that has quit leaves it behind
        Assert.True(Clear(session, real).Ok);
    }

    [Fact]
    public void ARecycleThatFailsHalfwayPutsEverythingBack()
    {
        var session = Session();
        var before = File.ReadAllBytes(Database);

        // the logs are already gone when the database cannot be moved
        var result = Clear(session, Probes(path =>
        {
            if (path == Database) throw new IOException("in use");
            Bin(path);
        }));

        Assert.Equal((false, false, "in use"), (result.Ok, result.Skipped, result.Reason));
        Assert.Equal(before, File.ReadAllBytes(Database));
        Assert.Equal("MANGO", File.ReadAllText(Path.Combine(Logs, "transcript.jsonl")));
        Assert.Equal([Database], Directory.GetFiles(Path.GetDirectoryName(Database)!));
    }

    [Fact]
    public void AChatReachedThroughAJunctionInAnIsolatedProfileIsNeitherClearedNorDeleted()
    {
        var session = Session();
        // the same data, reached as the home of an isolated profile through a junction
        var home = f.In(@"u\.agy-profiles\Work\home");
        Directory.CreateDirectory(Path.GetDirectoryName(home)!);
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{home}\" \"{Home}\"") { CreateNoWindow = true })!) mklink.WaitForExit();
        try
        {
            var moved = session with { Parts = [new("conversation-db", Path.Combine(home, "conversations", Id + ".db"), "file", 1)] };
            var roots = f.Roots with { AgyDirs = [new("cli", "CLI", home)] };

            var cleared = Assert.Single(new StorageClearer(roots, Probes()).Clear([moved], new()));
            Assert.Contains("path-refused", cleared.Reason);
            var refused = Assert.Throws<StorageException>(() => new StorageRemover(roots, Probes()).Remove(moved, recycle: false));
            Assert.Contains("path-refused", refused.Message);
            Assert.Equal(["0", "1"], Query("select idx from steps order by idx"));
        }
        finally { Directory.Delete(home); }
    }

    // Opt-in, not part of the check: SWITCHER_AGY_CLEAR = "<agy data folder>|<id of a conversation made for this run>". The
    // conversation must hold the marker, so that no other one can be named by mistake.
    [Fact]
    public void ARealThrowawayConversationIsCleared()
    {
        if (Environment.GetEnvironmentVariable("SWITCHER_AGY_CLEAR")?.Split('|') is not [var home, var id]) return;
        var database = Path.Combine(home, "conversations", id + ".db");
        Assert.Contains("SWITCHERTHROWAWAY", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(database)));
        var machine = StorageGuard.ThisComputer(() => []) with { Clock = () => DateTimeOffset.UtcNow.AddDays(1) };
        var session = new StorageSession("antigravity:" + id, "antigravity", id, "throwaway", @"D:\p", null, 0,
            [new("conversation-db", database, "file", new FileInfo(database).Length)], [new("cli", "CLI")]);

        var result = Assert.Single(new StorageClearer(f.Roots with { AgyDirs = [new("cli", "CLI", home)] }, machine).Clear([session], new()));

        Assert.True(result.Ok, result.Reason);
        Assert.DoesNotContain("SWITCHERTHROWAWAY", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(database)));
    }
}
