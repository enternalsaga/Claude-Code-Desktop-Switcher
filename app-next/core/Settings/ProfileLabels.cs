using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>The names the user gave profiles, in settings.json under Harnesses.&lt;harness&gt;.Labels.</summary>
internal static class ProfileLabels
{
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    public static Dictionary<string, string> Read(SettingsStore? settings, string harness)
    {
        var map = new Dictionary<string, string>(Same);
        if (Child(Child(settings?.Get("Harnesses") as JsonObject, harness), "Labels") is { } labels)
            foreach (var (id, label) in labels) map[id] = label?.ToString() ?? "";
        return map;
    }

    /// <summary>An empty label, or the id itself, removes it. The whole Harnesses bag is written back, so other keys survive.</summary>
    public static void Set(SettingsStore settings, string harness, string id, string label)
    {
        var labels = Read(settings, harness);
        if (string.IsNullOrWhiteSpace(label) || label == id) labels.Remove(id);
        else labels[id] = label;
        var bag = settings.Get("Harnesses") as JsonObject ?? [];
        if (Child(bag, harness) is not { } own) bag[harness] = own = [];
        var next = new JsonObject();
        foreach (var (key, value) in labels) next[key] = value;
        own[own.Select(p => p.Key).FirstOrDefault(k => Same.Equals(k, "Labels")) ?? "Labels"] = next;
        settings.Set("Harnesses", bag);
    }

    private static JsonObject? Child(JsonObject? parent, string name) =>
        parent?.FirstOrDefault(p => Same.Equals(p.Key, name)).Value as JsonObject;
}
