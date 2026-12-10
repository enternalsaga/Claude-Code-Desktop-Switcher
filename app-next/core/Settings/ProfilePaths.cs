namespace Switcher.Core;

/// <summary>
/// Where a Claude profile's data lives (Get-ProfilePath, Get-CodeSessionRoot, Get-CodeSessionStore). <paramref name="msix"/> is the
/// Store build, whose Default data is under its package; the caller learns both from the install detection.
/// </summary>
public sealed class ProfilePaths(string localAppData, string defaultProfilePath, bool msix)
{
    public const string DefaultName = "Default";
    public const string ProfileDirPrefix = "ClaudeProfile-";
    private const string Sessions = "claude-code-sessions";

    public string LocalAppData { get; } = localAppData;
    public string DefaultProfilePath { get; } = defaultProfilePath;
    public string ProfileRoot => Path.Combine(LocalAppData, "ClaudeProfiles");

    public static bool IsJunction(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Directly under LocalAppData (Cowork's VM needs that); the old place while the profile has not been moved yet.</summary>
    public string ProfilePath(string id)
    {
        if (id.Equals(DefaultName, StringComparison.OrdinalIgnoreCase)) return DefaultProfilePath;
        var path = Path.Combine(LocalAppData, ProfileDirPrefix + id);
        var legacy = Path.Combine(ProfileRoot, id);
        var exists = Directory.Exists(legacy) || File.Exists(legacy);
        return exists && !IsJunction(legacy) && !File.Exists(Path.Combine(path, "config.json")) ? legacy : path;
    }

    /// <summary>
    /// The claude-code-sessions folder: newer Store builds keep Default's in Claude-Data\claude_&lt;id&gt;, and Store apps redirect
    /// writes under LocalAppData into their package's LocalCache.
    /// </summary>
    public string CodeSessionRoot(string profilePath, bool isDefault)
    {
        if (msix)
        {
            // <package>\LocalCache\Roaming\Claude
            var cache = Path.GetDirectoryName(Path.GetDirectoryName(DefaultProfilePath))!;
            if (isDefault)
            {
                var modern = Path.Combine(LocalAppData, "Claude-Data", Path.GetFileName(Path.GetDirectoryName(cache))!, Sessions);
                if (Directory.Exists(modern)) return modern;
            }
            var prefix = LocalAppData.TrimEnd('\\') + "\\";
            if (profilePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var redirected = Path.Combine(cache, "Local", profilePath[prefix.Length..], Sessions);
                if (Directory.Exists(redirected)) return redirected;
            }
        }
        return Path.Combine(profilePath, Sessions);
    }

    /// <summary>The account\organisation folder written to last (whoever is signed in now), or null.</summary>
    public string? CodeSessionStore(string profilePath, bool isDefault)
    {
        var root = new DirectoryInfo(CodeSessionRoot(profilePath, isDefault));
        if (!root.Exists) return null;
        return root.GetDirectories().SelectMany(a => a.GetDirectories()).OrderByDescending(d => d.LastWriteTimeUtc).FirstOrDefault()?.FullName;
    }
}
