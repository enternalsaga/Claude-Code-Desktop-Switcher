using System.Text.RegularExpressions;

namespace Switcher.Core;

public static partial class StorageInventory
{
    private static readonly Regex AgyStamp = new("\"created_at\":\"([^\"]+)\"", RegexOptions.CultureInvariant);

    /// <summary>
    /// UI-43: when a chat last got a message, in Unix milliseconds; null when nothing says so. <see cref="StorageSession.LastActivity"/>
    /// also moves with file times, and an app writes its files again as it closes. Read from the files as they are now.
    /// </summary>
    public static long? LastMessage(StorageSession s)
    {
        var files = s.Parts.Where(p => p.Kind == "file");
        switch (s.Harness)
        {
            case "claude":
                var said = files.Where(p => p.Role is "transcript" or "prior-transcript").Select(p => Read(p.Path, f => StorageMetaReader.Transcript(f).Last));
                // only what the record itself says, never the time of its file
                var listed = files.Where(p => p.Role.EndsWith("profile-meta", StringComparison.Ordinal)).Select(p => Read(p.Path, f => StorageMetaReader.Local(f).Activity));
                return said.Concat(listed).Max();
            case "codex":
                // Without a readable rollout (none, or .zst) the row's updated_at stands. Whether closing the app bumps it is
                // not verified (unarchive does), so such a chat may be kept for nothing, never removed over a newer message.
                return files.Where(p => p.Role == "rollout").Select(p => Read(p.Path, f => StorageMetaReader.Transcript(f).Last)).Max() ?? s.LastActivity;
            default:
                // Without a transcript the summaries' Modified stands (or, with no row either, the file times): the same
                // caution, for the same reason.
                var log = s.Parts.FirstOrDefault(p => p.Role == "brain") is { } brain
                    ? Read(Path.Combine(brain.Path, ".system_generated", "logs", "transcript.jsonl"), LastStep) : null;
                return log ?? s.LastActivity;
        }
    }

    private static long? LastStep(string path) => StorageMetaReader.HeadTail(path).Tail.Reverse()
        .Select(line => AgyStamp.Match(line)).Where(m => m.Success).Select(m => StorageMetaReader.Milliseconds(m.Groups[1].Value)).FirstOrDefault();

    private static long? Read(string path, Func<string, long?> read)
    {
        if (path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase)) return null;
        try { return read(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }
}
