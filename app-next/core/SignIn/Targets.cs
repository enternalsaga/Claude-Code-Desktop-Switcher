using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>A profile as the router sees it: Pid when its app is open, SignedIn null when not known.</summary>
public sealed record RouteProfile(string Id, string Name, bool IsDefault, string Path, int? Pid = null, bool? SignedIn = null);

public sealed record RouteTarget(RouteProfile Target, string Reason);

/// <summary>Which account a link belongs to; null leaves it to Default.</summary>
public static class SignInTargets
{
    public static RouteTarget? ForSignIn(IReadOnlyList<RouteProfile> profiles, string? pendingId, int frontmostPid)
    {
        if (!string.IsNullOrEmpty(pendingId) &&
            profiles.FirstOrDefault(p => !p.IsDefault && p.Id.Equals(pendingId, StringComparison.OrdinalIgnoreCase)) is { } pending)
            return new(pending, "launched while signed out");
        var open = profiles.Where(p => p.Pid is > 0 && !p.IsDefault).ToList();
        var signedOut = open.Where(p => p.SignedIn == false).ToList();
        if (signedOut.Count == 1) return new(signedOut[0], "the only open account that is signed out");
        if (frontmostPid != 0 && open.FirstOrDefault(p => p.Pid == frontmostPid) is { } front) return new(front, "its window was used most recently");
        return null;
    }

    /// <summary>A link that is not a sign-in goes to the open extra account whose window was used most recently.</summary>
    public static RouteProfile? ForOtherLink(IReadOnlyList<RouteProfile> profiles, int frontmostPid) =>
        frontmostPid == 0 ? null : profiles.FirstOrDefault(p => p.Pid == frontmostPid && !p.IsDefault);

    /// <summary>
    /// True or false, null when there is no readable config.json. Signing out flips windowSizeWasSignedIn and shrinks
    /// oauth:tokenCacheV2 to a placeholder; only the key and the value's length are looked at, never the token.
    /// </summary>
    public static bool? IsSignedIn(string profileDataPath)
    {
        try
        {
            var config = System.IO.Path.Combine(profileDataPath, "config.json");
            if (!File.Exists(config)) return null;
            if (JsonNode.Parse(File.ReadAllText(config)) is not JsonObject json) return false;
            JsonNode? Value(string name, out bool found)
            {
                var hit = json.FirstOrDefault(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
                found = hit.Key is not null;
                return hit.Value;
            }
            var flag = Value("windowSizeWasSignedIn", out var hasFlag);
            if (hasFlag) return Truthy(flag);
            var token = Value("oauth:tokenCacheV2", out var hasToken);
            return hasToken && (token?.ToString().Length ?? 0) > 100;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    // as PowerShell casts to [bool]
    private static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<string>(out var s) => s.Length > 0,
        JsonValue v => Convert.ToDouble(v.GetValue<object>().ToString(), CultureInfo.InvariantCulture) != 0,
        _ => true,
    };

    /// <summary>
    /// Where Claude really writes this profile's files: on the Store build the package's LocalCache, once a config.json is there.
    /// </summary>
    public static string DataPath(ProfilePaths paths, RouteProfile profile) =>
        !profile.IsDefault && paths.Redirected(profile.Path) is { } redirected && File.Exists(System.IO.Path.Combine(redirected, "config.json"))
            ? redirected
            : profile.Path;
}
