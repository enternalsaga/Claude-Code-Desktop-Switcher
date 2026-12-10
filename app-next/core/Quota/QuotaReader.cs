using System.Globalization;
using System.Text;

namespace Switcher.Core;

/// <summary>The flat shape the spike's page and the contracts file use. UI-3 moves them to <see cref="ProfileQuota"/>.</summary>
public sealed record Quota(double? FiveHour, double? SevenDay, DateTime? CapturedAt, bool Stale, string Note);

/// <summary><see cref="QuotaService"/> for a Claude profile in the old shape, with one instance so files are parsed once.</summary>
public static class QuotaReader
{
    private static QuotaService shared = new();

    /// <summary>Forgets what was parsed.</summary>
    public static void Reset() => shared = new();

    public static Quota Read(ProfileListItem profile, IReadOnlyList<string> usageDirs, DateTime nowUtc) =>
        Flat(shared.Read("claude", new QuotaProfile(profile.Id, profile.Name, usageDirs), nowUtc));

    public static Quota Parse(byte[] json, DateTime nowUtc)
    {
        var history = QuotaService.ParseUsageHistory(Encoding.UTF8.GetString(json));
        if (history is null) return new Quota(null, null, null, false, "Claude has not recorded usage yet");
        var captured = Time(history.CapturedAt)!.Value;
        return new Quota(history.FiveHour?.UsedPercent, history.SevenDay?.UsedPercent, captured, (nowUtc - captured).TotalMinutes > 15, history.Note);
    }

    private static Quota Flat(ProfileQuota q) =>
        new(q.FiveHour?.UsedPercent, q.SevenDay?.UsedPercent, Time(q.CapturedAt), q.Stale, q.Note);

    private static DateTime? Time(string? iso) =>
        iso is null ? null : DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture).UtcDateTime;
}
