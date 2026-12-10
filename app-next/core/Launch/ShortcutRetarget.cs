using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary><paramref name="Status"/> is "retargeted" ("would-retarget" in a plan), "left" or "failed", with the reason.</summary>
public sealed record RetargetedShortcut(string Path, string Status, string? Reason = null);

/// <summary>
/// The cutover: the shortcuts that run ClaudeSwitcher.ps1 are pointed at SessionManager.ps1. Only the target, the arguments and the show
/// state change, so the icon, the name and the taskbar identity stay.
/// </summary>
public static class ShortcutRetarget
{
    // what Set-LauncherTarget writes, plain or through a headless console host
    private static readonly Regex Old = new(@"-File\s+""[^""]*\\ClaudeSwitcher\.ps1""\s*(?<rest>.*)$", RegexOptions.IgnoreCase);
    private static readonly Regex Moved = new(@"-File\s+""[^""]*\\SessionManager\.ps1""", RegexOptions.IgnoreCase);
    private static readonly Regex Known = new(@"^(-Tray|-AddAccount|-Launch\s+""[^""]+"")?$", RegexOptions.IgnoreCase);

    /// <summary>The shortcuts of the script in those folders (not in their subfolders). Without <paramref name="apply"/> nothing
    /// is written.</summary>
    public static List<RetargetedShortcut> Run(IEnumerable<string> directories, LauncherCommand launcher, bool apply)
    {
        if (apply && launcher.Refusal is not null) throw new IOException(launcher.Refusal);
        var found = new List<RetargetedShortcut>();
        foreach (var file in directories.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.lnk")))
        {
            try
            {
                var link = ShellLinks.Read(file);
                var shell = Path.GetFileName(link.Target);
                if (!shell.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase)
                    && !shell.Equals("conhost.exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (Moved.IsMatch(link.Arguments))
                {
                    found.Add(new(file, "left", "Already runs Session Manager."));
                    continue;
                }
                if (Old.Match(link.Arguments) is not { Success: true } match) continue;
                var rest = match.Groups["rest"].Value.Trim();
                if (!Known.IsMatch(rest))
                {
                    found.Add(new(file, "left", $"The app does not take '{rest}' yet."));
                    continue;
                }
                if (apply)
                {
                    // what Set-LauncherTarget does for the switcher's own window: without a headless host it starts minimised
                    var (target, arguments, show) = launcher.Link(rest, window: rest.Length == 0 || rest.Equals("-Tray", StringComparison.OrdinalIgnoreCase));
                    ShellLinks.Retarget(file, target, arguments, show);
                }
                found.Add(new(file, apply ? "retargeted" : "would-retarget"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
            {
                found.Add(new(file, "failed", ex.Message));
            }
        }
        return found;
    }
}
