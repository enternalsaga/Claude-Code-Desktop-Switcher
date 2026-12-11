using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>Mode: InPlace or ReadOnlyCopy (what was done).</summary>
public sealed record TrimResult(string Key, bool Ok, bool Skipped, string Reason, string Mode, IReadOnlyList<string> Warnings,
    long BytesBefore = 0, long BytesAfter = 0, int Items = 0);

/// <summary>
/// Trim (Invoke-StorageTrim). In place cuts into temp files first, then puts a verified archive of the session in the store
/// and only then swaps the files. A read-only copy leaves the session alone and writes &lt;key&gt;.trimmed.md beside the archives.
/// </summary>
public sealed class StorageTrimmer(StorageMachine machine, string workDir, Func<StorageSession, List<TranscriptEntry>>? transcripts = null)
{
    public IReadOnlyList<TrimResult> Trim(IReadOnlyList<StorageSession> sessions, IArchiveStore store, string machineId, bool inPlace,
        StorageGuardOptions options, IProgress<CoreProgress>? progress = null, CancellationToken cancel = default)
    {
        var results = new List<TrimResult>();
        foreach (var session in sessions)
        {
            if (cancel.IsCancellationRequested) break;
            progress?.Report(new CoreProgress(results.Count, sessions.Count, "Trimming"));
            results.Add(One(session, store, machineId, inPlace, options));
        }
        if (Directory.Exists(workDir) && !Directory.EnumerateFileSystemEntries(workDir).Any()) Directory.Delete(workDir);
        return results;
    }

    private TrimResult One(StorageSession session, IArchiveStore store, string machineId, bool wanted, StorageGuardOptions options)
    {
        TrimResult Skip(string reason, string mode = "ReadOnlyCopy") => new(session.Key, false, true, reason, mode, []);
        if (session.Harness is not ("claude" or "codex"))
            return Skip($"Trim is not supported for {(session.Harness == "antigravity" ? "Antigravity" : session.Harness)} sessions.");
        if (!session.Is.Trimmable || session.Is.HasZst) return Skip("This session cannot be trimmed.");
        var inPlace = wanted && !session.Is.Subagent;
        var warnings = new List<string>();
        if (wanted && !inPlace) warnings.Add("A sub-agent rollout is not cut in place; a read-only copy was made instead.");
        if (inPlace)
        {
            var safe = StorageGuard.Check(session, options, machine);
            if (!safe.Safe) return Skip(safe.Reason, "InPlace");
            // Codex is changed through its app-server elsewhere, but this writes the rollout directly: its app must be closed
            if (session.Harness == "codex")
            {
                var running = options.Running?.Of("codex") ?? [];
                var open = session.Profiles.Where(p => running.Contains(p.Id, StringComparer.OrdinalIgnoreCase)).Select(p => p.Name).ToList();
                if (open.Count > 0) return Skip($"Close Codex ({string.Join(", ", open)}) first: trimming in place writes the rollout directly.", "InPlace");
            }
        }
        var mode = inPlace ? "InPlace" : "ReadOnlyCopy";
        try
        {
            var done = inPlace ? InPlace(session, store, machineId, warnings) : Copy(session, store);
            return done with { Mode = mode, Warnings = warnings };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(session.Key, false, false, ex.Message, mode, warnings);
        }
    }

    private sealed record Cut(string Path, string Temp, DateTime Written, long Length, TrimStats Stats);

    // the transcript, the big text files of tool-results, the rollout
    private static IEnumerable<(string Path, string Kind)> Targets(StorageSession session)
    {
        foreach (var part in session.Parts)
            if (session.Harness == "claude" && part.Role == "transcript") yield return (part.Path, "claude");
            else if (session.Harness == "codex" && part.Role == "rollout") yield return (part.Path, "codex");
            else if (session.Harness == "claude" && part.Role == "cli-dir")
                foreach (var file in StorageGuard.Files(Path.Combine(part.Path, "tool-results")))
                    if (file.Length > TrimCut.Threshold && file.Extension.ToLowerInvariant() is ".txt" or ".log")
                        yield return (file.FullName, "text");
    }

    private static Cut? CutOne(string path, string kind, string key)
    {
        if (kind == "codex" && path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase))
            throw new StorageException("trim-unsupported: a compressed (.zst) rollout cannot be trimmed.");
        var info = new FileInfo(path);
        var (written, length) = (info.LastWriteTimeUtc, info.Length);
        var temp = $"{path}.trim-{Guid.NewGuid():N}";
        var keep = false;
        try
        {
            var stats = kind switch
            {
                "claude" => TrimCut.Jsonl(path, temp, line => TrimCut.ClaudeLine(line, key)),
                "codex" => TrimCut.Jsonl(path, temp, line => TrimCut.CodexLine(line, key)),
                _ => TrimCut.TextFile(path, temp, key),
            };
            keep = stats.Items > 0 && stats.BytesAfter < stats.BytesBefore;
            return keep ? new Cut(path, temp, written, length, stats) : null;
        }
        finally
        {
            if (!keep) File.Delete(temp);
        }
    }

    // a file that changed since it was cut is left alone; the modified time is kept
    private static void Swap(Cut cut)
    {
        var now = new FileInfo(cut.Path);
        if (now.Length != cut.Length || now.LastWriteTimeUtc != cut.Written)
            throw new StorageException("changed-while-trimming: the file was written to while it was being cut, so it was left alone.");
        File.SetLastWriteTimeUtc(cut.Temp, cut.Written);
        File.Replace(cut.Temp, cut.Path, null);
    }

    private TrimResult InPlace(StorageSession session, IArchiveStore store, string machineId, List<string> warnings)
    {
        var cuts = new List<Cut>();
        var failed = new List<string>();
        try
        {
            foreach (var (path, kind) in Targets(session))
                try
                {
                    if (CutOne(path, kind, session.Key) is { } cut) cuts.Add(cut);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add($"{path}: {ex.Message}"); }
            if (cuts.Count == 0)
                return failed.Count > 0 ? throw new StorageException("trim-failed: " + failed[0])
                    : new(session.Key, true, false, "nothing to trim: no tool output over 16 KB was found.", "", warnings);
            var stored = SafetyArchive(session, store, machineId); // throws: the original is untouched
            long before = 0, after = 0;
            var (items, done) = (0, 0);
            foreach (var cut in cuts)
                try
                {
                    Swap(cut);
                    before += cut.Stats.BytesBefore;
                    after += cut.Stats.BytesAfter;
                    items += cut.Stats.Items;
                    done++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add($"{cut.Path}: {ex.Message}"); }
            if (failed.Count > 0 && done == 0) throw new StorageException("trim-failed: " + failed[0]);
            warnings.AddRange(failed.Select(f => "Not trimmed: " + f));
            if (store is LocalArchiveStore)
                WriteInfo(Path.GetDirectoryName(stored)!, session.Key, "InPlace", before, after, items);
            else warnings.Add("The archive is on Drive; trim.json is only kept for a local archive folder.");
            return new(session.Key, true, false, "", "", warnings, before, after, items);
        }
        finally
        {
            foreach (var cut in cuts) File.Delete(cut.Temp);
        }
    }

    /// <summary>The verified archive made before anything is changed; the original is not removed.</summary>
    internal string SafetyArchive(StorageSession session, IArchiveStore store, string machineId)
    {
        var built = ArchiveFile.Create(session, workDir, machineId, ArchiveFile.NewId(machine.Now), machine.Now);
        try { return store.Put(built, session, workDir); }
        finally { File.Delete(built.ZipPath); }
    }

    internal static LocalArchiveStore LocalOnly(IArchiveStore store) => store as LocalArchiveStore
        ?? throw new StorageException("store-unsupported: this file is kept in a local archive folder; choose a local folder.");

    internal static string Sidecar(string folder, string key, string suffix) => Path.Combine(folder, ArchiveFile.KeySafe(key) + suffix);

    private void WriteInfo(string folder, string key, string mode, long before, long after, int items)
    {
        var info = new JsonObject
        {
            ["key"] = key, ["mode"] = mode, ["trimmedAt"] = machine.Now.UtcDateTime.ToString("o"), ["bytesBefore"] = before,
            ["bytesAfter"] = after, ["items"] = items,
        };
        LocalArchiveStore.WriteText(Sidecar(folder, key, ".trim.json"), info.ToJsonString(ArchiveFile.Compact));
    }

    /// <summary>The entries of a session for the trim copy and the summary; Codex and Antigravity readers come with S14 and S15.</summary>
    internal static List<TranscriptEntry> Transcript(StorageSession session)
    {
        var path = session.Harness == "claude" ? session.Parts.FirstOrDefault(p => p.Role == "transcript")?.Path : null;
        return path is not null ? ClaudeExport.Entries(path)
            : throw new StorageException("transcript-missing: this session has no transcript file to read.");
    }

    // the chat with every tool output over 16 KB cut, redacted like a handoff
    private TrimResult Copy(StorageSession session, IArchiveStore store)
    {
        var folder = LocalOnly(store).MonthFolder(session.Harness);
        var entries = HandoffMarkdown.Protect((transcripts ?? Transcript)(session));
        var md = new StringBuilder($"# {session.Title}\n\n- Session: {session.Key}\n");
        if (!string.IsNullOrEmpty(session.Cwd)) md.Append($"- Working directory: {session.Cwd}\n");
        md.Append('\n');
        var items = 0;
        foreach (var e in entries)
        {
            if (e.Role != "tool")
            {
                md.Append($"### {e.Role}\n{e.Text}\n\n");
                continue;
            }
            var argument = Regex.Replace(e.Tool?.Arg ?? "", @"\s+", " ").Trim();
            md.Append($"- tool `{e.Tool?.Name}`: {(argument.Length > 200 ? argument[..200] + "..." : argument)}\n");
            if (string.IsNullOrEmpty(e.Tool?.Output)) continue;
            var (text, cut) = TrimCut.Text(e.Tool.Output, session.Key);
            if (cut) items++;
            md.Append($"~~~\n{text}\n~~~\n");
        }
        var markdown = md.ToString();
        var after = Encoding.UTF8.GetByteCount(markdown);
        LocalArchiveStore.WriteText(Sidecar(folder, session.Key, ".trimmed.md"), markdown);
        // the copy holds the current transcript, so the earlier ones are not part of what it saves
        var before = session.Parts.Where(p => !p.Role.StartsWith("prior-", StringComparison.Ordinal)).Sum(p => p.Bytes);
        WriteInfo(folder, session.Key, "ReadOnlyCopy", before, after, items);
        return new(session.Key, true, false, "", "", [], before, after, items);
    }
}
