using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

public sealed partial class QuotaService
{
    private const int CodexTailBytes = 256 * 1024;
    private readonly ConcurrentDictionary<string, (string Day, long Ticks, string File)> days = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Rollout(string CapturedAt, QuotaWindow? FiveHour, QuotaWindow? SevenDay, string Note);

    [GeneratedRegex(@"\A\d{4}\z")] private static partial Regex Year();
    [GeneratedRegex(@"\A\d{2}\z")] private static partial Regex TwoDigits();

    private ProfileQuota ReadCodex(QuotaProfile? profile, string id, DateTime nowUtc)
    {
        const string nothing = "no turn yet";
        if (string.IsNullOrEmpty(profile?.CodexHome)) return None("codex", id, nothing);
        var file = FindNewestRollout(profile.CodexHome);
        if (file is null) return None("codex", id, nothing);
        var read = Cached(file, ReadRollout);
        if (read is null) return None("codex", id, nothing);

        var stale = new[] { read.FiveHour, read.SevenDay }.Any(w => w?.ResetsAt is { } at && Utc(at) <= nowUtc);
        return new("codex", id, "codex-rollout", read.CapturedAt, read.FiveHour, read.SevenDay, stale, read.Note);
    }

    /// <summary>
    /// The newest plain rollout-*.jsonl: sessions\YYYY\MM\DD, newest day first, the first day that holds one. The answer is
    /// remembered while that day folder keeps its time (a new rollout changes it).
    /// </summary>
    public string? FindNewestRollout(string codexHome)
    {
        foreach (var year in NumberedDirs(Path.Combine(codexHome, "sessions"), Year()))
            foreach (var month in NumberedDirs(year.FullName, TwoDigits()))
                foreach (var day in NumberedDirs(month.FullName, TwoDigits()))
                {
                    if (days.TryGetValue(codexHome, out var hit) && hit.Day == day.FullName && hit.Ticks == day.LastWriteTimeUtc.Ticks && File.Exists(hit.File))
                        return hit.File;
                    var file = day.GetFiles("rollout-*.jsonl")
                        .Where(f => f.Name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                        .MaxBy(f => f.LastWriteTimeUtc);
                    if (file is null) continue;
                    days[codexHome] = (day.FullName, day.LastWriteTimeUtc.Ticks, file.FullName);
                    return file.FullName;
                }
        return null;
    }

    private static IEnumerable<DirectoryInfo> NumberedDirs(string path, Regex name)
    {
        var folder = new DirectoryInfo(path);
        return folder.Exists ? folder.GetDirectories().Where(d => name.IsMatch(d.Name)).OrderByDescending(d => int.Parse(d.Name, CultureInfo.InvariantCulture)) : [];
    }

    // the last token_count line that parses; a line cut off at either end is skipped
    private static Rollout? ReadRollout(string path)
    {
        var lines = ReadText(path, CodexTailBytes).Split('\n');
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            if (!lines[i].Contains("\"token_count\"", StringComparison.Ordinal)) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(lines[i]); }
            catch (JsonException) { continue; }
            using (doc)
            {
                var root = doc.RootElement;
                var payload = Child(root, "payload");
                if (Text(root, "type") != "event_msg" || Text(payload, "type") != "token_count") continue;
                var at = DateTimeOffset.TryParse(Text(root, "timestamp"), CultureInfo.InvariantCulture, out var stamp)
                    ? Iso(stamp)!
                    : Iso(File.GetLastWriteTimeUtc(path))!;
                var limits = Child(payload, "rate_limits");
                if (limits.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return new(at, null, null, "no rate limits (API key?)");

                QuotaWindow? five = null, seven = null;
                foreach (var window in new[] { Child(limits, "primary"), Child(limits, "secondary") })
                {
                    if (window.ValueKind != JsonValueKind.Object) continue;
                    var minutes = Number(window, "window_minutes");
                    var read = Number(window, "used_percent") is { } used ? new QuotaWindow(used, UnixSeconds(Number(window, "resets_at"))) : null;
                    if (minutes == 300) five = read;
                    else if (minutes == 10080) seven = read;
                }
                return new(at, five, seven, "");
            }
        }
        return null;
    }

    private static JsonElement Child(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) ? v : default;

    private static string? Text(JsonElement parent, string name) =>
        Child(parent, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    private static string? UnixSeconds(double? seconds)
    {
        if (seconds is null) return null;
        try { return Iso(DateTimeOffset.FromUnixTimeSeconds((long)seconds.Value)); }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}
