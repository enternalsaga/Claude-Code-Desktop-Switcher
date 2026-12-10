using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// The backups of replaced files, shared with the PowerShell app (src\Harness.SafeWrite.ps1): &lt;home&gt;\backups\&lt;yyyyMMdd&gt;\
/// &lt;op&gt;-&lt;HHmmssfff&gt;-&lt;leaf&gt;, one line per backup in index.jsonl { at, op, original, backup, sha256 }.
/// </summary>
internal sealed class BackupStore(string switcherHome)
{
    private static readonly UTF8Encoding Utf8 = new(false);

    public string Root { get; } = Path.Combine(switcherHome, "backups");
    public string IndexPath => Path.Combine(Root, "index.jsonl");

    public static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public string Copy(string path, string op)
    {
        var now = DateTime.UtcNow;
        var folder = Directory.CreateDirectory(Path.Combine(Root, now.ToString("yyyyMMdd", CultureInfo.InvariantCulture))).FullName;
        var name = $"{op}-{now.ToString("HHmmssfff", CultureInfo.InvariantCulture)}-{Path.GetFileName(path)}";
        var backup = Path.Combine(folder, name);
        for (var i = 1; File.Exists(backup); i++) backup = Path.Combine(folder, $"{name}.{i}");
        File.Copy(path, backup);
        return backup;
    }

    public void AddLine(string op, string original, string backup)
    {
        var at = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        var line = $"{{\"at\":{JsonText.Quote(at)},\"op\":{JsonText.Quote(op)},\"original\":{JsonText.Quote(original)}," +
                   $"\"backup\":{JsonText.Quote(backup)},\"sha256\":{JsonText.Quote(Sha256(backup))}}}\n";
        File.AppendAllText(IndexPath, line, Utf8);
    }

    private sealed record Entry(DateTime At, string Original, string Backup, string Line, long Size);

    /// <summary>Keeps at most <paramref name="maxPerPath"/> per original, <paramref name="maxDays"/> days and <paramref name="maxBytes"/>
    /// in all, and never a held backup. A line whose backup is gone leaves the index.</summary>
    public void Retain(IReadOnlySet<string> held, int maxPerPath, int maxDays, long maxBytes, DateTime now)
    {
        if (!File.Exists(IndexPath)) return;
        var entries = File.ReadAllLines(IndexPath).Select(Parse).OfType<Entry>().ToList();
        var drop = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var e in entries)
            if ((now - e.At).TotalDays > maxDays && !held.Contains(e.Backup)) drop.Add(e.Backup);
        foreach (var group in entries.GroupBy(e => e.Original, StringComparer.OrdinalIgnoreCase))
        {
            var kept = 0;
            foreach (var e in group.OrderByDescending(e => e.At))
            {
                if (drop.Contains(e.Backup)) continue;
                if (++kept > maxPerPath && !held.Contains(e.Backup)) drop.Add(e.Backup);
            }
        }
        var total = entries.Where(e => !drop.Contains(e.Backup)).Sum(e => e.Size);
        foreach (var e in entries.OrderBy(e => e.At))
        {
            if (total <= maxBytes) break;
            if (drop.Contains(e.Backup) || held.Contains(e.Backup)) continue;
            drop.Add(e.Backup);
            total -= e.Size;
        }

        foreach (var backup in drop.ToList())
        {
            try
            {
                File.Delete(backup);
                var folder = Path.GetDirectoryName(backup)!;
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (File.Exists(backup)) drop.Remove(backup);
            }
        }

        var left = new StringBuilder();
        foreach (var e in entries.Where(e => !drop.Contains(e.Backup))) left.Append(e.Line).Append('\n');
        var temp = $"{IndexPath}.tmp-{Guid.NewGuid():N}";
        File.WriteAllText(temp, left.ToString(), Utf8);
        File.Replace(temp, IndexPath, null);
    }

    // A line that is no JSON, or whose backup is gone, is left out. A date that cannot be read throws, as in PowerShell: nothing
    // is removed then.
    private static Entry? Parse(string line)
    {
        if (line.Trim().Length == 0) return null;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(line); }
        catch (JsonException) { return null; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            var backup = Text("backup");
            if (backup.Length == 0 || !File.Exists(backup)) return null;
            return new Entry(Date(Text("at")), Text("original"), backup, line, new FileInfo(backup).Length);
        }
    }

    private static DateTime Date(string at)
    {
        // the form ConvertTo-Json gives a DateTime object
        var epoch = Regex.Match(at, @"^/Date\((-?\d+)\)/$", RegexOptions.CultureInvariant);
        if (epoch.Success) return DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(epoch.Groups[1].Value, CultureInfo.InvariantCulture)).UtcDateTime;
        return DateTime.Parse(at, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
    }
}
