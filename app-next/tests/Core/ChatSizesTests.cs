using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The bytes of each listed chat on disk, as Storage measures a session: its file and its folder.</summary>
public sealed class ChatSizesTests : IDisposable
{
    private const string Cli = "11111111-1111-1111-1111-111111111111", Other = "22222222-2222-2222-2222-222222222222";
    private readonly TempFolder temp = new();

    public void Dispose() => temp.Dispose();

    private void File_(string relative, int bytes)
    {
        var path = Path.Combine(temp.Path, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }

    [Fact]
    public void A_Claude_chat_is_its_transcript_and_the_folder_beside_it()
    {
        File_($@"projects\slug\{Cli}.jsonl", 100);
        File_($@"projects\slug\{Cli}\subagents\a.jsonl", 20);
        File_($@"projects\slug\{Cli}\tool-results\b.txt", 3);
        File_($@"projects\other\{Cli}.jsonl", 1000); // the same session under a second slug counts too, as in Storage
        File_($@"projects\slug\{Other}.jsonl", 5000);

        var sizes = Sizes(("local_a", Cli), ("local_b", Cli), ("local_none", "gone"));

        Assert.Equal([("local_a", 1123L), ("local_b", 1123L)], sizes.OrderBy(s => s.Key).Select(s => (s.Key, s.Value)));
    }

    private static string Id(int n) => $"00000000-0000-4000-8000-00000000000{n}";

    private void Record(string profile, string name, int current, int activity, params int[] prior)
    {
        var path = Path.Combine(temp.Path, profile, "acc", "org", name + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,
            $$"""{"cliSessionId":"{{Id(current)}}","lastActivityAt":{{activity}},"priorCliSessionIds":[{{string.Join(',', prior.Select(n => $"\"{Id(n)}\""))}}]}""");
    }

    private Dictionary<string, long> Sizes(params (string Chat, string Cli)[] chats) => StorageInventory.ClaudeSizes(Path.Combine(temp.Path, "projects"), chats,
        [new("Work", "Work", Path.Combine(temp.Path, "Work"), true), new("Two", "Two", Path.Combine(temp.Path, "Two"), false)], new ScanCache());

    // five transcripts of 1, 10, 100, 1000 and 10000 bytes, so a sum says which were counted
    private void Five()
    {
        for (var n = 1; n <= 5; n++) File_($@"projects\slug\{Id(n)}.jsonl", (int)Math.Pow(10, n - 1));
    }

    [Fact]
    public void A_resumed_chat_counts_its_earlier_transcripts_and_their_folders()
    {
        Five();
        File_($@"projects\slug\{Id(1)}\tool-results\b.txt", 3);
        Record("Work", "local_a", 5, 9, 1, 2, 3, 4);

        Assert.Equal(11114, Sizes(("local_a", Id(5)))["local_a"]);
    }

    [Fact]
    public void An_earlier_id_that_is_current_elsewhere_is_not_counted_and_the_newer_record_owns_the_rest()
    {
        Five();
        Record("Two", "local_b", 4, 5, 1, 2);
        Record("Work", "local_a", 5, 9, 1, 2, 3, 4);

        var sizes = Sizes(("local_a", Id(5)), ("local_b", Id(4)));

        Assert.Equal(10111, sizes["local_a"]);
        Assert.Equal(1000, sizes["local_b"]);
    }

    [Fact]
    public void An_earlier_id_without_a_transcript_adds_nothing()
    {
        File_($@"projects\slug\{Id(5)}.jsonl", 50);
        Record("Work", "local_a", 5, 9, 1);

        Assert.Equal(50, Sizes(("local_a", Id(5)))["local_a"]);
    }

    [Fact]
    public void With_a_record_that_cannot_be_read_only_the_current_transcript_is_certain()
    {
        Five();
        Record("Work", "local_a", 5, 9, 1);
        Record("Two", "local_b", 4, 5);
        File.WriteAllText(Path.Combine(temp.Path, "Two", "acc", "org", "local_b.json"), "{ half");

        Assert.Equal(10000, Sizes(("local_a", Id(5)))["local_a"]);
    }

    [Fact]
    public void A_Codex_chat_is_its_rollouts()
    {
        File_($@"sessions\2026\rollout-x-{Cli}.jsonl", 100);
        File_($@"archived_sessions\rollout-y-{Cli}.jsonl.zst", 7);
        File_($@"sessions\2026\rollout-z-{Other}.jsonl", 5000);

        var sizes = StorageInventory.CodexSizes(temp.Path, [Cli, "gone"]);

        Assert.Equal([(Cli, 107L)], sizes.Select(s => (s.Key, s.Value)));
    }

    [Fact]
    public void An_Antigravity_chat_is_its_conversation_files_and_brain_folder()
    {
        File_($@"conversations\{Cli}.db", 100);
        File_($@"conversations\{Cli}.db-wal", 10);
        File_($@"brain\{Cli}\notes\n.md", 1);
        File_($@"conversations\{Other}.pb", 5000);

        var sizes = StorageInventory.AgySizes(temp.Path, [Cli, "gone"]);

        Assert.Equal([(Cli, 111L)], sizes.Select(s => (s.Key, s.Value)));
    }
}
