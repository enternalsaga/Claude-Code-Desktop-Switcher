using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>update-reopen.json. SavedAt is UTC seconds since 1970; Reopened holds "profile|version" pairs.</summary>
public sealed record ReopenState(long SavedAt, string Version, IReadOnlyList<string> Profiles, IReadOnlyList<string> Reopened);

/// <summary>From is the version Claude was running, when the marker says it.</summary>
public sealed record ReopenMarker(string? From);

/// <summary>
/// Reopens the switcher's profiles after Claude updates itself: its own relaunch brings only the Default profile back. Before it
/// quits, Claude writes updaterReopenTask { name, from } into the profile's config.json and removes it at that profile's next
/// start. The file is shared with the PowerShell app. One instance per switcher home.
/// </summary>
public sealed class UpdateReopen(string switcherHome, string? defaultProfilePath)
{
    private static readonly TimeSpan Throttle = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(30);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private DateTime? _lastTick;

    public string FilePath { get; } = Path.Combine(switcherHome, "update-reopen.json");

    /// <summary>Null when config.json has no updaterReopenTask key. Reads the file only.</summary>
    public static ReopenMarker? Marker(string profilePath)
    {
        try
        {
            var config = Path.Combine(profilePath, "config.json");
            if (!File.Exists(config)) return null;
            var raw = Encoding.UTF8.GetString(ChatReader.ReadShared(config));
            if (!raw.Contains("\"updaterReopenTask\"", StringComparison.Ordinal)) return null;
            string? from = null;
            try
            {
                var task = Member(JsonNode.Parse(raw.TrimStart('﻿')), "updaterReopenTask");
                if (Member(task, "from") is JsonValue v) from = Convert.ToString(v.GetValue<object>(), CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException) { }
            return new ReopenMarker(string.IsNullOrEmpty(from) ? null : from);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>What the file holds; empty when it is missing or damaged.</summary>
    public ReopenState Read()
    {
        try
        {
            if (!File.Exists(FilePath)) return new(0, "", [], []);
            var doc = JsonNode.Parse(File.ReadAllText(FilePath));
            var savedAt = Member(doc, "savedAt") is JsonValue at && at.TryGetValue<long>(out var seconds) ? seconds : 0;
            var version = Member(doc, "claudeVersion") is JsonValue ver && ver.TryGetValue<string>(out var text) ? text : "";
            return new(savedAt, version, Texts(Member(doc, "profiles")), Texts(Member(doc, "reopened")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return new(0, "", [], []);
        }
    }

    /// <summary>
    /// Adds profiles (the marked or the running ones) to the file; the Default one is left out, Windows reopens it. A second save
    /// for the same version only adds, so the moment the apps quit does not empty the list; another version starts a new list.
    /// Never throws.
    /// </summary>
    public void Save(IEnumerable<string> profilePaths, string claudeVersion, DateTime now)
    {
        try
        {
            var standard = defaultProfilePath?.TrimEnd('\\');
            var state = Read();
            var list = Paths.Equals(state.Version, claudeVersion) ? state.Profiles.ToList() : [];
            foreach (var path in profilePaths)
            {
                var key = path.TrimEnd('\\');
                if (key.Length == 0 || Paths.Equals(key, standard) || list.Contains(key, Paths) ||
                    state.Reopened.Contains($"{key}|{claudeVersion}", Paths)) continue;
                list.Add(key);
            }
            if (list.Count == 0 && state.Reopened.Count == 0) return;
            Write(new(Seconds(now), claudeVersion, list, state.Reopened));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The saved profiles once Claude's version differs and the file is under 30 minutes old. An older file loses its profiles and
    /// stays only for its reopened pairs.
    /// </summary>
    public List<string> ToReopen(DateTime now, string? currentVersion)
    {
        try
        {
            var state = Read();
            if (state.Profiles.Count == 0) return [];
            var age = Seconds(now) - state.SavedAt;
            if (age < 0 || age >= Fresh.TotalSeconds)
            {
                Write(state with { Profiles = [] });
                return [];
            }
            if (string.IsNullOrEmpty(currentVersion) || Paths.Equals(state.Version, currentVersion)) return [];
            return state.Profiles.Where(p => !state.Reopened.Contains($"{p}|{state.Version}", Paths)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Starts each saved profile once, leaving out the running ones, and records it as reopened. <paramref name="running"/> (the
    /// folders of the running profiles) is asked only when there is something to reopen. Returns the folders started.
    /// </summary>
    public async Task<List<string>> ReopenAsync(DateTime now, string? currentVersion, Func<IEnumerable<string>> running, IAppControl app,
        CancellationToken ct = default)
    {
        var todo = ToReopen(now, currentVersion);
        if (todo.Count == 0) return [];
        HashSet<string> open;
        try { open = new(running().Select(p => p.TrimEnd('\\')), Paths); }
        catch (Exception) { open = new(Paths); }
        var state = Read();
        // recorded before the launches: whatever happens next, the same profile and version is not tried again
        Write(state with { Profiles = [], Reopened = [.. state.Reopened, .. todo.Select(p => $"{p}|{state.Version}").Distinct(Paths)] });
        var started = new List<string>();
        foreach (var path in todo)
        {
            if (open.Contains(path.TrimEnd('\\'))) continue;
            try
            {
                await app.LaunchAsync(path, ct).ConfigureAwait(false);
                started.Add(path);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        return started;
    }

    /// <summary>
    /// One step of the host's timer. An idle tick reads files only, at most once in 30 seconds; <paramref name="currentVersion"/>
    /// and <paramref name="running"/> are asked only when something is marked or saved. <paramref name="profilePaths"/> are the
    /// profiles other than Default. Never throws, except on cancel.
    /// </summary>
    public async Task<List<string>> TickAsync(DateTime now, IEnumerable<string> profilePaths, Func<string?> currentVersion,
        Func<IEnumerable<string>> running, IAppControl app, bool throttle = true, CancellationToken ct = default)
    {
        try
        {
            if (throttle && _lastTick is DateTime last && now - last < Throttle) return [];
            _lastTick = now;
            var marked = new Dictionary<string, string?>(Paths);
            foreach (var path in profilePaths)
                if (Marker(path) is { } marker) marked[path.TrimEnd('\\')] = marker.From;
            if (marked.Count == 0 && !File.Exists(FilePath)) return [];

            var current = currentVersion();
            // a pair whose marker is gone was started fine: forget it
            var state = Read();
            var keep = state.Reopened.Where(pair => marked.ContainsKey(pair.Split('|')[0])).ToList();
            if (keep.Count != state.Reopened.Count) Write(state with { Reopened = keep });
            foreach (var (path, from) in marked) Save([path], from ?? current ?? "", now);
            return await ReopenAsync(now, current, running, app, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return []; }
    }

    private static long Seconds(DateTime when) => new DateTimeOffset(when.ToUniversalTime(), TimeSpan.Zero).ToUnixTimeSeconds();

    // a file with nothing in it is removed; otherwise a temp file is swapped in
    private void Write(ReopenState state)
    {
        var profiles = state.Profiles.Where(p => p.Length > 0).ToList();
        var reopened = state.Reopened.Where(p => p.Length > 0).ToList();
        if (profiles.Count == 0 && reopened.Count == 0)
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
            return;
        }
        var json = new JsonObject
        {
            ["savedAt"] = state.SavedAt,
            ["claudeVersion"] = state.Version,
            ["profiles"] = Array(profiles),
            ["reopened"] = Array(reopened),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, json.ToJsonString(Indented), new UTF8Encoding(false));
        File.Move(temp, FilePath, overwrite: true);

        static JsonArray Array(List<string> items) => new(items.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());
    }

    private static JsonNode? Member(JsonNode? node, string name) =>
        node is JsonObject o ? o.FirstOrDefault(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value : null;

    private static List<string> Texts(JsonNode? node) =>
        (node is JsonArray list ? list.ToArray() : [node]).Select(n => n?.ToString() ?? "").Where(s => s.Length > 0).ToList();
}
