namespace Switcher.Core;

/// <summary>Kind is shortcut, startup or links; Status is "move" ("moved" once applied), "left" or "failed".</summary>
public sealed record CutoverRow(string Kind, string Path, string Status, string? Reason = null);

/// <summary>
/// Points what runs ClaudeSwitcher.ps1 at the installed app: its shortcuts, the "start with Windows" one among them, and the
/// claude:// handler of the sign-in routing. Without <c>apply</c> nothing is written.
/// </summary>
public static class Cutover
{
    private const string Script = "ClaudeSwitcher.ps1";

    /// <param name="links">The registration with the app's command (<see cref="RouterRegistration.AppCommand"/>).</param>
    public static List<CutoverRow> Run(IReadOnlyList<string> folders, string startupFolder, LauncherCommand launcher,
        IUserRegistry registry, RouterRegistration links, bool apply)
    {
        var rows = ShortcutRetarget.Run(folders, launcher, apply).Select(s => new CutoverRow(
            string.Equals(Path.GetDirectoryName(s.Path), startupFolder, StringComparison.OrdinalIgnoreCase) ? "startup" : "shortcut",
            s.Path, s.Status switch { "would-retarget" => "move", "retargeted" => "moved", _ => s.Status }, s.Reason)).ToList();
        rows.Add(Links(registry, links, apply));
        return rows;
    }

    private static CutoverRow Links(IUserRegistry registry, RouterRegistration links, bool apply)
    {
        const string name = "claude:// links";
        // Claude rewrites the first on every start; the second is the router's own
        var commands = new[] { links.Keys.SchemeCommandKey, links.Keys.ProgIdCommandKey }
            .Select(key => registry.GetValue(key, "") ?? "").ToList();
        if (!commands.Any(c => c.Contains(Script, StringComparison.OrdinalIgnoreCase) && c.Contains(" -HandleLink ", StringComparison.OrdinalIgnoreCase)))
            return new("links", name, "left", links.IsRegistered() ? "Session Manager already handles them." : "Sign-in routing is off.");
        if (!apply) return new("links", name, "move");
        try
        {
            links.Register();
            return new("links", name, "moved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new("links", name, "failed", ex.Message); }
    }
}
