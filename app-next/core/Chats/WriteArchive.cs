using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

// One chat of one profile into the local Storage archive, in the format Storage restores from (src\Storage.Archive.ps1).
// Nothing is removed before the zip has been read back and every file in it matches.
public sealed partial class ChatPipeline
{
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private sealed record Part(string Role, string Path, string Rel, string ProfileId)
    {
        public long Size;
        public string Sha = "";
    }

    // the CLI sessions that records other than the ones going to the archive still use. A copy in another profile has the same
    // chat id, so only the records under the merging profile are leaving
    private static HashSet<string> Transcripts(IReadOnlyList<ChatProfile> all, string from, HashSet<string> leaving, CancellationToken ct)
    {
        var used = new HashSet<string>(Same);
        foreach (var profile in all)
            foreach (var session in CodeSessions.List(profile.SessionRoot, ct))
            {
                if (Same.Equals(profile.Id, from) && leaving.Contains(session.Id)) continue;
                if (ChatHead.Read(session.File)?.FirstValue("cliSessionId") is { } cli) used.Add(cli);
            }
        return used;
    }

    private List<Part> Parts(ChatProfile profile, List<string> records, string cli, bool shared)
    {
        var parts = records.Select(r => new Part("profile-meta", r, Path.GetRelativePath(profile.SessionRoot, r), profile.Id)).ToList();
        if (cli.Length == 0 || shared || cli.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return parts;
        var projects = Path.Combine(claudeHome, "projects");
        if (!Directory.Exists(projects)) return parts;
        foreach (var slug in Folders(projects))
        {
            var jsonl = Path.Combine(slug, cli + ".jsonl");
            if (File.Exists(jsonl)) parts.Add(new Part("transcript", jsonl, $@"{Path.GetFileName(slug)}\{cli}.jsonl", ""));
            var folder = new DirectoryInfo(Path.Combine(slug, cli));
            parts.AddRange(FolderFiles(folder).Select(f => new Part("cli-dir", f.FullName, Path.GetRelativePath(projects, f.FullName), "")));
        }
        return parts;
    }

    /// <summary>Archives one chat and removes it; an exception means it stays where it was.</summary>
    private void Archive(ChatProfile profile, string chatId, HashSet<string> used)
    {
        var records = Records(profile.SessionRoot, chatId);
        if (records.Count == 0) throw new IOException("Its file is already gone.");
        var head = ChatHead.Read(records[0]);
        var cli = head?.FirstValue("cliSessionId") ?? "";
        var shared = cli.Length > 0 && used.Contains(cli);
        var parts = Parts(profile, records, cli, shared);

        var id = cli.Length > 0 ? cli : chatId;
        var safe = string.Concat(id.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-' ? c : '_'));
        var suffix = shared ? "." + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{profile.Id}/{chatId}".ToLowerInvariant())))[..8] : "";
        var key = "claude:" + safe[..Math.Min(safe.Length, 128 - suffix.Length)] + suffix;

        var now = DateTime.UtcNow;
        var archiveId = now.ToString("yyyyMMddTHHmmssfff", CultureInfo.InvariantCulture);
        var month = DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var name = $"{key.Replace(':', '_')}.{archiveId}.harchive.zip";
        var folder = Path.Combine(archiveFolder!, "claude", month);
        var final = Path.Combine(folder, name);
        if (File.Exists(final)) throw new IOException("An archive with this id is already in the store.");

        var title = head?.FirstValue("title") ?? id;
        var activity = head?.Number("lastActivityAt") is double at ? (long)at : 0;
        var manifest = new JsonObject
        {
            ["format"] = "harness-archive", ["version"] = 1, ["archiveId"] = archiveId, ["key"] = key, ["harness"] = "claude", ["id"] = id,
            ["title"] = title, ["cwd"] = head?.FirstValue("cwd") ?? "", ["lastActivity"] = activity,
            ["archivedAt"] = now.ToString("o", CultureInfo.InvariantCulture), ["machineId"] = Environment.MachineName,
        };
        Directory.CreateDirectory(folder);
        var temp = final + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Zip(temp, parts, manifest, profile);
            Verify(temp, parts);
            File.Move(temp, final);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }

        var row = new JsonObject
        {
            ["key"] = key, ["harness"] = "claude", ["title"] = title, ["bytes"] = parts.Sum(p => p.Size),
            ["zipBytes"] = new FileInfo(final).Length, ["lastActivity"] = activity, ["archivedAt"] = now.ToString("o", CultureInfo.InvariantCulture),
            ["machineId"] = Environment.MachineName, ["entry"] = $"claude/{month}/{name}", ["sha256"] = FileSha(final), ["archiveId"] = archiveId,
        };
        var index = Path.Combine(archiveFolder!, "archive-index.jsonl");
        var rows = File.Exists(index) ? File.ReadAllLines(index, Encoding.UTF8).Where(l => l.Trim().Length > 0).ToList() : [];
        rows.Add(row.ToJsonString(Compact));
        writer.WriteText(index, string.Join("\n", rows) + "\n", op: "archive-index");

        Remove(parts);
    }

    private static void Zip(string path, List<Part> parts, JsonObject manifest, ChatProfile profile)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var listed = new JsonArray();
        var n = 0;
        foreach (var part in parts)
        {
            var name = $"files/{++n:0000}";
            var written = File.GetLastWriteTimeUtc(part.Path).Ticks;
            using (var source = new FileStream(part.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var target = zip.CreateEntry(name, CompressionLevel.Fastest).Open())
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = source.Read(buffer)) > 0)
                {
                    sha.AppendData(buffer, 0, read);
                    target.Write(buffer, 0, read);
                    part.Size += read;
                }
                part.Sha = Convert.ToHexStringLower(sha.GetHashAndReset());
            }
            listed.Add(new JsonObject
            {
                ["role"] = part.Role, ["originalPath"] = part.Path, ["rel"] = part.Rel, ["entry"] = name, ["size"] = part.Size,
                ["sha256"] = part.Sha, ["kind"] = "file", ["profileId"] = part.ProfileId, ["mtimeUtcTicks"] = written,
            });
        }
        manifest["parts"] = listed;
        manifest["restore"] = new JsonObject
        {
            ["claude"] = new JsonObject { ["profiles"] = new JsonArray(new JsonObject { ["profileId"] = profile.Id, ["name"] = profile.Name }) },
        };
        using var writer = new StreamWriter(zip.CreateEntry("archive.json").Open(), new UTF8Encoding(false));
        writer.Write(manifest.ToJsonString(Compact));
    }

    private static void Verify(string path, List<Part> parts)
    {
        using var zip = ZipFile.OpenRead(path);
        for (var i = 0; i < parts.Count; i++)
        {
            var entry = zip.GetEntry($"files/{i + 1:0000}") ?? throw new IOException("The new archive does not read back correctly.");
            using var stream = entry.Open();
            if (entry.Length != parts[i].Size || Convert.ToHexStringLower(SHA256.HashData(stream)) != parts[i].Sha)
                throw new IOException("The new archive does not read back correctly.");
        }
    }

    // lower case, as Storage writes and checks it
    private static string FileSha(string path) => SafeWriter.Sha256(path).ToLowerInvariant();

    // only files that are still what went into the archive; the records last, so a chat never loses its record first
    private void Remove(List<Part> parts)
    {
        foreach (var part in parts.OrderBy(p => p.Role == "profile-meta" ? 1 : 0))
        {
            if (!File.Exists(part.Path)) continue;
            if (FileSha(part.Path) != part.Sha)
            {
                log?.Invoke($"Not removed, it changed after it was archived: {part.Path}");
                continue;
            }
            File.Delete(part.Path);
            if (part.Role != "cli-dir") continue;
            for (var d = Path.GetDirectoryName(part.Path); d is not null && !d.Equals(Path.Combine(claudeHome, "projects"), StringComparison.OrdinalIgnoreCase)
                 && Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any(); d = Path.GetDirectoryName(d))
                Directory.Delete(d);
        }
    }
}
