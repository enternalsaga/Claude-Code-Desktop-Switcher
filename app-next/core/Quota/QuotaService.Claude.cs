using System.Globalization;
using System.Text.Json;

namespace Switcher.Core;

public sealed partial class QuotaService
{
    private const string History = "plan-usage-history.json";

    private sealed record Sample(long T, string Org, double? Fh, double? Sd);

    /// <summary>What a usage history says, before staleness, which depends on the time of the call.</summary>
    public sealed record UsageHistory(string CapturedAt, QuotaWindow? FiveHour, QuotaWindow? SevenDay, string Note);

    /// <summary>
    /// The folders that may hold the history, best first (Get-ClaudeUsageHistoryDirs): the parent of the session root, the
    /// profile folder, and for a Store build the copy of the profile folder in the package's LocalCache.
    /// </summary>
    public static IReadOnlyList<string> ClaudeUsageDirs(string? sessionRoot, string? profilePath, string localAppData, string? msixDefaultProfilePath)
    {
        var dirs = new List<string>();
        if (!string.IsNullOrEmpty(sessionRoot) && Path.GetDirectoryName(sessionRoot) is { } parent) dirs.Add(parent);
        if (!string.IsNullOrEmpty(profilePath))
        {
            dirs.Add(profilePath);
            var prefix = localAppData.TrimEnd('\\') + "\\";
            if (msixDefaultProfilePath is not null && profilePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var cache = Path.GetDirectoryName(Path.GetDirectoryName(msixDefaultProfilePath))!; // <package>\LocalCache\Roaming\Claude
                dirs.Add(Path.Combine(cache, "Local", profilePath[prefix.Length..]));
            }
        }
        return dirs;
    }

    /// <summary>The usage history of a Claude profile: the one that is there, else where it would appear. Null without a folder.</summary>
    public static string? ClaudeHistoryFile(QuotaProfile? profile)
    {
        var dirs = (profile?.UsageDirs ?? []).Where(d => d.Length > 0).ToList();
        var there = dirs.Select(d => Path.Combine(d, History)).FirstOrDefault(File.Exists);
        return there ?? (dirs.FirstOrDefault(Directory.Exists) is { } folder ? Path.Combine(folder, History) : null);
    }

    private ProfileQuota ReadClaude(QuotaProfile? profile, string id, DateTime nowUtc)
    {
        const string nothing = "Claude has not recorded usage yet";
        var file = ClaudeHistoryFile(profile);
        if (file is null || !File.Exists(file)) return None("claude", id, nothing);

        UsageHistory? history;
        try { history = Cached(file, path => ParseUsageHistory(ReadText(path))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return None("claude", id, "the usage history of Claude could not be read");
        }
        if (history is null) return None("claude", id, nothing);

        var stale = nowUtc - Utc(history.CapturedAt) > ClaudeStale;
        return new("claude", id, "claude-desktop-history", history.CapturedAt, history.FiveHour, history.SevenDay, stale, history.Note);
    }

    /// <summary>Read-ClaudeUsageHistory: the sample with the largest t. Null without samples; throws on text that is not JSON.</summary>
    public static UsageHistory? ParseUsageHistory(string json)
    {
        var samples = new List<Sample>();
        using var doc = JsonDocument.Parse(json.TrimStart('﻿'));
        if (doc.RootElement.TryGetProperty("samples", out var list))
            foreach (var s in list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray()] : new[] { list })
            {
                if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty("t", out var t) || t.ValueKind != JsonValueKind.Number) continue;
                var used = s.TryGetProperty("u", out var u) && u.ValueKind == JsonValueKind.Object ? u : default;
                var org = s.TryGetProperty("org", out var o) ? o.ToString() : "";
                samples.Add(new Sample((long)t.GetDouble(), org, Number(used, "fh"), Number(used, "sd")));
            }
        if (samples.Count == 0) return null;

        var newest = samples.MaxBy(s => s.T)!;
        var notes = new List<string>();
        var five = HistoryWindow(samples, newest, s => s.Fh, TimeSpan.FromHours(5), "5-hour", "HH:mm", notes);
        var seven = HistoryWindow(samples, newest, s => s.Sd, TimeSpan.FromDays(7), "7-day", "yyyy-MM-dd HH:mm", notes);
        if (samples.Select(s => s.Org).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1) notes.Add($"org {newest.Org}");
        return new(Iso(DateTimeOffset.FromUnixTimeMilliseconds(newest.T))!, five, seven, string.Join("; ", notes));
    }

    private static double? Number(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    // the newest sample's value, else the newest earlier one still inside the window; never 0 for a missing value
    private static QuotaWindow? HistoryWindow(
        List<Sample> samples, Sample newest, Func<Sample, double?> value, TimeSpan age, string label, string format, List<string> notes)
    {
        if (value(newest) is { } current) return new(current, null);
        var older = samples.Where(s => s.T < newest.T && newest.T - s.T < age.TotalMilliseconds && value(s) is not null).MaxBy(s => s.T);
        if (older is null) return null;
        var when = DateTimeOffset.FromUnixTimeMilliseconds(older.T).LocalDateTime.ToString(format, CultureInfo.InvariantCulture);
        notes.Add($"{label} value from {when}");
        return new(value(older)!.Value, null);
    }
}
