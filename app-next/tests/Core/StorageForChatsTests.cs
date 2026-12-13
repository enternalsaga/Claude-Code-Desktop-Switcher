using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-42A: a row of the chat list becomes the Storage session of the same chat, built by the scan's own code. Temp folders.</summary>
public sealed class StorageForChatsTests : IDisposable
{
    private const string Cli = "99999999-2222-3333-4444-555555555555", Earlier = "77777777-2222-3333-4444-555555555555",
        Alone = "88888888-2222-3333-4444-555555555555", Thread = "aaaaaaaa-0000-0000-0000-000000000001";
    private readonly TempFolder temp = new();

    private StorageRoots Roots => new(Path.Combine(temp.Path, "projects"),
        [new("Work", "Work", Path.Combine(temp.Path, "work"), false), new("Home", "Home", Path.Combine(temp.Path, "home"), false)],
        [new StorageHome("fx", "Fixture", Path.Combine(temp.Path, "codex"))], [new StorageHome("ag", "Agy", Path.Combine(temp.Path, "agy"))]);

    public void Dispose() => temp.Dispose();

    private void Transcript(string id) =>
        temp.Write($@"projects\D--p\{id}.jsonl", """{"type":"user","cwd":"D:\\p","message":{"role":"user","content":"hi"}}""" + "\n");

    private void Record(string cli, string prior = "", string name = "local_1", string profile = "work") => temp.Write(
        $@"{profile}\acc\org\{name}.json", $$"""{"cliSessionId":"{{cli}}","title":"watch","cwd":"D:\\p","priorCliSessionIds":[{{prior}}]}""");

    // one chat of each kind, and an unrelated one that must not come along
    private void Everything()
    {
        Transcript(Cli);
        Transcript(Earlier);
        Transcript(Alone);
        temp.Write($@"projects\D--p\{Cli}\tool-results\a.txt", "x");
        Record(Cli, $"\"{Earlier}\"");
        temp.Write($@"codex\sessions\2026\12\01\rollout-2026-12-01T00-00-00-{Thread}.jsonl", "{}\n");
        temp.Write($@"agy\conversations\{Thread}.db", "x");
        temp.Write($@"agy\conversations\{Thread}.db-wal", "x");
        temp.Write($@"agy\brain\{Thread}\n.md", "x");
    }

    private StorageChats For(params StorageChatPick[] picks) => StorageInventory.ForChats(Roots, picks, new ScanCache());

    private static string Shape(StorageSession s) => string.Join('|', s.Key, s.Title, s.Cwd, s.Bytes, s.Source, s.Is,
        string.Join(',', s.Profiles.Select(p => p.Id).Order()), string.Join(',', s.Parts.Select(p => $"{p.Role}:{p.Path}:{p.Bytes}:{p.MTimeTicks}").Order()));

    [Fact]
    public void A_row_of_each_harness_is_the_session_a_scan_would_build()
    {
        Everything();
        var scan = StorageInventory.Get(Roots);

        var chats = For(new("claude", "Work", "local_1"), new("claude", "", Alone), new("codex", "fx", Thread), new("antigravity", "ag", Thread));

        string[] keys = ["claude:" + Cli, "claude:" + Alone, $"codex:{Thread}.{StorageInventory.ProfileTag("fx")}",
            $"antigravity:{Thread}.{StorageInventory.ProfileTag("ag")}"];
        Assert.Equal(keys, chats.Keys);
        Assert.Empty(chats.Missing);
        Assert.Equal(keys.Order(), chats.Scan.Sessions.Select(s => s.Key).Order());
        foreach (var session in chats.Scan.Sessions) Assert.Equal(Shape(scan.Sessions.Single(s => s.Key == session.Key)), Shape(session));
        // the earlier transcript came with its chat, so the re-check has what it compares
        Assert.Equal([Earlier], chats.Scan.Earlier![Cli]);
        Assert.Empty(StorageInventory.Recheck(Roots, chats.Scan, keys, new ScanCache()).Refused);
    }

    [Fact]
    public void Two_profiles_that_list_one_transcript_give_one_session_naming_both()
    {
        Transcript(Cli);
        Record(Cli);
        Record(Cli, name: "local_2", profile: "home");

        var chats = For(new("claude", "Work", "local_1"), new("claude", "Home", "local_2"));

        Assert.Equal(["claude:" + Cli], chats.Keys);
        var session = Assert.Single(chats.Scan.Sessions);
        Assert.Equal(["Home", "Work"], session.Profiles.Select(p => p.Name).Order());
        Assert.Equal(2, session.Parts.Count(p => p.Role == "profile-meta"));
    }

    [Fact]
    public void A_row_that_is_not_there_any_more_is_named_and_not_guessed()
    {
        Everything();

        var chats = For(new("claude", "Work", "local_9", "Gone"), new("claude", "", Thread, "No transcript"),
            new("codex", "other", Thread, "Not that profile"), new("antigravity", "ag", Alone, "No file"));

        Assert.Empty(chats.Keys);
        Assert.Empty(chats.Scan.Sessions);
        Assert.Equal(["Gone", "No transcript", "Not that profile", "No file"], chats.Missing.Select(m => m.Pick.Title));
        Assert.All(chats.Missing, m => Assert.Equal(StorageInventory.NoLongerThere, m.Reason));
    }

    [Fact]
    public void A_command_line_row_that_a_chat_has_taken_in_is_refused()
    {
        Everything();

        var chats = For(new("claude", "", Cli), new("claude", "", Earlier));

        Assert.Empty(chats.Keys);
        Assert.Equal([StorageInventory.ChangedSinceScan, StorageInventory.ChangedSinceScan], chats.Missing.Select(m => m.Reason));
    }

    [Fact]
    public void A_record_that_cannot_be_read_makes_its_row_unreadable()
    {
        temp.Write(@"work\acc\org\local_bad.json", "{ not json");

        var session = Assert.Single(For(new StorageChatPick("claude", "Work", "local_bad")).Scan.Sessions);

        Assert.True(session.Is.DbUnreadable);
    }

    [Fact]
    public void An_unknown_harness_is_refused() =>
        Assert.Throws<StorageException>(() => For(new StorageChatPick("unknown", "x", "y")));
}
