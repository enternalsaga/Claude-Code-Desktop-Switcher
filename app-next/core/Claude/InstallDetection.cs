using Microsoft.Win32;
using Windows.Management.Deployment;

namespace Switcher.Core;

/// <summary>New-InstallInfo. <paramref name="Kind"/> is "Msix" (Store) or "Classic" (installer), which keep data in different places.</summary>
public sealed record InstallInfo(string Kind, string Exe, string Version, string? AppUserModelId, string DefaultProfilePath)
{
    public bool IsMsix => Kind == "Msix";
}

/// <summary>The Store package of Claude, as Windows reports it.</summary>
public sealed record ClaudePackage(string InstallLocation, string Version, string FamilyName);

/// <summary>Where Windows is asked about Claude. Tests replace it.</summary>
public interface IClaudeSystem
{
    ClaudePackage? Package();

    /// <summary>InstallLocation of every uninstall entry whose name mentions Claude, HKCU first.</summary>
    IEnumerable<string> UninstallLocations();
}

public sealed class WindowsClaudeSystem : IClaudeSystem
{
    // package enumeration, no process: Get-AppxPackage -Name Claude
    public ClaudePackage? Package()
    {
        var package = new PackageManager().FindPackagesForUser(string.Empty)
            .FirstOrDefault(p => p.Id.Name.Equals("Claude", StringComparison.OrdinalIgnoreCase));
        if (package is null) return null;
        var v = package.Id.Version;
        return new(package.InstalledPath, $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}", package.Id.FamilyName);
    }

    public IEnumerable<string> UninstallLocations()
    {
        const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        const string Wow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var (hive, path) in new[] { (Registry.CurrentUser, Uninstall), (Registry.LocalMachine, Uninstall), (Registry.LocalMachine, Wow) })
        {
            using var root = hive.OpenSubKey(path);
            if (root is null) continue;
            foreach (var name in root.GetSubKeyNames())
            {
                using var entry = root.OpenSubKey(name);
                if (entry?.GetValue("DisplayName") is string display && display.Contains("Claude", StringComparison.OrdinalIgnoreCase) &&
                    entry.GetValue("InstallLocation") is string location && location.Length > 0)
                    yield return location;
            }
        }
    }
}

/// <summary>The folders of this user that the search looks in.</summary>
public sealed record InstallFolders(string LocalAppData, string AppData, string ProgramFiles, string? ProgramFilesX86)
{
    public static InstallFolders Current() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
}

/// <summary>Find-ClaudeInstall and Resolve-ClaudeInstall. Read only, and slow enough to stay off the UI thread.</summary>
public sealed class InstallDetection(IClaudeSystem system, InstallFolders folders)
{
    /// <summary>
    /// A path the user pointed at earlier (ClaudePath), then with <paramref name="allowCache"/> the last search result
    /// (InstallCache), then a search. Unlike the PowerShell app it saves nothing: whoever launches writes the cache.
    /// Null when Claude is not on this computer.
    /// </summary>
    public InstallInfo? Resolve(SettingsStore settings, bool allowCache = false)
    {
        if (settings.GetString("ClaudePath") is { Length: > 0 } saved && File.Exists(saved)) return Classic(saved);
        if (allowCache && Cached(settings) is { } cached) return cached;
        return Find();
    }

    public InstallInfo? Find()
    {
        if (system.Package() is { } package && package.InstallLocation.Length > 0)
        {
            var exe = Path.Combine(package.InstallLocation, "app", "Claude.exe");
            var found = File.Exists(exe) ? exe : Search(package.InstallLocation, int.MaxValue).FirstOrDefault();
            if (found is not null)
                return new("Msix", found, package.Version, package.FamilyName + "!Claude",
                    Path.Combine(folders.LocalAppData, "Packages", package.FamilyName, "LocalCache", "Roaming", "Claude"));
        }

        var places = system.UninstallLocations().Concat(new[]
        {
            Path.Combine(folders.LocalAppData, "AnthropicClaude"),
            Path.Combine(folders.LocalAppData, "Programs", "Claude"),
            Path.Combine(folders.ProgramFiles, "Claude"),
        });
        if (!string.IsNullOrEmpty(folders.ProgramFilesX86)) places = places.Append(Path.Combine(folders.ProgramFilesX86, "Claude"));

        foreach (var place in places)
        {
            if (string.IsNullOrWhiteSpace(place) || !Directory.Exists(place)) continue;
            var exe = Path.Combine(place, "Claude.exe");
            // Squirrel-style installs park the current build in a versioned app-* folder
            var found = File.Exists(exe) ? exe : Search(place, 2).MaxBy(File.GetLastWriteTimeUtc);
            if (found is not null) return Classic(found);
        }
        return null;
    }

    private InstallInfo Classic(string exe) => new("Classic", exe, "unknown", null, Path.Combine(folders.AppData, "Claude"));

    private static IEnumerable<string> Search(string folder, int depth) => Directory.EnumerateFiles(folder, "Claude.exe",
        new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = depth, IgnoreInaccessible = true, AttributesToSkip = 0 });

    private static InstallInfo? Cached(SettingsStore settings)
    {
        if (settings.Get("InstallCache") is not System.Text.Json.Nodes.JsonObject cache) return null;
        string? Text(string name) => cache[name] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        return Text("Exe") is { } exe && File.Exists(exe)
            ? new(Text("Kind") ?? "", exe, Text("Version") ?? "", Text("AppUserModelId"), Text("DefaultProfilePath") ?? "")
            : null;
    }
}
