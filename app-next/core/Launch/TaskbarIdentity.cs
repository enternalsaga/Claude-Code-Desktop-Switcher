using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>
/// A profile's taskbar identity: its AppUserModelID, badge letter and badge colour (Get-ProfileAumid, Get-BadgeLetter,
/// Get-ProfileColor). Every Claude window carries Claude's own identity, so each extra profile gets one of its own.
/// </summary>
public static class TaskbarIdentity
{
    private static readonly Color[] Palette =
    [
        Color.FromArgb(66, 133, 180), Color.FromArgb(76, 150, 96), Color.FromArgb(150, 96, 180), Color.FromArgb(190, 80, 110),
        Color.FromArgb(60, 150, 150), Color.FromArgb(90, 110, 200), Color.FromArgb(200, 150, 50), Color.FromArgb(80, 86, 100),
    ];

    /// <summary>The first letter or digit of the label, upper case.</summary>
    public static string BadgeLetter(string label)
    {
        if (label.Length == 0) return "";
        var letter = label.FirstOrDefault(char.IsLetterOrDigit);
        return (letter == default ? label[0] : letter).ToString().ToUpperInvariant();
    }

    /// <summary>
    /// Unique per profile (the readable part loses spaces and symbols, the hash does not) and per badge letter, because Windows
    /// reads a group's icon once per identity. Letters, digits and dots, well under 128 characters.
    /// </summary>
    public static string Aumid(string id, string label)
    {
        var readable = new string([.. id.Where(char.IsAsciiLetterOrDigit).Take(32)]);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..10];
        var letter = BadgeLetter(label);
        return $"ClaudeProfileSwitcher.Profile{readable}.h{hash}.b{(letter.Length == 0 ? 0 : (int)letter[0]):x4}";
    }

    /// <summary>
    /// The profile's colour: assigned once and kept in the Colors setting, the least used of the palette among the profiles that
    /// still exist (<paramref name="aliveIds"/>).
    /// </summary>
    public static Color BadgeColor(SettingsStore settings, string id, IEnumerable<string> aliveIds)
    {
        var assigned = settings.Get("Colors") as JsonObject ?? [];
        var index = Index(assigned.FirstOrDefault(p => p.Key.Equals(id, StringComparison.OrdinalIgnoreCase)).Value);
        if (index is null)
        {
            var alive = new HashSet<string>(aliveIds, StringComparer.OrdinalIgnoreCase);
            var use = new int[Palette.Length];
            foreach (var (name, value) in assigned)
                if (alive.Contains(name) && Index(value) is { } taken) use[taken % Palette.Length]++;
            index = Array.IndexOf(use, use.Min());
            assigned[id] = index;
            settings.Set("Colors", assigned);
        }
        return Palette[index.Value % Palette.Length];

        static int? Index(JsonNode? node) => node is not null && int.TryParse(node.ToString(), out var n) && n >= 0 ? n : null;
    }
}

/// <summary>
/// What shortcuts and pinned taskbar buttons run. With <paramref name="Exe"/> that is the app itself; without it the switcher
/// script (Get-LauncherScript, Set-LauncherTarget), where <paramref name="Headless"/> means a headless console host runs
/// PowerShell, so no window flashes. With <paramref name="Refusal"/> no shortcut is written: <see cref="Link"/> throws it.
/// </summary>
public sealed record LauncherCommand(string Script, string SystemRoot, bool Headless, string? Exe = null, string? Refusal = null)
{
    private string PowerShell => Path.Combine(SystemRoot, @"System32\WindowsPowerShell\v1.0\powershell.exe");
    private string ConHost => Path.Combine(SystemRoot, @"System32\conhost.exe");

    /// <summary>The installed copy of the script when there is one, else <paramref name="fallbackScript"/>.</summary>
    public static LauncherCommand For(string switcherHome, string fallbackScript)
    {
        var installed = Path.Combine(switcherHome, "ClaudeSwitcher.ps1");
        var root = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var headless = Environment.OSVersion.Version.Build >= 17763 && File.Exists(Path.Combine(root, @"System32\conhost.exe"));
        return new(File.Exists(installed) ? installed : fallbackScript, root, headless);
    }

    /// <summary>
    /// Target, arguments and show state of a shortcut. <paramref name="window"/> opens the switcher window: without a headless
    /// host it starts minimised instead of hidden.
    /// </summary>
    public (string Target, string Arguments, int ShowCommand) Link(string scriptArgs, bool window = false)
    {
        if (Refusal is not null) throw new IOException(Refusal);
        if (Exe is not null) return (Exe, scriptArgs, 1);
        var command = $"-NoProfile -ExecutionPolicy Bypass -File \"{Script}\" {scriptArgs}".TrimEnd();
        if (Headless) return (ConHost, $"--headless \"{PowerShell}\" {command}", 1);
        return window ? (PowerShell, command, 7) : (PowerShell, "-WindowStyle Hidden " + command, 1);
    }

    /// <summary>What a pinned taskbar button of the profile runs.</summary>
    public string Relaunch(string id)
    {
        // a window's relaunch command is not a shortcut: where one is refused, the script is named
        var (target, arguments, _) = (Refusal is null ? this : this with { Exe = null, Refusal = null }).Link($"-Launch \"{id}\"");
        return $"\"{target}\" {arguments}";
    }
}
