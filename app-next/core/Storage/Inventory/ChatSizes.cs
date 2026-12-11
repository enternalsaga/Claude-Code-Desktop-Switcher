namespace Switcher.Core;

/// <summary>
/// The size of each listed chat for the chats list: the files Storage counts as its session, by stat alone. A chat with no file
/// is left out.
/// </summary>
public static partial class StorageInventory
{
    /// <summary>
    /// Per chat: the transcript of its CLI session and the folder beside it, under every project slug, and those of the earlier
    /// sessions Storage joins to it. Which those are takes every record of <paramref name="profiles"/>; <paramref name="records"/>
    /// keeps what was read of them. With one that cannot be read, only the current session is counted.
    /// </summary>
    public static Dictionary<string, long> ClaudeSizes(string projects, IEnumerable<(string Chat, string Cli)> chats,
        IReadOnlyList<StorageClaudeRoot> profiles, ScanCache records, CancellationToken ct = default)
    {
        var wanted = chats.ToLookup(c => c.Cli, c => c.Chat, Same);
        var bytes = new Dictionary<string, long>(Same);
        var refs = ProfileRefs(profiles, new Scan(records, null, [], ct));
        var chatOf = refs.Any(r => r.Unreadable) ? [] : EarlierOf(refs).ToDictionary(e => e.Earlier, e => e.Chat, Same);
        foreach (var (id, file, folder) in Transcripts(projects, ct))
        {
            var cli = chatOf.GetValueOrDefault(id, id);
            if (!wanted.Contains(cli)) continue;
            var size = (file?.Length ?? 0) + (folder is null ? 0 : DirMeasure.Measure(folder.FullName, ct).Bytes);
            foreach (var chat in wanted[cli]) bytes[chat] = bytes.GetValueOrDefault(chat) + size;
        }
        return bytes;
    }

    /// <summary>Per thread: its rollouts.</summary>
    public static Dictionary<string, long> CodexSizes(string home, IEnumerable<string> ids, CancellationToken ct = default)
    {
        var rollouts = Rollouts(home, ct);
        return ids.Distinct(Same).Where(rollouts.ContainsKey).ToDictionary(id => id, id => rollouts[id].Sum(f => f.Length), Same);
    }

    /// <summary>Per conversation: its files and its brain folder.</summary>
    public static Dictionary<string, long> AgySizes(string folder, IEnumerable<string> ids, CancellationToken ct = default)
    {
        var files = Conversations(folder);
        return ids.Distinct(Same).Where(files.ContainsKey).ToDictionary(id => id,
            id => files[id].Sum(f => f.File.Length) + DirMeasure.Measure(Path.Combine(folder, "brain", id), ct).Bytes, Same);
    }
}
