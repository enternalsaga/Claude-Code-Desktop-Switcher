namespace Switcher.Core;

public sealed partial class QuotaService
{
    private static readonly TimeSpan AntigravityStale = TimeSpan.FromMinutes(15);

    // what AgyUsage kept: agy is never started from here
    private static ProfileQuota ReadAntigravity(QuotaProfile? profile, string id, DateTime nowUtc)
    {
        if (profile?.CacheFile is null) return None("antigravity", id, "not available");
        var read = AgyUsage.Read(profile.CacheFile);
        var gemini = read?.Groups.FirstOrDefault(g => g.Gemini);
        if (gemini is null) return None("antigravity", id, "no reading yet");
        return new("antigravity", id, "agy-usage", read!.CapturedAt, gemini.FiveHour, gemini.SevenDay,
            nowUtc - Utc(read.CapturedAt) > AntigravityStale, "");
    }
}
