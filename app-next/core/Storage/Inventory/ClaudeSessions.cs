using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// One session per transcript id: the jsonl, its folder and the local file of every profile that lists it. A session no
/// profile lists is CLI-only. The transcripts a resumed chat had before belong to its session, as "prior-" parts.
/// </summary>
public static partial class StorageInventory
{
    private sealed record ProfileRef(string ProfileId, string ProfileName, FileInfo File, StorageLocalMeta Meta, bool Unreadable);

    /// <param name="only">The transcript ids to build, or null for every one (UI-42A). Every record is read either way.</param>
    private static List<StorageSession> Claude(StorageRoots roots, Scan scan, List<ProfileRef> refs, IReadOnlySet<string>? only = null)
    {
        var transcripts = Transcripts(roots.ClaudeProjects, scan.Ct);
        if (only is not null)
        {
            // a chat takes its earlier transcripts with it
            var wanted = EarlierOf(refs).Where(e => only.Contains(e.Chat)).Select(e => e.Earlier).Concat(only).ToHashSet(Same);
            transcripts = transcripts.Where(t => wanted.Contains(t.Cli)).ToList();
        }
        scan.Expect("claude", refs.Count + transcripts.Count);
        ReadAhead(transcripts.Where(t => t.File is not null).Select(t => t.File!), scan, StorageMetaReader.Transcript);

        var by = new Dictionary<string, Builder>(Same);
        foreach (var (cli, file, folder) in transcripts)
        {
            if (scan.Ct.IsCancellationRequested) break;
            if (!by.TryGetValue(cli, out var b)) by[cli] = b = new Builder("claude", cli);
            AddTranscript(b, file, folder, scan);
            scan.Step("claude");
        }
        foreach (var r in refs.Where(r => only is null || only.Contains(Current(r))))
        {
            var id = Current(r);
            if (!by.TryGetValue(id, out var b)) by[id] = b = new Builder("claude", id);
            b.Parts.Add(new StoragePart("profile-meta", r.File.FullName, "file", r.File.Length, r.File.LastWriteTimeUtc.Ticks, r.ProfileId));
            b.Profile(r.ProfileId, r.ProfileName);
            if (r.Unreadable) b.Flags = b.Flags with { DbUnreadable = true };
            var at = r.Meta.Activity ?? Milliseconds(r.File.LastWriteTimeUtc.Ticks);
            if (r.Meta.Title is not null && at > b.RefAt) (b.RefTitle, b.RefAt) = (r.Meta.Title, at);
            if (r.Meta.Cwd is not null) b.Cwd = r.Meta.Cwd;
            if (at > b.Activity) b.Activity = at;
            if (r.Meta.Created is not null) b.Created = r.Meta.Created;
            scan.Step("claude");
        }
        var unreadable = refs.Any(r => r.Unreadable);
        // what a record lists, now or before a resume, was made in Desktop; the same rule as the merged chat list
        var listed = refs.SelectMany(r => (r.Meta.Prior ?? []).Prepend(Current(r))).ToHashSet(Same);
        // a record that cannot be read may list any of them as its current one, so then nothing is joined
        if (!unreadable)
        {
            JoinPrior(by, refs);
            // kept for UI-39, ids without a file included
            foreach (var chat in EarlierOf(refs).GroupBy(e => e.Chat, Same)) scan.Earlier[chat.Key] = chat.Select(e => e.Earlier).ToList();
        }
        return by.Where(pair => only is null || only.Contains(pair.Key)).Select(pair =>
        {
            var (id, b) = (pair.Key, pair.Value);
            // it may belong to the profile file that could not be read
            if (b.Profiles.Count == 0 && unreadable) b.Flags = b.Flags with { DbUnreadable = true };
            b.Source = listed.Contains(id) ? "Desktop" : "CLI";
            b.Flags = b.Flags with { Trimmable = b.Parts.Any(p => p.Role == "transcript") };
            if (b.AltTitle is null && b.RefTitle is null && id.Length >= 8) b.AltTitle = "Chat " + id[..8];
            return b.Build();
        }).ToList();
    }

    // the transcript and its folder as parts, with what the transcript says of the chat
    private static void AddTranscript(Builder b, FileInfo? file, DirectoryInfo? folder, Scan scan)
    {
        if (file is not null)
        {
            b.Parts.Add(new StoragePart("transcript", file.FullName, "file", file.Length, file.LastWriteTimeUtc.Ticks));
            if (!DirMeasure.IsCloudPlaceholder(file.Attributes))
            {
                try
                {
                    var m = scan.Cache.Get(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, StorageMetaReader.Transcript);
                    b.AltTitle ??= m.Title;
                    b.Cwd ??= m.Cwd;
                    if (m.Last > b.Activity) b.Activity = m.Last.Value;
                    b.Created ??= m.First;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // not known what it holds, so nothing may remove it
                    b.Flags = b.Flags with { DbUnreadable = true };
                    scan.Warnings.Add($"Could not read {file.FullName}: {ex.Message}");
                }
            }
        }
        if (folder is not null)
        {
            var size = DirMeasure.Measure(folder.FullName, scan.Ct);
            b.Parts.Add(new StoragePart("cli-dir", folder.FullName, "dir", size.Bytes, size.NewestTicks, Files: size.Files));
        }
    }

    private static string Current(ProfileRef r) => r.Meta.Cli ?? Path.GetFileNameWithoutExtension(r.File.Name);

    // An earlier transcript that is the current one of no record goes to the chat that listed it last. One that another
    // record still shows stays a row of its own, so removing one chat never takes what another one opens.
    private static IEnumerable<(string Chat, string Earlier)> EarlierOf(List<ProfileRef> refs)
    {
        var current = refs.Select(Current).ToHashSet(Same);
        var taken = new HashSet<string>(Same);
        foreach (var r in refs.OrderByDescending(r => r.Meta.Activity ?? Milliseconds(r.File.LastWriteTimeUtc.Ticks)))
            foreach (var id in r.Meta.Prior ?? [])
                if (!current.Contains(id) && taken.Add(id)) yield return (Current(r), id);
    }

    private static void JoinPrior(Dictionary<string, Builder> by, List<ProfileRef> refs)
    {
        foreach (var (cli, id) in EarlierOf(refs))
        {
            if (!by.TryGetValue(cli, out var chat) || !by.Remove(id, out var earlier)) continue;
            chat.Parts.AddRange(earlier.Parts.Select(p => p with { Role = "prior-" + p.Role }));
            chat.AltTitle ??= earlier.AltTitle;
            chat.Cwd ??= earlier.Cwd;
            chat.Activity = Math.Max(chat.Activity, earlier.Activity);
            if (earlier.Flags.DbUnreadable) chat.Flags = chat.Flags with { DbUnreadable = true };
        }
    }

    // first reads of many files go in parallel; a file that fails here is read again, in turn, by the caller, who reports it
    private static void ReadAhead<T>(IEnumerable<FileInfo> files, Scan scan, Func<string, T> read)
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) };
        Parallel.ForEach(files.Where(f => !DirMeasure.IsCloudPlaceholder(f.Attributes)), options, file =>
        {
            if (scan.Ct.IsCancellationRequested) return;
            try { scan.Cache.Get(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, read); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        });
    }

    private static List<ProfileRef> ProfileRefs(IReadOnlyList<StorageClaudeRoot> profiles, Scan scan)
    {
        var found = new List<(StorageClaudeRoot Profile, FileInfo File)>();
        foreach (var profile in profiles)
            foreach (var account in DirMeasure.Entries(profile.SessionRoot).OfType<DirectoryInfo>())
                foreach (var organisation in DirMeasure.Entries(account.FullName).OfType<DirectoryInfo>())
                    found.AddRange(DirMeasure.Entries(organisation.FullName).OfType<FileInfo>()
                        .Where(f => f.Name.StartsWith("local_", StringComparison.OrdinalIgnoreCase) && Same.Equals(f.Extension, ".json"))
                        .Select(f => (profile, f)));
        ReadAhead(found.Select(f => f.File), scan, StorageMetaReader.Local);

        var refs = new List<ProfileRef>();
        foreach (var (profile, file) in found)
        {
            if (scan.Ct.IsCancellationRequested) break;
            var meta = new StorageLocalMeta();
            var unreadable = false;
            try { meta = scan.Cache.Get(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, StorageMetaReader.Local); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                unreadable = true;
                scan.Warnings.Add($"Could not read {file.FullName}: {ex.Message} The sessions of this profile are marked unreadable until the next scan can read it.");
            }
            refs.Add(new ProfileRef(profile.Id, profile.Name, file, meta, unreadable));
        }
        return refs;
    }

    // every <slug>\<id>.jsonl under projects with its <id> folder (subagents, tool results), and an <id> folder on its own
    private static List<(string Cli, FileInfo? File, DirectoryInfo? Folder)> Transcripts(string projects, CancellationToken ct)
    {
        var found = new List<(string, FileInfo?, DirectoryInfo?)>();
        foreach (var slug in DirMeasure.Entries(projects).OfType<DirectoryInfo>())
        {
            if (ct.IsCancellationRequested) break;
            var entries = DirMeasure.Entries(slug.FullName);
            var folders = entries.OfType<DirectoryInfo>().ToDictionary(d => d.Name, Same);
            var seen = new HashSet<string>(Same);
            foreach (var file in entries.OfType<FileInfo>().Where(f => Same.Equals(f.Extension, ".jsonl")))
            {
                var cli = Path.GetFileNameWithoutExtension(file.Name);
                seen.Add(cli);
                found.Add((cli, file, folders.GetValueOrDefault(cli)));
            }
            found.AddRange(folders.Where(f => !seen.Contains(f.Key) && Regex.IsMatch(f.Key, $@"\A{GuidPattern}\z"))
                .Select(f => (f.Key, (FileInfo?)null, (DirectoryInfo?)f.Value)));
        }
        return found;
    }
}
