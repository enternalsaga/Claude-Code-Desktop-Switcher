using Switcher.Core;

namespace Switcher;

[Bridge("shortcuts.retarget.plan")] public sealed record ShortcutRetargetPlanRequest : IRequest<ShortcutRetargetResult>;
[Bridge("shortcuts.retarget.apply", Write = true)] public sealed record ShortcutRetargetApplyRequest : IRequest<ShortcutRetargetResult>;
public sealed record ShortcutRetargetResult(IReadOnlyList<RetargetedShortcut> Shortcuts);

/// <summary>Where shortcuts of the old switcher can be, and what they are to run. Tests give temp folders.</summary>
public sealed record ShortcutServices(IReadOnlyList<string> Folders, LauncherCommand Launcher)
{
    public static ShortcutServices Windows()
    {
        var home = Path.Combine(InstallFolders.Current().LocalAppData, "ClaudeProfiles", ".switcher");
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        // the desktop and the Start menu, "start with Windows", and the copies pinned to the taskbar
        return new([.. ProfileShortcuts.UserDirectories(), Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Path.Combine(roaming, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar")], ProfileMachine.HostCommand(home));
    }
}

/// <summary>Points the old switcher's shortcuts at this app, at cutover: first the list, then the change.</summary>
public static class ShortcutEndpoints
{
    public static void Register(Dispatcher calls, Func<ShortcutServices>? services = null)
    {
        var get = services ?? ShortcutServices.Windows;
        Task<ShortcutRetargetResult> Run(bool apply) => Task.Run(() =>
        {
            var s = get();
            return new ShortcutRetargetResult(ShortcutRetarget.Run(s.Folders, s.Launcher, apply));
        });
        calls.Handle<ShortcutRetargetPlanRequest, ShortcutRetargetResult>(_ => Run(false));
        calls.Handle<ShortcutRetargetApplyRequest, ShortcutRetargetResult>(_ => Run(true));
    }
}
