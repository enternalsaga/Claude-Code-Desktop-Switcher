namespace Switcher.Core;

/// <summary>One window of a quota. <paramref name="ResetsAt"/> is ISO-8601 UTC, null when nothing records it.</summary>
public sealed record QuotaWindow(double UsedPercent, string? ResetsAt);

/// <summary>New-ProfileQuotaResult of Harness.Quota.ps1; the field order is part of the contract.</summary>
public sealed record ProfileQuota(
    string Harness, string ProfileId, string Source, string? CapturedAt, QuotaWindow? FiveHour, QuotaWindow? SevenDay, bool Stale, string Note);

/// <summary>
/// What the readers need of a profile. <paramref name="UsageDirs"/> are the folders that may hold a Claude profile's usage
/// history, best first (<see cref="QuotaService.ClaudeUsageDirs"/>); <paramref name="CodexHome"/> is a Codex profile's home;
/// <paramref name="CacheFile"/> is where an Antigravity account's last reading is kept.
/// </summary>
public sealed record QuotaProfile(string? Id = null, string? Name = null, IReadOnlyList<string>? UsageDirs = null, string? CodexHome = null,
    string? CacheFile = null);
