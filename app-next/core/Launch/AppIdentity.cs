namespace Switcher.Core;

/// <summary>
/// The switcher's own taskbar identity (Get-AppAumid, Get-AppIconFile). Apxn Companion starts it with APXN_APP_ID and
/// APXN_APP_ICON; the host sets the window from these.
/// </summary>
public static class AppIdentity
{
    /// <summary>Apxn.&lt;id&gt; for an app Apxn started, ClaudeProfileSwitcher otherwise. Letters, digits and dots only.</summary>
    public static string Aumid(string? appId)
    {
        var clean = new string([.. (appId ?? "").Where(char.IsAsciiLetterOrDigit).Take(100)]);
        return clean.Length == 0 ? "ClaudeProfileSwitcher" : "Apxn." + clean;
    }

    /// <summary>The icon file to use: it must exist and be an .ico or a .png. Null otherwise.</summary>
    public static string? IconFile(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        var extension = Path.GetExtension(path);
        return extension.Equals(".ico", StringComparison.OrdinalIgnoreCase) || extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFullPath(path) : null;
    }
}
