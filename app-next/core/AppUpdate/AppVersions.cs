using System.Globalization;
using System.Text.Json.Nodes;

namespace Switcher.Core;

public sealed record ClaudeVersion(string? Kind, string? Version, string? Exe);

public sealed record AntigravityVersion(string Id, string? Version);

/// <summary>The versions of the apps at one start (Get-HarnessAppVersions). An app that is not found has no version.</summary>
public sealed record AppVersionSnapshot(ClaudeVersion Claude, string? Codex, IReadOnlyList<AntigravityVersion> Antigravity)
{
    /// <summary>The shape settings.json keeps under AppVersions, shared with the PowerShell app.</summary>
    public JsonObject ToJson() => new()
    {
        ["claude"] = new JsonObject { ["Kind"] = Claude.Kind, ["Version"] = Claude.Version, ["Exe"] = Claude.Exe },
        ["codex"] = new JsonObject { ["Version"] = Codex },
        ["antigravity"] = new JsonArray(Antigravity.Select(a => (JsonNode)new JsonObject { ["Id"] = a.Id, ["Version"] = a.Version }).ToArray()),
    };
}

/// <summary>App is claude, codex or antigravity:&lt;id&gt;. From is null for a new app, To for one that is gone.</summary>
public sealed record AppChange(string App, string? From, string? To);

/// <summary>Notices that an app was updated between two starts (src\Harness.AppUpdate.ps1).</summary>
public static class AppVersions
{
    public const string SettingName = "AppVersions";

    /// <summary>No old snapshot (the first start) gives no change.</summary>
    public static List<AppChange> Compare(JsonNode? old, AppVersionSnapshot current)
    {
        if (old is null) return [];
        var before = Map(old);
        var after = Map(current.ToJson());
        var changes = new List<AppChange>();
        foreach (var app in before.Keys.Union(after.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            var from = before.GetValueOrDefault(app);
            var to = after.GetValueOrDefault(app);
            if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) changes.Add(new AppChange(app, from, to));
        }
        return changes;
    }

    /// <summary>
    /// The one start-up call: compares with the saved snapshot, logs a line per change, saves the new one. When Claude changed,
    /// <paramref name="claudeUpdated"/> gets the old version, so the running profiles can be remembered. Never throws.
    /// </summary>
    public static IReadOnlyList<AppChange> Update(SettingsStore settings, AppVersionSnapshot current, Action<string>? log = null,
        Action<string>? claudeUpdated = null)
    {
        List<AppChange> changes = [];
        try
        {
            changes = Compare(settings.Get(SettingName), current);
            foreach (var c in changes)
                Try(() => log?.Invoke($"App updated since the last start: {c.App} {c.From ?? "(none)"} -> {c.To ?? "(removed)"}"));
            var claude = changes.FirstOrDefault(c => c.App == "claude" && c.From is not null);
            if (claude is not null) Try(() => claudeUpdated?.Invoke(claude.From!));
            Try(() => settings.Set(SettingName, current.ToJson()));
        }
        catch (Exception) { } // a start-up must not fail over this
        return changes;
    }

    private static void Try(Action action)
    {
        try { action(); }
        catch (Exception) { }
    }

    private static Dictionary<string, string> Map(JsonNode snapshot)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in new[] { "claude", "codex" })
            if (Text(Member(Member(snapshot, app), "Version")) is { } version) map[app] = version;
        var antigravity = Member(snapshot, "antigravity");
        foreach (var item in antigravity is JsonArray list ? list.ToArray() : [antigravity])
            if (Text(Member(item, "Version")) is { } version) map[$"antigravity:{Text(Member(item, "Id"))}"] = version;
        return map;
    }

    private static JsonNode? Member(JsonNode? node, string name) =>
        node is JsonObject o ? o.FirstOrDefault(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value : null;

    private static string? Text(JsonNode? node) => node is JsonValue v && Convert.ToString(v.GetValue<object>(), CultureInfo.InvariantCulture) is { Length: > 0 } s ? s : null;
}
