using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// The Claude chats no profile record lists: transcripts of the command line. What a record lists, now or before a resume,
/// is a Desktop chat and is left to the profile reads. Reads go through the Storage scan's cache.
/// </summary>
public static partial class CliChats
{
    [GeneratedRegex(@"\A[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z")]
    private static partial Regex SessionId();

    /// <param name="projects">The projects folder of .claude.</param>
    /// <param name="sessionRoots">The record folder of every profile.</param>
    public static List<ListedChat> List(string projects, IEnumerable<string> sessionRoots, ScanCache cache, CancellationToken ct = default)
    {
        var listed = Listed(sessionRoots, cache, ct);
        var files = Folders(projects)
            .SelectMany(d => Files(d, "*.jsonl"))
            .Where(f => SessionId().IsMatch(Path.GetFileNameWithoutExtension(f.Name)) && !listed.Contains(Path.GetFileNameWithoutExtension(f.Name)))
            .ToList();
        var chats = new ListedChat?[files.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount), CancellationToken = ct };
        Parallel.For(0, files.Count, options, i =>
        {
            var file = files[i];
            var id = Path.GetFileNameWithoutExtension(file.Name);
            var meta = new StorageTranscriptMeta();
            try { meta = cache.Get(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, StorageMetaReader.Transcript); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            var activity = meta.Last ?? new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds();
            chats[i] = new ListedChat(id, meta.Title ?? "Chat " + id[..8], meta.Cwd, activity, null, null, "", id);
        });
        // a session continued under another folder has a file in both: the newest says what it is
        return chats.OfType<ListedChat>().GroupBy(c => c.ChatId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.MaxBy(c => c.Activity)!).ToList();
    }

    private static HashSet<string> Listed(IEnumerable<string> roots, ScanCache cache, CancellationToken ct)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in roots.SelectMany(r => Folders(r)).SelectMany(a => Folders(a.FullName)).SelectMany(o => Files(o, "local_*.json")))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var meta = cache.Get(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, StorageMetaReader.Local);
                ids.Add(meta.Cli ?? Path.GetFileNameWithoutExtension(file.Name));
                foreach (var prior in meta.Prior ?? []) ids.Add(prior);
            }
            // what an unreadable record lists is not known: its chat shows among the command line ones until it reads
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return ids;
    }

    private static DirectoryInfo[] Folders(string path)
    {
        try { return new DirectoryInfo(path).GetDirectories(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static FileInfo[] Files(DirectoryInfo folder, string pattern)
    {
        try { return folder.GetFiles(pattern); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
