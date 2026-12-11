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

        var sizes = StorageInventory.ClaudeSizes(Path.Combine(temp.Path, "projects"), [("local_a", Cli), ("local_b", Cli), ("local_none", "gone")]);

        Assert.Equal([("local_a", 1123L), ("local_b", 1123L)], sizes.OrderBy(s => s.Key).Select(s => (s.Key, s.Value)));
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
