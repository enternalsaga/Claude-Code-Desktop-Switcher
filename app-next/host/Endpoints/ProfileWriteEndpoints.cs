using System.Diagnostics;
using Switcher.Core;

namespace Switcher;

[Bridge("profile.add", Write = true)] public sealed record ProfileAddRequest(bool? SendSignIns = null) : IRequest<ProfileAddResult>;
[Bridge("profile.rename", Write = true)] public sealed record ProfileRenameRequest(string ProfileId, string Name) : IRequest<ProfileWriteResult>;
[Bridge("profile.delete", Write = true)] public sealed record ProfileDeleteRequest(string ProfileId) : IRequest<ProfileWriteResult>;
[Bridge("profile.shortcuts", Write = true)] public sealed record ProfileShortcutsRequest(string ProfileId) : IRequest<ProfileWriteResult>;
[Bridge("settings.set", Write = true)] public sealed record SettingsSetRequest(bool? KeepInTray = null, bool? StartWithWindows = null, ListSort? ListSort = null, string? Theme = null) : IRequest<SettingsView>;
[Bridge("routing.set", Write = true)] public sealed record RoutingSetRequest(bool On) : IRequest<RoutingResult>;
[Bridge("routing.openDefaultApps")] public sealed record RoutingOpenDefaultAppsRequest : IRequest<RoutingOpened>;

/// <summary>
/// Status is ask-routing (nothing was done: ask the sign-in question and call again), added or failed.
/// <see cref="PickNeeded"/>: routing was turned on but Windows still needs the user's pick in Default apps.
/// </summary>
public sealed record ProfileAddResult(string Status, string? Id = null, string? Name = null, string? Reason = null, bool PickNeeded = false);

/// <summary>Status is done, running (close the profile and try again) or failed.</summary>
public sealed record ProfileWriteResult(string Status, string? Reason = null);

public sealed record RoutingResult(bool On, bool PickNeeded, IReadOnlyList<string> Done);
public sealed record RoutingOpened(bool Opened);

/// <summary>What the profile and settings writes work with. Tests give doubles: no test touches the real registry or folders.</summary>
public sealed record ProfileWriteServices(
    ProfileRunServices Run, Func<ProfileWrites> Writes, SignInRouter Router, Func<bool> Msix, Action<ProfileListItem> AddShortcuts,
    Action<bool> StartWithWindows, string StartupShortcut, Action Restamp, Action OpenDefaultApps)
{
    public static ProfileWriteServices Windows()
    {
        var run = ProfileRunServices.Shared.Value;
        var machine = ProfileMachine.Current(run.Settings);
        ProfileShortcuts? Shortcuts() => machine.Install() is { } install
            ? new ProfileShortcuts(machine.Icons, machine.Command, install, machine.Home) : null;
        ProfileShortcuts Required() => Shortcuts() ?? throw new BridgeException(BridgeError.Invalid, "Claude was not found on this computer.");
        var userDirectories = ProfileShortcuts.UserDirectories();
        var startup = SettingsView.StartupShortcut;

        ProfileWrites Writes()
        {
            var install = machine.Install();
            var paths = machine.Paths();
            var exe = RunningMap.DesktopExePattern(install?.Exe ?? Path.Combine(machine.Home, "no-claude.exe"), install?.IsMsix ?? false);
            return new ProfileWrites(paths, run.Settings, new SafeWriter(machine.Home), new ProfileGuard(new RunningMap(run.Processes)), exe,
                machine.Home, Shortcuts() is { } shortcuts ? new LauncherProfileShortcuts(shortcuts, userDirectories) : null);
        }

        return new ProfileWriteServices(run, Writes, machine.Router(run.Launcher), () => machine.Install()?.IsMsix ?? false,
            profile =>
            {
                var shortcuts = Required();
                foreach (var directory in userDirectories) shortcuts.Profile(profile, directory);
            },
            on =>
            {
                if (on) Required().Switcher(Path.GetDirectoryName(startup)!, Path.GetFileName(startup), startInTray: true);
                else File.Delete(startup);
            },
            startup,
            () =>
            {
                var stamper = new IdentityStamper(new WindowsTaskbarWindows(), machine.Icons, machine.Command);
                foreach (var profile in run.Launcher.Profiles().Where(p => !p.IsDefault && p.Pid is > 0))
                {
                    try { stamper.Update(profile, profile.Pid!.Value); }
                    catch (Exception ex) { Console.WriteLine($"host: taskbar identity of {profile.Id}: {ex.Message}"); }
                }
            },
            () => Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(RouterKeys.AppName))
                { UseShellExecute = true })?.Dispose());
    }
}

/// <summary>
/// Add account, rename, delete, shortcuts and the settings the user can change. Every method that writes is refused while the
/// old switcher runs. Core plans and checks again before it writes.
/// </summary>
public static class ProfileWriteEndpoints
{
    private static readonly Lazy<ProfileWriteServices> Real = new(ProfileWriteServices.Windows);

    public static void Register(Dispatcher calls, Func<ProfileWriteServices>? services = null)
    {
        var get = services ?? (() => Real.Value);

        calls.Handle<ProfileAddRequest, ProfileAddResult>(r => Task.Run(() => Add(get(), r.SendSignIns)));
        calls.Handle<ProfileRenameRequest, ProfileWriteResult>(r => Task.Run(() => Rename(get(), r.ProfileId, r.Name)));
        calls.Handle<ProfileDeleteRequest, ProfileWriteResult>(r => Task.Run(() => Delete(get(), r.ProfileId)));
        calls.Handle<ProfileShortcutsRequest, ProfileWriteResult>(r => Task.Run(() => AddShortcuts(get(), r.ProfileId)));
        calls.Handle<SettingsSetRequest, SettingsView>(r => Task.Run(() => Set(get(), r)));
        calls.Handle<RoutingSetRequest, RoutingResult>(r => Task.Run(() => Route(get(), r.On)));
        calls.Handle<RoutingOpenDefaultAppsRequest, RoutingOpened>(_ => Task.Run(() =>
        {
            get().OpenDefaultApps();
            return new RoutingOpened(true);
        }));
    }

    // Invoke-AddAccount: the sign-in question comes first, once, then an empty profile that opens at the sign-in screen
    private static async Task<ProfileAddResult> Add(ProfileWriteServices s, bool? sendSignIns)
    {
        var pick = false;
        if (s.Run.Settings.Get("SignInRouting") is null)
        {
            if (sendSignIns is not { } yes) return new("ask-routing");
            if (yes) pick = !s.Router.Enable(s.Msix());
            else s.Run.Settings.Set("SignInRouting", false);
        }
        var writes = s.Writes();
        var made = writes.Apply(writes.PlanAddAccount());
        if (made.Status != "done") return new("failed", Reason: made.Reason, PickNeeded: pick);
        var profile = Find(s, made.Id);
        var launch = await s.Run.Launcher.LaunchAsync(profile.Id);
        if (launch.Status == "started") s.Run.Started(profile, launch);
        return new("added", profile.Id, profile.Name, launch.Status == "failed" ? launch.Reason : null, pick);
    }

    private static ProfileListItem Find(ProfileWriteServices s, string id) =>
        s.Run.List().FirstOrDefault(p => p.Id == id) ?? throw new BridgeException(BridgeError.Invalid, $"no profile '{id}'");

    private static ProfileWriteResult Rename(ProfileWriteServices s, string id, string name)
    {
        var writes = s.Writes();
        var result = writes.Apply(writes.PlanRename(id, name));
        // "skipped" is a name that cannot be used: nothing to retry, unlike a write that failed
        if (result.Status == "skipped") return Result(result) with { Status = "refused" };
        if (result.Status != "done") return Result(result);
        // a new badge letter is a new identity and icon; an open window moves to it now
        s.Restamp();
        return new("done");
    }

    private static ProfileWriteResult Delete(ProfileWriteServices s, string id)
    {
        var writes = s.Writes();
        return Result(writes.Apply(writes.PlanRemove(id)));
    }

    private static ProfileWriteResult Result(ProfileChange change) => change.Status switch
    {
        "done" => new("done"),
        "profile-running" => new("running", change.Reason),
        _ => new("failed", change.Reason == "row-gone" ? "That profile is gone." : change.Reason),
    };

    private static ProfileWriteResult AddShortcuts(ProfileWriteServices s, string id)
    {
        var profile = Find(s, id);
        try { s.AddShortcuts(profile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return new("failed", ex.Message);
        }
        return new("done");
    }

    private static SettingsView Set(ProfileWriteServices s, SettingsSetRequest r)
    {
        if (r.Theme is not (null or "system" or "light" or "dark")) throw new BridgeException(BridgeError.Invalid, $"unknown theme '{r.Theme}'");
        if (r.KeepInTray is { } tray) s.Run.Settings.Set("KeepInTray", tray);
        if (r.Theme is { } theme)
        {
            s.Run.Settings.Set("Theme", theme);
            HostTheme.RaiseChanged();
        }
        if (r.StartWithWindows is { } start) s.StartWithWindows(start);
        if (r.ListSort is { } sort)
            s.Run.Settings.Set("ListSort", new System.Text.Json.Nodes.JsonObject { ["Chats"] = sort.Chats, ["From"] = sort.From, ["To"] = sort.To, ["Storage"] = sort.Storage, ["Drive"] = sort.Drive });
        return SettingsView.Read(s.Run.Settings, s.StartupShortcut);
    }

    private static RoutingResult Route(ProfileWriteServices s, bool on)
    {
        if (!on) return new(false, false, s.Router.Disable());
        return new(true, !s.Router.Enable(s.Msix()), []);
    }
}
