using System.Text.Json;

namespace Switcher.Core;

public sealed record Quota(double? FiveHour, double? SevenDay, DateTime? CapturedAt, bool Stale, string Note);

/// <summary>plan-usage-history.json of a Claude profile, the rules of Read-ClaudeUsageHistory (Harness.Quota.ps1). Read only.</summary>
public static class QuotaReader
{
    private sealed record Sample(long T, string Org, double? Fh, double? Sd);

    public static Quota Read(ClaudeProfile profile, DateTime nowUtc)
    {
        var file = profile.UsageDirs.Select(d => Path.Combine(d, "plan-usage-history.json")).FirstOrDefault(File.Exists);
        if (file is null) return new Quota(null, null, null, false, "Claude has not recorded usage yet");
        try { return Parse(ChatReader.ReadShared(file), nowUtc); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new Quota(null, null, null, false, "the usage history of Claude could not be read");
        }
    }

    public static Quota Parse(byte[] json, DateTime nowUtc)
    {
        var samples = new List<Sample>();
        ReadOnlyMemory<byte> memory = json;
        if (json.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) memory = memory[3..];
        using var doc = JsonDocument.Parse(memory);
        if (doc.RootElement.TryGetProperty("samples", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var s in list.EnumerateArray())
            {
                if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty("t", out var t) || t.ValueKind != JsonValueKind.Number) continue;
                var u = s.TryGetProperty("u", out var used) && used.ValueKind == JsonValueKind.Object ? used : default;
                samples.Add(new Sample((long)t.GetDouble(), s.TryGetProperty("org", out var o) ? o.ToString() : "", Number(u, "fh"), Number(u, "sd")));
            }
        if (samples.Count == 0) return new Quota(null, null, null, false, "Claude has not recorded usage yet");

        var newest = samples.MaxBy(s => s.T)!;
        var notes = new List<string>();
        var five = Window(samples, newest, s => s.Fh, TimeSpan.FromHours(5), "5-hour", "HH:mm", notes);
        var seven = Window(samples, newest, s => s.Sd, TimeSpan.FromDays(7), "7-day", "yyyy-MM-dd HH:mm", notes);
        if (samples.Select(s => s.Org).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1) notes.Add($"org {newest.Org}");
        var captured = DateTimeOffset.FromUnixTimeMilliseconds(newest.T).UtcDateTime;
        return new Quota(five, seven, captured, (nowUtc - captured).TotalMinutes > 15, string.Join("; ", notes));
    }

    private static double? Number(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    // the newest sample's value, else the newest earlier one still inside the window; never 0 for a missing value
    private static double? Window(List<Sample> samples, Sample newest, Func<Sample, double?> value, TimeSpan age, string label, string format, List<string> notes)
    {
        if (value(newest) is { } now) return now;
        var older = samples.Where(s => s.T < newest.T && newest.T - s.T < age.TotalMilliseconds && value(s) is not null).MaxBy(s => s.T);
        if (older is null) return null;
        notes.Add($"{label} value from {DateTimeOffset.FromUnixTimeMilliseconds(older.T).LocalDateTime.ToString(format)}");
        return value(older);
    }
}
