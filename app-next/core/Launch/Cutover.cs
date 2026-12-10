namespace Switcher.Core;

/// <summary>Kind is shortcut, startup or links; Status is "move" ("moved" once applied), "left" or "failed".</summary>
public sealed record CutoverRow(string Kind, string Path, string Status, string? Reason = null);

/// <summary>
/// Points what runs ClaudeSwitcher.ps1 at SessionManager.ps1: its shortcuts, the "start with Windows" one among them, and the
/// claude:// handler of the sign-in routing. Without <c>apply</c> nothing is written.
/// </summary>
public static class Cutover
{
    private const string Script = "ClaudeSwitcher.ps1";

    /// <param name="links">The registration with the app's command (of the app's script).</param>
    public static List<CutoverRow> Run(IReadOnlyList<string> folders, string startupFolder, LauncherCommand launcher,
        IUserRegistry registry, RouterRegistration links, bool apply)
    {
        var rows = ShortcutRetarget.Run(folders, launcher, apply).Select(s => new CutoverRow(
            string.Equals(Path.GetDirectoryName(s.Path), startupFolder, StringComparison.OrdinalIgnoreCase) ? "startup" : "shortcut",
            s.Path, s.Status switch { "would-retarget" => "move", "retargeted" => "moved", _ => s.Status }, s.Reason)).ToList();
        rows.AddRange(Links(registry, links, apply));
        return rows;
    }

    // Two rows: the scheme's command is Claude's to rewrite, the one under the router's own ProgID only the router ever writes.
    // Both are judged before anything is written.
    private static List<CutoverRow> Links(IUserRegistry registry, RouterRegistration links, bool apply)
    {
        bool Old(string key) => registry.GetValue(key, "") is { } command &&
            command.Contains(Script, StringComparison.OrdinalIgnoreCase) && command.Contains(" -HandleLink ", StringComparison.OrdinalIgnoreCase);
        var (scheme, progId) = (Old(links.Keys.SchemeCommandKey), Old(links.Keys.ProgIdCommandKey));

        CutoverRow Row(string name, bool move, string left, Action write)
        {
            if (!move) return new("links", name, "left", left);
            if (!apply) return new("links", name, "move");
            try
            {
                write();
                return new("links", name, "moved");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new("links", name, "failed", ex.Message); }
        }

        // first the ProgID alone, which leaves the scheme to whoever holds it; the whole registration only where the scheme is ours
        var router = Row("claude:// router (ProgId)", progId, "Does not run the old switcher.", links.RegisterProgId);
        var handler = Row("claude:// links", scheme, links.IsRegistered() ? "Session Manager already handles them." : "The old switcher does not hold them.",
            links.Register);
        return [handler, router];
    }
}
