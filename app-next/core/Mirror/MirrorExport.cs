using System.Text;

namespace Switcher.Core;

/// <summary>The normalized entries of a transcript file; each harness has its own reader.</summary>
public delegate List<TranscriptEntry> MirrorReader(string harness, string path, string chatId);

public static class MirrorReaders
{
    /// <summary>
    /// Claude transcripts are read here; <paramref name="others"/> reads Codex and Antigravity once their readers exist.
    /// Without it a pin of those shows an error and nothing is written.
    /// </summary>
    public static MirrorReader Default(MirrorReader? others = null) => (harness, path, chatId) =>
        harness == "claude" ? ClaudeExport.Entries(path)
            : others?.Invoke(harness, path, chatId) ?? throw new IOException($"transcript-missing: there is no reader for {harness} chats yet.");
}

/// <summary>The mirror file of one pin (Export-MirrorPin): a redacted handoff of its transcript.</summary>
public static class MirrorExport
{
    public const long LargeThreshold = 50L << 20, TailWindow = 8L << 20;

    /// <summary>written, unchanged or missing; the pin's size, time and state are updated.</summary>
    public static string Export(MirrorPin pin, MirrorReader reader, DateTimeOffset now, long largeThreshold = LargeThreshold, long tailWindow = TailWindow)
    {
        var source = pin.SourcePath.Length > 0 ? new FileInfo(pin.SourcePath) : null;
        if (source is not { Exists: true })
        {
            pin.State = "missing";
            return "missing";
        }
        var (size, ticks) = (source.Length, source.LastWriteTimeUtc.Ticks);
        if (pin.LastSize == size && pin.LastTicks == ticks && File.Exists(pin.MirrorPath))
        {
            pin.State = "ok";
            return "unchanged";
        }
        var tailOnly = !pin.SourcePath.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) && size > largeThreshold;
        var tail = tailOnly ? CopyTail(pin.SourcePath, tailWindow) : null;
        List<TranscriptEntry> entries;
        try { entries = reader(pin.Harness.ToLowerInvariant(), tail ?? pin.SourcePath, pin.Id); }
        finally
        {
            if (tail is not null) File.Delete(tail);
        }
        var title = pin.Title.Length > 0 ? pin.Title : pin.Id.Length > 0 ? pin.Id : "Chat";
        var header = $"<!-- live mirror, updated {now.UtcDateTime:o} -->\n";
        if (tailOnly) header += "> Note: Source file exceeds 50 MB; only the last 8 MB tail was read.\n\n";
        MirrorPins.WriteText(pin.MirrorPath, header + HandoffMarkdown.Create(entries, pin.Harness, title, pin.Cwd));
        (pin.LastSize, pin.LastTicks, pin.State) = (size, ticks, "ok");
        return "written";
    }

    // the last bytes of the file from the first whole line, as a temp file
    private static string CopyTail(string path, long window)
    {
        byte[] bytes;
        long start;
        using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            start = Math.Max(0, input.Length - window);
            input.Position = start;
            bytes = new byte[input.Length - start];
            input.ReadExactly(bytes);
        }
        var offset = 0;
        if (start > 0) offset = Array.IndexOf(bytes, (byte)'\n') is var newline and >= 0 ? newline + 1 : bytes.Length;
        var temp = Path.Combine(Path.GetTempPath(), $"mirror-tail-{Guid.NewGuid():N}.jsonl");
        using var output = File.Create(temp);
        output.Write(bytes.AsSpan(offset));
        return temp;
    }
}
