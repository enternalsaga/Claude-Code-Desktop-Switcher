using System.Text.RegularExpressions;

namespace Switcher.Core;

public sealed record SecretScanResult(string Text, int Count);

/// <summary>The secret patterns of src\Harness.Core.ps1 (Invoke-SecretScan), in their order.</summary>
public static class SecretScan
{
    private const string Mark = "[REDACTED]";

    // whole blocks and specific tokens first, KEY=value lines last
    private static readonly (Regex Pattern, string Replacement)[] Patterns =
    [
        P(@"(?s)-----BEGIN [A-Z ]*PRIVATE KEY-----.*?-----END [A-Z ]*PRIVATE KEY-----", Mark),
        P(@"-----BEGIN [A-Z ]*PRIVATE KEY-----", Mark),
        P(@"sk-[A-Za-z0-9_\-]{20,}", Mark),
        P(@"gh[po]_[A-Za-z0-9]{20,}", Mark),
        P(@"github_pat_[A-Za-z0-9_]{20,}", Mark),
        P(@"AKIA[0-9A-Z]{16}", Mark),
        P(@"xox[abp]-[A-Za-z0-9\-]{10,}", Mark),
        P(@"AIza[0-9A-Za-z_\-]{35}", Mark),
        P(@"Bearer\s+[A-Za-z0-9._~+/=\-]{16,}", "Bearer " + Mark),
        P(@"(?im)^(?<pre>[ \t]*(?:export[ \t]+)?(?-i:[A-Z0-9_]*(?:KEY|TOKEN|SECRET|PASSWORD)[A-Z0-9_]*)[ \t]*=[ \t]*)(?!\[REDACTED\])\S[^\r\n]*", "${pre}" + Mark),
        // NAME=value in the middle of a line (single token or quoted), "password": "x" in JSON, and --password=x flags
        P(@"(?<![A-Za-z0-9_])(?<pre>(?-i:[A-Z0-9_]*(?:KEY|TOKEN|SECRET|PASSWORD)[A-Z0-9_]*)=)(?!\[REDACTED\])(?:""[^""\r\n]*""|'[^'\r\n]*'|[^\s""']+)", "${pre}" + Mark),
        P(@"(?<pre>""[A-Za-z0-9_\-]*(?:password|passwd|secret|token|api[_-]?key|apikey)""\s*:\s*)""(?!\[REDACTED\]"")(?:[^""\\\r\n]|\\.)*""", "${pre}\"" + Mark + "\""),
        P(@"(?<![A-Za-z0-9_])(?<pre>--?[A-Za-z0-9_\-]*(?:password|passwd|secret|token|api[_-]?key|apikey)=)(?!\[REDACTED\])(?:""[^""\r\n]*""|'[^'\r\n]*'|\S+)", "${pre}" + Mark),
    ];

    private static (Regex, string) P(string pattern, string replacement) =>
        (new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), replacement);

    public static SecretScanResult Scan(string? text)
    {
        var value = text ?? "";
        var count = 0;
        foreach (var (pattern, replacement) in Patterns)
        {
            count += pattern.Matches(value).Count;
            value = pattern.Replace(value, replacement);
        }
        return new SecretScanResult(value, count);
    }

    public static string Protect(string? text) => Scan(text).Text;
}
