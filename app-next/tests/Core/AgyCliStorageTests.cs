using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>S23: the chats of the agy CLI, which keeps its own home laid out like the app's.</summary>
public sealed class AgyCliStorageTests : IDisposable
{
    private const string Named = "11111111-456f-4d41-be06-e47e26241c89", Bare = "22222222-456f-4d41-be06-e47e26241c89";

    private const string Turns =
        "create table steps (idx integer primary key, step_type integer, status integer, has_subtrajectory numeric, metadata blob, " +
        "error_details blob, permissions blob, task_details blob, render_info blob, step_payload blob, step_format integer);" +
        "create table executor_metadata (idx integer primary key, data blob);" +
        "create table gen_metadata (idx integer primary key, data blob, size integer);" +
        "create table battle_mode_infos (idx integer primary key, data blob);" +
        "create table parent_references (idx integer primary key, data blob);" +
        "create table trajectory_meta (trajectory_id text primary key, cascade_id text, trajectory_type integer, source integer);" +
        "create table trajectory_metadata_blob (id text primary key, data blob);" +
        "insert into steps (idx, step_payload) values (0, 'MANGO');" +
        "pragma user_version = 1";

    private readonly StorageFixture f = new();

    public void Dispose() => f.Dispose();

    private string User => f.In("u");
    private string Home => Path.Combine(User, ".gemini", "antigravity-cli");
    private string Database(string id) => Path.Combine(Home, "conversations", id + ".db");

    // as the host makes them: one home for each Antigravity profile
    private IEnumerable<StorageHome> Homes() => new AgyProfiles(f.In("programs"), User, _ => null).Get()
        .Select(p => new StorageHome(p.Id, p.Name, p.DataDir, p.Kind));

    private StorageRoots Roots() => f.Roots with { AgyDirs = [.. Homes()] };

    private IReadOnlyList<StorageSession> Scan()
    {
        Directory.CreateDirectory(Path.Combine(Home, "conversations"));
        if (!File.Exists(Database(Named)))
        {
            CodexFixture.Execute(Database(Named), Turns);
            CodexFixture.Execute(Database(Bare), Turns);
            CodexFixture.Execute(Path.Combine(Home, "conversation_summaries.db"),
                "create table conversation_summaries (conversation_id text primary key, title text, preview text, " +
                "last_modified_time text, workspace_uris text, parent_conversation_id text, agent_name text);" +
                $"insert into conversation_summaries (conversation_id, title) values ('{Named}', 'Fix the lobby')");
        }
        return StorageInventory.Get(Roots(), new ScanCache()).Sessions.Where(s => s.Harness == "antigravity").ToList();
    }

    private StorageSession Session() => Assert.Single(Scan(), s => s.Id == Named);

    [Fact]
    public void ItsChatsAreListedUnderTheirOwnNameAndTitle()
    {
        var sessions = Scan();

        Assert.Equal(2, sessions.Count);
        Assert.All(sessions, s => Assert.Equal(("CLI", "Antigravity CLI"), (s.Source, Assert.Single(s.Profiles).Name)));
        Assert.Equal("Fix the lobby", sessions.Single(s => s.Id == Named).Title);
        Assert.Equal("Untitled chat", sessions.Single(s => s.Id == Bare).Title);
    }

    [Fact]
    public void WithoutItsFolderThereIsNoHome() => Assert.Empty(Homes());

    private StorageResult Act(string action, StorageSession session, StorageMachine machine)
    {
        var options = new StorageGuardOptions(new StorageRunning(), IncludeRecent: [session.Key]);
        return Assert.Single(action == "clear"
            ? new StorageClearer(Roots(), machine).Clear([session], options)
            : new StorageArchiver(Roots(), machine, f.In("work")).Delete([session], options));
    }

    [Theory]
    [InlineData("clear")]
    [InlineData("delete")]
    public void AnOpenChatIsRefusedAndAClosedOneIsNot(string action)
    {
        var session = Session();
        var machine = f.Probes with
        {
            Locked = StorageGuard.ThisComputer(() => []).Locked,
            Recycle = path => { if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path); },
        };
        var presence = f.Temp.Write($@"u\.gemini\antigravity-cli\presence\{Named}.lock", "");

        using (new FileStream(presence, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var refused = Act(action, session, machine);
            Assert.True(refused.Skipped, refused.Reason);
            Assert.True(File.Exists(Database(Named)));
        }

        var done = Act(action, session, machine);
        Assert.True(done.Ok, done.Reason);
        Assert.Equal(action == "clear", File.Exists(Database(Named)));
    }
}
