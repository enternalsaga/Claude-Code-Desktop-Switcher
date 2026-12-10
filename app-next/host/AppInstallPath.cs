namespace Switcher;

/// <summary>
/// What shortcuts, "start with Windows" and the claude:// handler run: the app is not installed, it runs from its source folder
/// through SessionManager.ps1. A git worktree does not stay, so nothing is pointed at one.
/// </summary>
/// <param name="Script">Null when nothing may be written.</param>
/// <param name="Refusal">Why, for the user.</param>
public sealed record AppInstallPath(string? Script, string? Refusal)
{
    public static AppInstallPath Resolve() => Resolve(AppPaths.AppRoot());

    /// <param name="appRoot">The app-next folder.</param>
    public static AppInstallPath Resolve(string appRoot) =>
        $"{appRoot}\\".Contains(@"\.worktrees\", StringComparison.OrdinalIgnoreCase)
            ? new(null, "Not from a git worktree build: shortcuts and sign-in links would point at a folder that goes away.")
            : new(Path.Combine(appRoot, "SessionManager.ps1"), null);
}
