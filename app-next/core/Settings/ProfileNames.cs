using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>The rules every profile name follows: it becomes a folder, a label and a shortcut.</summary>
internal static class ProfileNames
{
    /// <summary>Why a name cannot be used, or null. <paramref name="others"/> are the profiles it must not collide with.</summary>
    public static string? Problem(string name, Func<IEnumerable<(string Id, string Name)>> others)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        if (string.IsNullOrWhiteSpace(name)) return "Name cannot be empty.";
        if (Regex.IsMatch(name, "[\\\\/:*?\"<>|\\x00-\\x1f]")) return "Name cannot contain \\ / : * ? \" < > |";
        if (Regex.IsMatch(name, @"^\.|[. ]$")) return "Name cannot start with a dot or end with a dot or space.";
        if (Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\..*)?$", options)) return $"'{name}' is a reserved name on Windows.";
        if (name.Length > 40) return "Name is too long (40 characters max).";
        if (name.StartsWith("spike", StringComparison.OrdinalIgnoreCase)) return "Names starting with 'spike' are reserved for test profiles.";
        return others().Any(p => string.Equals(p.Id, name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            ? $"A profile named '{name}' already exists." : null;
    }
}
