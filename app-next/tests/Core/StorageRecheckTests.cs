using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-39: an action takes its sessions from the last scan and looks again at those only. Temp folders.</summary>
public sealed class StorageRecheckTests : IDisposable
{
    private const string Chat = "11111111-2222-3333-4444-555555555555", Cli = "99999999-2222-3333-4444-555555555555",
        Earlier = "77777777-2222-3333-4444-555555555555", Thread = "aaaaaaaa-0000-0000-0000-000000000001";
    private readonly TempFolder temp = new();
    private readonly string key = "claude:" + Chat, cliKey = "claude:" + Cli;

    private string Projects => Path.Combine(temp.Path, "projects");
    private string AgyHome => Path.Combine(temp.Path, "agy");
    private string CodexHome => Path.Combine(temp.Path, "codex");

    private StorageRoots Roots => new(Projects, [new("Work", "Work", Path.Combine(temp.Path, "work"), false)],
        [new StorageHome("fx", "Fixture", CodexHome)], [new StorageHome("ag", "Agy", AgyHome)]);

    public void Dispose() => temp.Dispose();

    private string Transcript(string id, string slug = "D--p") =>
        temp.Write($@"projects\{slug}\{id}.jsonl", """{"type":"user","cwd":"D:\\p","message":{"role":"user","content":"hi"}}""" + "\n");

    private string Record(string cli, string prior = "", string name = "local_1") => temp.Write($@"work\acc\org\{name}.json",
        $$"""{"cliSessionId":"{{cli}}","title":"watch","cwd":"D:\\p","priorCliSessionIds":[{{prior}}]}""");

    private StorageInventoryResult Scan() => StorageInventory.Get(Roots);

    private StorageRecheckResult Check(StorageInventoryResult held, params string[] keys) =>
        StorageInventory.Recheck(Roots, held, keys, new ScanCache());

    private string Refused(StorageInventoryResult held, string of)
    {
        var result = Check(held, of);
        Assert.Empty(result.Sessions);
        return Assert.Single(result.Refused).Reason;
    }

    [Fact]
    public void An_unchanged_session_resolves_without_listing_any_folder_of_the_projects()
    {
        Transcript(Chat);
        Transcript(Cli, "D--other");
        Record(Chat);
        var held = Scan();
        var listed = new List<string>();

        var result = StorageInventory.Recheck(Roots, held, [key], new ScanCache(), folder =>
        {
            listed.Add(folder);
            return DirMeasure.Entries(folder);
        }, default);

        Assert.Equal(key, Assert.Single(result.Sessions).Key);
        Assert.Empty(result.Refused);
        Assert.Equal([Projects], listed);
    }

    [Fact]
    public void A_part_that_changed_or_vanished_refuses_the_row()
    {
        var path = Transcript(Chat);
        temp.Write($@"projects\D--p\{Chat}\tool-results\a.txt", "x");
        var held = Scan();

        temp.Write($@"projects\D--p\{Chat}\tool-results\b.txt", "more");
        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, key));

        held = Scan();
        File.AppendAllText(path, "{}\n");
        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, key));

        held = Scan();
        File.Delete(path);
        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, key));
        Directory.Delete(Path.Combine(Projects, "D--p", Chat), true);
        Assert.Equal(StorageInventory.NoLongerThere, Refused(held, key));
    }

    [Fact]
    public void A_command_line_row_that_a_record_now_lists_is_refused()
    {
        Transcript(Cli);
        Transcript(Chat);
        var held = Scan();

        Record(Chat, $"\"{Cli}\"");

        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, cliKey));
        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, key));
    }

    [Fact]
    public void A_record_that_changed_its_transcript_or_its_earlier_ones_refuses_the_row()
    {
        Transcript(Chat);
        Record(Chat);
        var held = Scan();

        // an earlier id with no file at all still counts
        Record(Chat, $"\"{Earlier}\"");
        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, key));

        Record(Cli);
        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, key));
    }

    [Fact]
    public void An_unreadable_record_leaves_command_line_rows_untouchable()
    {
        Transcript(Cli);
        var held = Scan();

        temp.Write(@"work\acc\org\local_bad.json", "{ not json");

        Assert.True(Assert.Single(Check(held, cliKey).Sessions).Is.DbUnreadable);
    }

    [Fact]
    public void A_file_the_scan_did_not_see_refuses_the_row()
    {
        Transcript(Chat);
        var held = Scan();
        Transcript(Chat, "D--second");
        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, key));

        held = Scan();
        Directory.CreateDirectory(Path.Combine(Projects, "D--third", Chat));
        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, key));

        temp.Write($@"agy\conversations\{Thread}.db", "x");
        var agy = "antigravity:" + Thread + "." + StorageInventory.ProfileTag("ag");
        held = Scan();
        Assert.Single(Check(held, agy).Sessions);
        temp.Write($@"agy\conversations\{Thread}.db-wal", "x");
        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, agy));
        held = Scan();
        temp.Write($@"agy\brain\{Thread}\n.md", "x");
        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, agy));
    }

    [Fact]
    public void A_codex_chat_whose_row_appeared_since_the_scan_is_refused()
    {
        temp.Write($@"codex\sessions\2026\12\01\rollout-2026-12-01T00-00-00-{Thread}.jsonl", "{}\n");
        var codex = "codex:" + Thread + "." + StorageInventory.ProfileTag("fx");
        var held = Scan();
        Assert.Single(Check(held, codex).Sessions);

        CodexFixture.Execute(Path.Combine(CodexHome, "state_5.sqlite"),
            "create table threads (id text primary key, cwd text, title text, name text, archived integer, created_at, updated_at, updated_at_ms, source text); " +
            $"insert into threads (id, archived) values ('{Thread}', 0)");

        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, codex));
    }

    [Fact]
    public void A_codex_chat_that_had_no_rollout_and_has_one_now_is_refused()
    {
        var rollout = Path.Combine(CodexHome, "sessions", $"rollout-2026-12-01T00-00-00-{Thread}.jsonl");
        Directory.CreateDirectory(CodexHome);
        CodexFixture.Execute(Path.Combine(CodexHome, "state_5.sqlite"),
            "create table threads (id text primary key, rollout_path text, cwd text, title text, name text, archived integer, created_at, updated_at, updated_at_ms, source text); " +
            $"insert into threads (id, rollout_path, archived) values ('{Thread}', '{rollout}', 0)");
        var codex = "codex:" + Thread + "." + StorageInventory.ProfileTag("fx");
        var held = Scan();
        Assert.Single(Check(held, codex).Sessions);

        temp.Write($@"codex\sessions\rollout-2026-12-01T00-00-00-{Thread}.jsonl", "{}\n");

        Assert.Equal(StorageInventory.ChangedSinceScan, Refused(held, codex));
    }

    [Fact]
    public void An_action_of_ours_is_measured_into_the_held_scan()
    {
        var path = Transcript(Chat);
        temp.Write($@"projects\D--p\{Chat}\tool-results\a.txt", "x");
        var held = Scan();
        Directory.Delete(Path.Combine(Projects, "D--p", Chat), true);
        File.WriteAllText(path, "{}\n");

        var after = StorageInventory.Remeasure(Roots, held, [key]);

        var session = Assert.Single(Check(after, key).Sessions);
        Assert.Equal("transcript", Assert.Single(session.Parts).Role);
        Assert.Equal(3, session.Bytes);
        Assert.Empty(StorageInventory.Remove(after, [key]).Sessions);
    }
}
