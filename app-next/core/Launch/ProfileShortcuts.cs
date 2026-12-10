using System.Drawing;

namespace Switcher.Core;

/// <summary>
/// The switcher's shortcuts (New-ProfileShortcut, New-SwitcherShortcut, New-AddAccountShortcut, Remove-ProfileShortcuts). Every
/// method writes into the folder it is given.
/// </summary>
public sealed class ProfileShortcuts(ProfileIcons icons, LauncherCommand launcher, InstallInfo install, string switcherHome)
{
    /// <summary>The desktop and the Start menu of this user.</summary>
    public static string[] UserDirectories() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
    ];

    public bool CanWrite => launcher.Refusal is null;

    /// <summary>"Claude - &lt;name&gt;.lnk". A profile other than Default carries its taskbar identity too.</summary>
    public string Profile(ProfileListItem profile, string directory)
    {
        // a click runs the switcher again, which finds Claude then: the shortcut survives Claude updates
        var (target, arguments, show) = profile.IsDefault && install.IsMsix
            ? ("explorer.exe", $"shell:AppsFolder\\{install.AppUserModelId}", 1)
            : launcher.Link($"-Launch \"{profile.Id}\"");
        var path = Write(directory, $"Claude - {profile.Name}.lnk",
            new(target, arguments, icons.PathFor(profile) + ",0", $"Open Claude with the '{profile.Name}' account", switcherHome, show));
        if (!profile.IsDefault)
        {
            // cosmetic: a failure leaves a plain shortcut
            try { ShellLinks.SetIdentity(path, TaskbarIdentity.Aumid(profile.Id, profile.Name)); }
            catch (Exception) { }
        }
        return path;
    }

    /// <summary>Makes the profile's Start menu shortcut when it is missing; true when it made one.</summary>
    public bool Ensure(ProfileListItem profile, string directory)
    {
        if (File.Exists(Path.Combine(directory, $"Claude - {profile.Name}.lnk"))) return false;
        Profile(profile, directory);
        return true;
    }

    public string Switcher(string directory, string fileName = "Claude Profile Switcher.lnk", bool startInTray = false)
    {
        var (target, arguments, show) = launcher.Link(startInTray ? "-Tray" : "", window: true);
        return Write(directory, fileName, new(target, arguments, icons.PathFor(ProfilePaths.DefaultName, "") + ",0",
            "Switch between Claude desktop accounts", switcherHome, show));
    }

    public string AddAccount(string directory)
    {
        var (target, arguments, show) = launcher.Link("-AddAccount");
        var icon = icons.PathFor("add-account", "+", Color.FromArgb(46, 125, 74)) + ",0";
        return Write(directory, "Claude - Add account.lnk",
            new(target, arguments, icon, "Sign in to another Claude account in its own window", switcherHome, show));
    }

    /// <summary>The profile's shortcuts that were there, now deleted.</summary>
    public static List<string> Remove(string label, IEnumerable<string> directories)
    {
        var removed = directories.Select(d => Path.Combine(d, $"Claude - {label}.lnk")).Where(File.Exists).ToList();
        foreach (var file in removed) File.Delete(file);
        return removed;
    }

    private string Write(string directory, string fileName, ShellLinkData data)
    {
        Directory.CreateDirectory(directory);
        Directory.CreateDirectory(switcherHome);
        var path = Path.Combine(directory, fileName);
        ShellLinks.Save(path, data);
        return path;
    }
}
