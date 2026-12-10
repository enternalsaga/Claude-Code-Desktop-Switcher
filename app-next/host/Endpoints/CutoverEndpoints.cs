using Switcher.Core;

namespace Switcher;

[Bridge("cutover.plan")] public sealed record CutoverPlanRequest : IRequest<CutoverResult>;
[Bridge("cutover.apply", Write = true)] public sealed record CutoverApplyRequest : IRequest<CutoverResult>;
/// <summary><paramref name="Blocked"/> says why nothing can be moved yet; the rows are what would be.</summary>
public sealed record CutoverResult(string? Blocked, IReadOnlyList<CutoverRow> Rows);

/// <summary>Where the old switcher's shortcuts and handler are. Tests give temp folders and a registry double.</summary>
public sealed record CutoverServices(IReadOnlyList<string> Folders, string StartupFolder, string Home, string SystemRoot,
    IUserRegistry Registry, Func<string?> LinkHandler, AppInstallPath App)
{
    public static CutoverServices Windows()
    {
        var home = Path.Combine(InstallFolders.Current().LocalAppData, "ClaudeProfiles", ".switcher");
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        // the desktop and the Start menu, "start with Windows", and the copies pinned to the taskbar
        return new([.. ProfileShortcuts.UserDirectories(), startup, Path.Combine(roaming, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar")],
            startup, home, Environment.GetFolderPath(Environment.SpecialFolder.Windows), new UserRegistry(), ShellQueries.LinkHandlerProgId, AppInstallPath.Resolve());
    }
}

/// <summary>Moves the old switcher's shortcuts and claude:// handler to SessionManager.ps1: first the list, then the change.</summary>
public static class CutoverEndpoints
{
    public static void Register(Dispatcher calls, Func<CutoverServices>? services = null)
    {
        var get = services ?? CutoverServices.Windows;
        calls.Handle<CutoverPlanRequest, CutoverResult>(_ => Task.Run(() => Run(get(), apply: false)));
        calls.Handle<CutoverApplyRequest, CutoverResult>(_ => Task.Run(() => Run(get(), apply: true)));
    }

    private static CutoverResult Run(CutoverServices s, bool apply)
    {
        if (apply && s.App.Refusal is { } refusal) throw new BridgeException(BridgeError.Invalid, refusal);
        // the list shows even where nothing may be written
        var launcher = new LauncherCommand(s.App.Script ?? "SessionManager.ps1", s.SystemRoot, true);
        var links = new RouterRegistration(s.Registry, RouterKeys.Windows, s.Home,
            RouterRegistration.PowerShellCommand(launcher.Script, launcher.SystemRoot, launcher.Headless), s.LinkHandler);
        return new(s.App.Refusal, Cutover.Run(s.Folders, s.StartupFolder, launcher, s.Registry, links, apply));
    }
}
