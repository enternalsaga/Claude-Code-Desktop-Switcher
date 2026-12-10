using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The cases of tests\Quota.Tests.ps1, on the same fixtures.</summary>
public sealed class QuotaTests : IDisposable
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "RepoFixtures", "quota");
    private static readonly DateTime CodexNow = new(2026, 12, 9, 15, 20, 0, DateTimeKind.Utc);
    private static readonly DateTime ClaudeNow = DateTimeOffset.FromUnixTimeMilliseconds(1796831265481).UtcDateTime;
    private readonly TempFolder tmp = new();
    private readonly QuotaService service = new();

    public void Dispose() => tmp.Dispose();

    private string CodexHome(string name, string? fixture, string day = @"2026\12\09")
    {
        var folder = Path.Combine(tmp.Path, "codex-" + name);
        var sessions = Directory.CreateDirectory(Path.Combine(folder, "sessions", day)).FullName;
        if (fixture is not null) File.Copy(Path.Combine(Fixtures, fixture), Path.Combine(sessions, $"rollout-{name}.jsonl"));
        return folder;
    }

    private QuotaProfile Claude(string name, string? fixture)
    {
        var folder = Directory.CreateDirectory(Path.Combine(tmp.Path, "claude-" + name)).FullName;
        if (fixture is not null) File.Copy(Path.Combine(Fixtures, fixture), Path.Combine(folder, "plan-usage-history.json"));
        return new QuotaProfile(name, UsageDirs: [folder]);
    }

    private ProfileQuota Codex(string home, DateTime? now = null) => service.Read("codex", new QuotaProfile("Default", CodexHome: home), now ?? CodexNow);

    private ProfileQuota ReadClaude(QuotaProfile? profile, DateTime? now = null) => service.Read("claude", profile, now ?? ClaudeNow);

    private static string Iso(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    [Fact]
    public void Reads_windows_the_last_token_count_wins_and_resets_at_becomes_iso()
    {
        var q = Codex(CodexHome("ok", "codex-rollout-ok.jsonl"), CodexNow.AddMinutes(1));
        Assert.Equal(("codex", "Default", "codex-rollout"), (q.Harness, q.ProfileId, q.Source));
        Assert.Equal(new QuotaWindow(25, Iso(1796842289)), q.FiveHour);
        Assert.Equal(new QuotaWindow(50, Iso(1796915585)), q.SevenDay);
        Assert.Equal("2026-12-09T15:20:00Z", q.CapturedAt);
        Assert.False(q.Stale);
    }

    [Theory]
    [InlineData("codex-rollout-swapped.jsonl")] // mapped by window_minutes, not by position
    [InlineData("codex-rollout-partial.jsonl")] // a half-written last line is skipped
    public void Swapped_windows_and_a_partial_line(string fixture)
    {
        var q = Codex(CodexHome("x", fixture));
        Assert.Equal(("codex-rollout", 25.0, 50.0), (q.Source, q.FiveHour!.UsedPercent, q.SevenDay!.UsedPercent));
    }

    [Fact]
    public void Null_limits_give_both_windows_null_with_a_note()
    {
        var q = Codex(CodexHome("nulllim", "codex-rollout-null-limits.jsonl"));
        Assert.Equal(("codex-rollout", "no rate limits (API key?)"), (q.Source, q.Note));
        Assert.Null(q.FiveHour);
        Assert.Null(q.SevenDay);
    }

    [Fact]
    public void No_rollout_or_no_home_gives_source_none()
    {
        Assert.Equal(("none", "no turn yet"), (Codex(CodexHome("empty", null)).Source, Codex(CodexHome("empty", null)).Note));
        Assert.Equal("none", Codex(Path.Combine(tmp.Path, "does-not-exist")).Source);
    }

    [Fact]
    public void Stale_after_the_reset_and_the_value_is_still_given()
    {
        var home = CodexHome("stale", "codex-rollout-ok.jsonl");
        Assert.False(Codex(home, DateTimeOffset.FromUnixTimeSeconds(1796842288).UtcDateTime).Stale);
        var q = Codex(home, DateTimeOffset.FromUnixTimeSeconds(1796842290).UtcDateTime);
        Assert.Equal((true, 25.0), (q.Stale, q.FiveHour!.UsedPercent));
    }

    [Fact]
    public void Find_newest_rollout_skips_a_day_with_only_zst_and_follows_a_newer_day()
    {
        var home = CodexHome("days", "codex-rollout-ok.jsonl", @"2026\12\08");
        tmp.Write(@"codex-days\sessions\2026\12\09\rollout-x.jsonl.zst", "z");
        Assert.Contains(@"\2026\12\08\", service.FindNewestRollout(home));
        var newer = tmp.Write(@"codex-days\sessions\2026\12\10\rollout-newer.jsonl", "");
        Assert.Equal(newer, service.FindNewestRollout(home));
        Assert.Null(service.FindNewestRollout(Path.Combine(tmp.Path, "nowhere")));
    }

    [Fact]
    public void An_appended_line_is_seen_and_a_big_rollout_is_read_from_its_end()
    {
        var home = CodexHome("grow", "codex-rollout-ok.jsonl");
        var file = service.FindNewestRollout(home)!;
        Assert.Equal(25, Codex(home).FiveHour!.UsedPercent);
        File.AppendAllText(file, """{"timestamp":"2026-12-09T15:30:00.000Z","type":"event_msg","payload":{"type":"token_count","rate_limits":{"primary":{"used_percent":31.0,"window_minutes":300,"resets_at":1796842289}}}}""" + "\n");
        Assert.Equal(31, Codex(home).FiveHour!.UsedPercent);

        var big = CodexHome("big", null);
        var filler = string.Concat(Enumerable.Repeat("""{"type":"response_item","text":" """.TrimEnd() + new string('x', 900) + "\"}\n", 500));
        tmp.Write(@"codex-big\sessions\2026\12\09\rollout-big.jsonl", filler + File.ReadAllText(Path.Combine(Fixtures, "codex-rollout-ok.jsonl")));
        Assert.Equal(25, Codex(big).FiveHour!.UsedPercent);
    }

    [Fact]
    public void Claude_newest_sample()
    {
        var q = ReadClaude(Claude("newest", "plan-usage-history.json"), ClaudeNow.AddMinutes(2));
        Assert.Equal(("claude-desktop-history", "claude", "newest"), (q.Source, q.Harness, q.ProfileId));
        Assert.Equal(new QuotaWindow(3, null), q.FiveHour);
        Assert.Equal(new QuotaWindow(69, null), q.SevenDay);
        Assert.Equal((false, ""), (q.Stale, q.Note));
    }

    [Fact]
    public void Missing_values_come_from_earlier_samples_or_stay_null()
    {
        var noSd = ReadClaude(Claude("nosd", "plan-usage-history-missing-sd.json"));
        Assert.Equal(3, noSd.FiveHour!.UsedPercent);
        Assert.Null(noSd.SevenDay);

        var noFh = ReadClaude(Claude("nofh", "plan-usage-history-missing-fh.json"));
        var hhmm = DateTimeOffset.FromUnixTimeMilliseconds(1796827665481).LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal((12.0, 67.0), (noFh.FiveHour!.UsedPercent, noFh.SevenDay!.UsedPercent));
        Assert.Contains($"5-hour value from {hhmm}", noFh.Note);

        var old = ReadClaude(Claude("fhold", "plan-usage-history-fh-too-old.json"));
        Assert.Null(old.FiveHour);
        Assert.Equal(67, old.SevenDay!.UsedPercent);
    }

    [Fact]
    public void Several_orgs_name_the_org_of_the_newest_sample()
    {
        var q = ReadClaude(Claude("orgs", "plan-usage-history-two-orgs.json"));
        Assert.Equal((8.0, 40.0), (q.FiveHour!.UsedPercent, q.SevenDay!.UsedPercent));
        Assert.Contains("9999bbbb-0000-4000-8000-000000000002", q.Note);
    }

    [Fact]
    public void No_file_bad_json_and_no_samples_never_throw()
    {
        var none = ReadClaude(Claude("nofile", null));
        Assert.Equal(("none", "Claude has not recorded usage yet"), (none.Source, none.Note));
        var bad = Claude("bad", null);
        tmp.Write(@"claude-bad\plan-usage-history.json", "{ not json");
        Assert.Equal(("none", "the usage history of Claude could not be read"), (ReadClaude(bad).Source, ReadClaude(bad).Note));
        var empty = Claude("empty", null);
        tmp.Write(@"claude-empty\plan-usage-history.json", """{"version":2,"samples":[]}""");
        Assert.Equal("none", ReadClaude(empty).Source);
        Assert.Equal("none", ReadClaude(null).Source);
        Assert.Equal("none", service.Read("codex", new QuotaProfile(), ClaudeNow).Source);
        Assert.Equal("not available", service.Read("nonsense", null, ClaudeNow).Note);
    }

    [Fact]
    public void Stale_after_15_minutes()
    {
        var profile = Claude("fresh", "plan-usage-history.json");
        Assert.False(ReadClaude(profile, ClaudeNow.AddMinutes(14)).Stale);
        Assert.True(ReadClaude(profile, ClaudeNow.AddMinutes(16)).Stale);
    }

    [Fact]
    public void Profile_path_fallback_and_the_msix_local_cache_copy()
    {
        var local = Path.Combine(tmp.Path, "local");
        var cache = Path.Combine(tmp.Path, @"pkg\LocalCache");
        var profile = Path.Combine(local, "ClaudeProfile-cache");
        Directory.CreateDirectory(profile);
        var copy = Directory.CreateDirectory(Path.Combine(cache, "Local", "ClaudeProfile-cache")).FullName;
        File.Copy(Path.Combine(Fixtures, "plan-usage-history.json"), Path.Combine(copy, "plan-usage-history.json"));

        var dirs = QuotaService.ClaudeUsageDirs(Path.Combine(tmp.Path, @"nowhere\claude-code-sessions"), profile, local, Path.Combine(cache, @"Roaming\Claude"));
        Assert.Equal([Path.Combine(tmp.Path, "nowhere"), profile, copy], dirs);
        Assert.Equal("claude-desktop-history", ReadClaude(new QuotaProfile("cache", UsageDirs: dirs)).Source);
    }

    [Fact]
    public void A_rewritten_history_is_read_again()
    {
        var live = Claude("live", "plan-usage-history.json");
        Assert.Equal(3, ReadClaude(live).FiveHour!.UsedPercent);
        tmp.Write(@"claude-live\plan-usage-history.json", """{"version":2,"samples":[{"t":1796831999000,"org":"o","u":{"fh":44,"sd":70}}]}""");
        Assert.Equal(44, ReadClaude(live).FiveHour!.UsedPercent);
    }

    [Fact]
    public void Warm_cache_is_under_20_ms()
    {
        var profile = Claude("warm", "plan-usage-history.json");
        var home = CodexHome("warm", "codex-rollout-ok.jsonl");
        ReadClaude(profile);
        Codex(home);
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++) { ReadClaude(profile); Codex(home); }
        Assert.True(clock.Elapsed.TotalMilliseconds / 40 < 20, $"{clock.Elapsed.TotalMilliseconds / 40} ms");
    }

    [Fact]
    public void Batch_keys_and_a_harness_that_cannot_be_listed_is_left_out()
    {
        var claude = Claude("Default", "plan-usage-history.json");
        var codex = new QuotaProfile("Default", CodexHome: CodexHome("b1", "codex-rollout-ok.jsonl"));
        var antigravity = new QuotaProfile("app");
        var given = service.ReadAll(new Dictionary<string, IReadOnlyList<QuotaProfile>> { ["Claude"] = [claude], ["codex"] = [codex], ["antigravity"] = [antigravity] }, ClaudeNow);
        Assert.Equal(["antigravity|app", "claude|Default", "codex|Default"], given.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(25, given["codex|Default"].FiveHour!.UsedPercent);

        var listed = service.ReadAll(new Dictionary<string, Func<IReadOnlyList<QuotaProfile>>>
        {
            ["claude"] = () => [claude],
            ["codex"] = () => throw new InvalidOperationException("profiles unreadable"),
        }, ClaudeNow);
        Assert.Equal(["claude|Default"], listed.Keys);
    }

    [Fact]
    public void The_same_under_vi_VN()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("vi-VN");
        try
        {
            var q = ReadClaude(Claude("vi", "plan-usage-history-missing-fh.json"));
            Assert.Equal("2026-12-09T", q.CapturedAt![..11]);
            Assert.Matches(new Regex(@"5-hour value from \d\d:\d\d"), q.Note);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void Golden_the_same_results_as_PowerShell()
    {
        var all = new Dictionary<string, ProfileQuota>();
        foreach (var name in new[] { "ok", "swapped", "partial", "null-limits" })
            all["codex-" + name] = service.Read("codex", new QuotaProfile(name, CodexHome: CodexHome(name, $"codex-rollout-{name}.jsonl")), CodexNow);
        foreach (var name in new[] { "", "-missing-fh", "-missing-sd", "-fh-too-old", "-two-orgs" })
            all["claude" + name] = ReadClaude(Claude("g" + name, $"plan-usage-history{name}.json") with { Id = "claude" + name });
        ParityAssert.Golden("Quota", "quota", all.ToDictionary(p => p.Key,
            p => p.Value with { Note = Regex.Replace(p.Value.Note, "value from [0-9: -]+", "value from <time>") }));
    }
}
