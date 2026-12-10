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
    public bool IsMsix => msix;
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
    /// Where a Store app's writes under LocalAppData really land (its package's LocalCache); null for another build or a path
    /// outside LocalAppData.
    /// </summary>
    public string? Redirected(string profilePath)
    {
        var prefix = LocalAppData.TrimEnd('\\') + "\\";
        if (!msix || !profilePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        return Path.Combine(PackageCache, "Local", profilePath[prefix.Length..]);
    }

    // <package>\LocalCache, from <package>\LocalCache\Roaming\Claude
    private string PackageCache => Path.GetDirectoryName(Path.GetDirectoryName(DefaultProfilePath))!;

    /// <summary>
    /// The claude-code-sessions folder: newer Store builds keep Default's in Claude-Data\claude_&lt;id&gt;, and Store apps redirect
    /// writes under LocalAppData into their package's LocalCache.
    /// </summary>
    public string CodeSessionRoot(string profilePath, bool isDefault)
    {
        if (msix && isDefault)
        {
            var modern = Path.Combine(LocalAppData, "Claude-Data", Path.GetFileName(Path.GetDirectoryName(PackageCache))!, Sessions);
            if (Directory.Exists(modern)) return modern;
        }
        if (Redirected(profilePath) is { } cached && Directory.Exists(Path.Combine(cached, Sessions))) return Path.Combine(cached, Sessions);
        return Path.Combine(profilePath, Sessions);
    }

    /// <summary>The account\organisation folder written to last (whoever is signed in now), or null.</summary>
    public string? CodeSessionStore(string profilePath, bool isDefault)
    {
        var root = new DirectoryInfo(CodeSessionRoot(profilePath, isDefault));
        if (!root.Exists) return null;
        // a junction whose target is gone still looks like a folder, and could be the newest one
        return SafeScan.SubFolders(root).SelectMany(SafeScan.SubFolders).Where(d => d.LinkTarget is not { } target || Directory.Exists(target))
            .OrderByDescending(d => d.LastWriteTimeUtc).FirstOrDefault()?.FullName;
    }
}
