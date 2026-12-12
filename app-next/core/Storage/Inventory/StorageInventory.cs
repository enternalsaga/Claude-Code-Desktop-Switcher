using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>A profile's data folder, with a session root that lies outside it counted too.</summary>
public sealed record StorageProfileFolder(string Harness, string Id, string Name, string DataDir, string SessionRoot, long DataBytes,
    int DataFiles, bool IsDefault);

public sealed record StorageTotal(int Sessions, long Bytes);

public sealed record StorageInventoryResult(IReadOnlyList<StorageSession> Sessions, IReadOnlyList<StorageProfileFolder> Profiles,
    IReadOnlyDictionary<string, StorageTotal> ByHarness, long Bytes, int Files, int Reads, double Seconds, DateTimeOffset ScannedAt,
    bool Cancelled, IReadOnlyList<string> Warnings, IReadOnlyDictionary<string, IReadOnlyList<string>>? Earlier = null);

/// <summary>
/// Every session of Claude, Codex, Antigravity and Gemini CLI with its parts and sizes (Storage.Inventory.ps1). Read-only. A scan blocks:
/// the host runs it off the UI thread. A cancelled one returns what it has, with Cancelled set.
/// </summary>
public static partial class StorageInventory
{
    private const string GuidPattern = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    private sealed record Scan(ScanCache Cache, IProgress<CoreProgress>? Progress, List<string> Warnings, CancellationToken Ct)
    {
        private int done, total;

        /// <summary>By transcript id of a Claude chat: the earlier ids its records list.</summary>
        public Dictionary<string, IReadOnlyList<string>> Earlier { get; } = new(Same);

        public void Expect(string label, int more)
        {
            total += more;
            Progress?.Report(new CoreProgress(done, total, label));
        }

        public void Step(string label) => Progress?.Report(new CoreProgress(++done, total, label));
    }

    // one session while its parts are collected
    private sealed class Builder(string harness, string id, string? tag = null)
    {
        public readonly List<StoragePart> Parts = [];
        public readonly List<StorageProfile> Profiles = [];
        public string? RefTitle, AltTitle, Cwd;
        public string Source = "";
        public long RefAt = -1, Activity;
        public long? Created;
        public StorageFlags Flags = new();

        public void Profile(string profileId, string name)
        {
            if (!Profiles.Any(p => Same.Equals(p.Id, profileId))) Profiles.Add(new StorageProfile(profileId, name));
        }

        // a session with no activity time of its own is as recent as its newest file
        public void ActivityFromParts()
        {
            var newest = Parts.Select(p => p.MTimeTicks).DefaultIfEmpty(0).Max();
            if (Activity <= 0 && newest > 0) Activity = Milliseconds(newest);
        }

        public StorageSession Build() => new(Key(harness, id, tag), harness, id, RefTitle ?? AltTitle ?? id, Cwd,
            Activity > 0 ? Activity : null, Parts.Sum(p => p.Bytes), Parts, Profiles, Flags, Created, Source);
    }

    private static long Milliseconds(long ticks) => new DateTimeOffset(new DateTime(ticks, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    /// <summary>
    /// Codex and Antigravity keep a chat's id when it is moved to another profile, so a tag of the profile id keeps the keys
    /// apart without putting a profile name into them (keys are stored unencrypted in the Drive index).
    /// </summary>
    public static string ProfileTag(string profileId) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profileId.ToLowerInvariant())))[..8];

    /// <summary>harness:id[.tag]; a character a key may not hold becomes '_', the part after the colon is at most 128 long.</summary>
    public static string Key(string harness, string id, string? profileId = null)
    {
        var suffix = string.IsNullOrEmpty(profileId) ? "" : "." + ProfileTag(profileId);
        var safe = NotInKey().Replace(id, "_");
        if (safe.Length + suffix.Length > 128) safe = safe[..(128 - suffix.Length)];
        return $"{harness}:{safe}{suffix}";
    }

    [GeneratedRegex("[^A-Za-z0-9_.-]")]
    private static partial Regex NotInKey();

    public static StorageInventoryResult Get(StorageRoots roots, ScanCache? cache = null, IProgress<CoreProgress>? progress = null,
        CancellationToken ct = default, bool folderTotals = true)
    {
        var watch = Stopwatch.StartNew();
        var scan = new Scan(cache ?? new ScanCache(), progress, [], ct);
        scan.Cache.StartScan();
        List<StorageSession> sessions = [.. Claude(roots, scan, ProfileRefs(roots.ClaudeProfiles, scan)), .. CockpitClaude(roots.ClaudeProfiles, scan),
            .. Codex(roots.CodexHomes, scan), .. Antigravity(roots.AgyDirs, scan), .. Gemini(roots.GeminiTmp, scan)];

        var folders = new List<StorageProfileFolder>();
        void Folder(string harness, string id, string name, string data, string sessionRoot, bool isDefault)
        {
            if (ct.IsCancellationRequested) return;
            var size = DirMeasure.Measure(data, ct);
            var (bytes, files) = (size.Bytes, size.Files);
            // the Default profile of the Store app keeps its chat files outside its data folder
            if (sessionRoot.Length > 0 && !Under(sessionRoot, data))
            {
                var outside = DirMeasure.Measure(sessionRoot, ct);
                (bytes, files) = (bytes + outside.Bytes, files + outside.Files);
            }
            folders.Add(new StorageProfileFolder(harness, id, name, data, sessionRoot, bytes, files, isDefault));
        }
        if (folderTotals) // walks every profile folder whole: left out by a caller that shows no per-profile size (UI-50D)
        {
            scan.Expect("folders", 0);
            foreach (var p in roots.ClaudeProfiles) Folder("claude", p.Id, p.Name, p.DataDir, p.SessionRoot, p.IsDefault);
            foreach (var p in roots.CodexHomes) Folder("codex", p.Id, p.Name, p.Home, "", Same.Equals(p.Id, "Default"));
            foreach (var p in roots.AgyDirs) Folder("antigravity", p.Id, p.Name, p.Home, "", false);
        }

        var cancelled = ct.IsCancellationRequested;
        if (!cancelled) scan.Cache.RemoveUnseen();
        var byHarness = new[] { "claude", "codex", "antigravity", "gemini" }.ToDictionary(h => h,
            h => new StorageTotal(sessions.Count(s => s.Harness == h), sessions.Where(s => s.Harness == h).Sum(s => s.Bytes)));
        return new StorageInventoryResult(sessions, folders, byHarness, sessions.Sum(s => s.Bytes),
            sessions.Sum(s => s.Parts.Sum(p => p.Files)), scan.Cache.Reads, Math.Round(watch.Elapsed.TotalSeconds, 2),
            DateTimeOffset.Now, cancelled, scan.Warnings, scan.Earlier);
    }

    /// <summary>Is the path that folder or below it (whole folder names, case ignored)?</summary>
    internal static bool Under(string? path, string? folder)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder)) return false;
        var (p, f) = (path.TrimEnd('\\'), folder.TrimEnd('\\'));
        return Same.Equals(p, f) || p.StartsWith(f + '\\', StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The roots from the profile lists. <paramref name="agyDirs"/> are Antigravity's data folders. A Cockpit instance of
    /// Claude is a profile whose chats lie in its projects folder; one of Codex is a Codex home.
    /// </summary>
    public static StorageRoots Roots(string claudeHome, IEnumerable<ChatProfile> claude, IEnumerable<CodexProfile> codex,
        IReadOnlyList<StorageHome> agyDirs, IReadOnlyList<CockpitInstance>? cockpit = null, string geminiTmp = "") => new(
        Path.Combine(claudeHome, "projects"),
        [.. claude.Select(p => new StorageClaudeRoot(p.Id, p.Name, p.SessionRoot, Same.Equals(p.Id, "Default"), p.Path)),
         .. (cockpit ?? []).Where(i => i.Harness == "claude")
             .Select(i => new StorageClaudeRoot(i.Id, i.Name, Path.Combine(i.Dir, "projects"), false, i.Dir))],
        [.. codex.Select(p => new StorageHome(p.Id, p.Name, p.CodexHome)),
         .. (cockpit ?? []).Where(i => i.Harness == "codex").Select(i => new StorageHome(i.Id, i.Name, i.Dir))],
        agyDirs) { GeminiTmp = geminiTmp };
}
