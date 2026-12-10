using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>Activity is Unix milliseconds; Format is db, or pb for an old encrypted chat.</summary>
public sealed record AgyChat(string ChatId, string Title, string? Cwd, long Activity, string? Parent, string Format, AgyProfile Profile);

/// <summary>
/// One chat per local conversation file. Titles and folders come from conversation_summaries.db when the app has one, read
/// from a copy; rows without a local file are not listed, as they cannot be exported.
/// </summary>
public static class AgyChats
{
    /// <summary>file:///h:/x%20y as H:\x y; null for anything that is not a file URI.</summary>
    public static string? WorkspacePath(string? uri)
    {
        var match = Regex.Match(uri ?? "", @"\Afile:///(.+)\z", RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        var path = Uri.UnescapeDataString(match.Groups[1].Value).Replace('/', '\\');
        return Regex.IsMatch(path, "^[A-Za-z]:") ? char.ToUpperInvariant(path[0]) + path[1..] : path;
    }

    /// <summary>The first workspace of a summaries row: a JSON array of file URIs.</summary>
    public static string? FirstWorkspace(string? workspaceUris)
    {
        if (string.IsNullOrEmpty(workspaceUris)) return null;
        try
        {
            using var document = JsonDocument.Parse(workspaceUris);
            var root = document.RootElement;
            var first = root.ValueKind != JsonValueKind.Array ? root : root.GetArrayLength() > 0 ? root[0] : default;
            return first.ValueKind == JsonValueKind.String ? WorkspacePath(first.GetString()) : null;
        }
        catch (JsonException) { return null; }
    }

    // the first line of the first top-level brain\<id>\*.md, without heading marks
    private static string? BrainTitle(string dataDir, string id)
    {
        var folder = new DirectoryInfo(Path.Combine(dataDir, "brain", id));
        if (!folder.Exists) return null;
        foreach (var file in folder.EnumerateFiles("*.md").OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            var line = File.ReadLines(file.FullName, Encoding.UTF8).Take(12).FirstOrDefault(l => l.Trim().Length > 0);
            if (line is not null) return Regex.Replace(line, @"^\s*#+\s*", "").Trim();
        }
        return null;
    }

    // null when the file is missing or cannot be read, so the list falls back to the files
    private static Dictionary<string, Dictionary<string, object?>>? Summaries(string dataDir, Action<string>? log)
    {
        var database = Path.Combine(dataDir, "conversation_summaries.db");
        if (!File.Exists(database)) return null;
        string? snapshot = null;
        try
        {
            snapshot = SqliteReader.Snapshot(database, log);
            using var reader = new SqliteReader(snapshot);
            var rows = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in reader.Query("select conversation_id, title, preview, last_modified_time, workspace_uris, parent_conversation_id, status from conversation_summaries"))
                rows[Text(row, "conversation_id") ?? ""] = row;
            return rows;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke("The Antigravity chat summaries could not be read: " + ex.Message);
            return null;
        }
        finally
        {
            if (snapshot is not null) SqliteReader.Remove(snapshot);
        }
    }

    private static string? Text(Dictionary<string, object?> row, string name) =>
        row.GetValueOrDefault(name) is { } value && Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } text ? text : null;

    /// <summary>The time of a summaries row, or of the file.</summary>
    public static long Activity(string? stamp, DateTime written) =>
        (DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at : new DateTimeOffset(written.ToUniversalTime())).ToUnixTimeMilliseconds();

    public static List<AgyChat> List(AgyProfile profile, Action<string>? log = null)
    {
        var folder = new DirectoryInfo(Path.Combine(profile.DataDir, "conversations"));
        if (!folder.Exists) return [];
        var files = new SortedDictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in folder.EnumerateFiles())
        {
            var extension = file.Extension.ToLowerInvariant();
            if (extension is not (".db" or ".pb")) continue;
            var id = Path.GetFileNameWithoutExtension(file.Name);
            if (extension == ".db" || !files.ContainsKey(id)) files[id] = file;
        }
        var summaries = Summaries(profile.DataDir, log);
        return files.Select(pair =>
        {
            var (id, file) = (pair.Key, pair.Value);
            var row = summaries?.GetValueOrDefault(id);
            var title = row is null ? null : Text(row, "title") ?? Text(row, "preview");
            return new AgyChat(id, title ?? BrainTitle(profile.DataDir, id) ?? id, row is null ? null : FirstWorkspace(Text(row, "workspace_uris")),
                Activity(row is null ? null : Text(row, "last_modified_time"), file.LastWriteTimeUtc),
                row is null ? null : Text(row, "parent_conversation_id"), file.Extension[1..].ToLowerInvariant(), profile);
        }).ToList();
    }
}
