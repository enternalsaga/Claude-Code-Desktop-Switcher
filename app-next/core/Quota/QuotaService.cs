using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace Switcher.Core;

/// <summary>
/// The 5-hour and weekly quota of a profile, read from files on this machine (Harness.Quota.ps1): Claude Desktop's usage
/// history, the newest Codex rollout, the last answer of agy that <see cref="AgyUsage"/> kept. Read only, no network, never throws.
/// Parsed files are remembered per instance while their size and write time stay the same, so keep one instance: a warm call
/// costs a few milliseconds and is safe on the UI thread. Listing profiles (<see cref="ReadAll(IReadOnlyDictionary{string, Func{IReadOnlyList{QuotaProfile}}}, DateTime)"/>)
/// is for the background only.
/// </summary>
public sealed partial class QuotaService
{
    private static readonly TimeSpan ClaudeStale = TimeSpan.FromMinutes(15);
    private readonly ConcurrentDictionary<string, (string Signature, object? Value)> files = new(StringComparer.OrdinalIgnoreCase);

    public ProfileQuota Read(string harness, QuotaProfile? profile, DateTime nowUtc)
    {
        var id = !string.IsNullOrEmpty(profile?.Id) ? profile.Id : profile?.Name ?? "";
        try
        {
            return harness.ToLowerInvariant() switch
            {
                "codex" => ReadCodex(profile, id, nowUtc),
                "claude" => ReadClaude(profile, id, nowUtc),
                "antigravity" => ReadAntigravity(profile, id, nowUtc),
                _ => None(harness, id, "not available"),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return None(harness, id, "the quota could not be read"); // as Get-ProfileQuota: a quota never breaks the profile list
        }
    }

    /// <summary>Every given profile, keyed "harness|profileId". Nothing is listed.</summary>
    public Dictionary<string, ProfileQuota> ReadAll(IReadOnlyDictionary<string, IReadOnlyList<QuotaProfile>> profiles, DateTime nowUtc)
    {
        var all = new Dictionary<string, ProfileQuota>(StringComparer.OrdinalIgnoreCase);
        foreach (var (harness, list) in profiles)
            foreach (var profile in list)
            {
                var quota = Read(harness.ToLowerInvariant(), profile, nowUtc);
                all[$"{harness.ToLowerInvariant()}|{quota.ProfileId}"] = quota;
            }
        return all;
    }

    /// <summary>Lists each harness itself (slow: it can ask Windows for processes). A harness that cannot be listed is left out.</summary>
    public Dictionary<string, ProfileQuota> ReadAll(IReadOnlyDictionary<string, Func<IReadOnlyList<QuotaProfile>>> harnesses, DateTime nowUtc)
    {
        var listed = new Dictionary<string, IReadOnlyList<QuotaProfile>>();
        foreach (var (harness, list) in harnesses)
        {
            try { listed[harness] = list(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        return ReadAll(listed, nowUtc);
    }

    private static ProfileQuota None(string harness, string id, string note) => new(harness, id, "none", null, null, null, false, note);

    private static string? Iso(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static DateTime Utc(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture).UtcDateTime;

    // a failed read is not remembered, so the next call tries again
    private T? Cached<T>(string path, Func<string, T?> read) where T : class
    {
        var info = new FileInfo(path);
        var signature = $"{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        if (files.TryGetValue(path, out var hit) && hit.Signature == signature) return (T?)hit.Value;
        var value = read(path);
        files[path] = (signature, value);
        return value;
    }

    // shared with whoever writes the file; with a limit, only the end of it
    private static string ReadText(string path, int tail = int.MaxValue)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[(int)Math.Min(tail, stream.Length)];
        stream.Seek(-bytes.Length, SeekOrigin.End);
        var got = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        var text = Encoding.UTF8.GetString(bytes, 0, got);
        return text.StartsWith('﻿') ? text[1..] : text;
    }
}
