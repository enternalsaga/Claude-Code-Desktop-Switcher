using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>What a claude:// link is. The link arrives from the browser through the shell, so it is untrusted.</summary>
public static class Links
{
    /// <summary>
    /// claude:// followed only by characters RFC 3986 permits, at most 2048 long. It ends up on a command line, so no quote,
    /// backslash, space or control character passes. Anchored with \z: $ also matches before a trailing newline.
    /// </summary>
    public static bool IsSafe(string? link) =>
        !string.IsNullOrEmpty(link) && link.Length <= 2048 &&
        Regex.IsMatch(link, @"^claude://[A-Za-z0-9._~:/?#\[\]@!$&'()*+,;=%-]*\z", RegexOptions.CultureInvariant);

    /// <summary>claude://login/... on older builds, claude://claude.ai/sso-callback on current ones.</summary>
    public static bool IsSignIn(string? link) =>
        link is not null && Regex.IsMatch(link, @"^claude://(login/|claude\.ai/sso-callback(?:[/?#]|\z))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>What the log may say: host and first path segment, never the query, fragment or later parts (they can carry a code).</summary>
    public static string Shape(string link)
    {
        var rest = Regex.Replace(link, "^claude://", "", RegexOptions.IgnoreCase);
        rest = Regex.Replace(rest, @"[?#].*\z", "");
        var shape = "claude://" + string.Join('/', rest.Split('/').Take(2));
        return shape.Length > 60 ? shape[..60] : shape;
    }

    /// <summary>With -HandleLink nothing else may be bound: a quote in a crafted link would split it into more arguments.</summary>
    public static bool IsHandleLinkAlone(IReadOnlyCollection<string> boundParameters) =>
        !boundParameters.Contains("HandleLink", StringComparer.OrdinalIgnoreCase) || boundParameters.Count == 1;
}
