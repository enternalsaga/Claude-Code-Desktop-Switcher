using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// The per-account extras of settings.json and the command line of one launch (Invoke-WithProfileEnv, Get-ProfileArgs,
/// Get-LaunchArgLine). Nothing here touches this process's environment: the variables go to the one process started.
/// </summary>
public static class LaunchArgs
{
    /// <summary>
    /// ProfileEnv.&lt;id&gt;: the variables for this account's Claude. A name that is not a variable name is skipped. An empty value
    /// means the variable is removed.
    /// </summary>
    public static Dictionary<string, string> Environment(SettingsStore settings, string id)
    {
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (PerProfile(settings, "ProfileEnv", id) is JsonObject set)
            foreach (var (name, value) in set)
                if (Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$")) vars.TryAdd(name, value?.ToString() ?? "");
        return vars;
    }

    /// <summary>ProfileArgs.&lt;id&gt;: a string as typed, or an array whose items are quoted when they need it.</summary>
    public static string Extra(SettingsStore settings, string id)
    {
        var raw = PerProfile(settings, "ProfileArgs", id);
        if (raw is null) return "";
        var items = raw is JsonArray array ? array.Select(i => Quote(i?.ToString() ?? "")) : [raw.ToString()];
        return Regex.Replace(string.Join(' ', items), "[\r\n]+", " ").Trim();
    }

    /// <summary>The account's folder, its extra flags, then the link.</summary>
    public static string Line(SettingsStore settings, string id, string? path = null, string? link = null)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(path)) parts.Add($"--user-data-dir=\"{path}\"");
        if (Extra(settings, id) is { Length: > 0 } extra) parts.Add(extra);
        if (!string.IsNullOrEmpty(link)) parts.Add($"\"{link}\"");
        return string.Join(' ', parts);
    }

    // Windows' quoting rules: backslashes are doubled where a quote follows them, the closing one included
    private static string Quote(string value) => Regex.IsMatch(value, "[\\s\"]")
        ? "\"" + Regex.Replace(Regex.Replace(value, "(\\\\*)\"", "$1$1\\\""), "(\\\\+)$", "$1$1") + "\""
        : value;

    private static JsonNode? PerProfile(SettingsStore settings, string name, string id) =>
        settings.Get(name) is JsonObject all ? all.FirstOrDefault(p => p.Key.Equals(id, StringComparison.OrdinalIgnoreCase)).Value : null;
}
