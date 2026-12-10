namespace Switcher;

/// <summary>
/// Which program shortcuts, "start with Windows" and the claude:// handler may run. Where the app is installed is not decided
/// yet: until then it is the running one, except a build in a git worktree, which does not stay.
/// </summary>
/// <param name="Exe">Null when nothing may be written.</param>
/// <param name="Refusal">Why, for the user.</param>
public sealed record AppInstallPath(string? Exe, string? Refusal)
{
    public static AppInstallPath Resolve() => Resolve(Environment.ProcessPath);

    public static AppInstallPath Resolve(string? processPath) =>
        processPath is null || processPath.Contains(@"\.worktrees\", StringComparison.OrdinalIgnoreCase)
            ? new(null, "Not from a git worktree build: shortcuts and sign-in links would point at a folder that goes away.")
            : new(processPath, null);
}
