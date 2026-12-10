using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher;

[Bridge("settings.read")] public sealed record SettingsReadRequest : IRequest<SettingsView>;

public sealed record SettingsSwitches(bool KeepInTray, bool StartWithWindows, bool SignInRouting);

/// <summary>The column each kind of chat table is sorted by, "title:asc" and the like; none is the table's own order.</summary>
public sealed record ListSort(string? Chats = null, string? From = null, string? To = null, string? Storage = null, string? Drive = null);

/// <summary><see cref="DriveKind"/> is none, custom (<see cref="Drive"/> is the path) or google (the folder name).</summary>
public sealed record SettingsView(SettingsSwitches On, string DriveKind, string? Drive, IReadOnlyList<PathRoot> FolderRoots, ListSort Sorts, string Theme)
{
    /// <summary>"Start with Windows" is the old switcher's shortcut until this app has its own.</summary>
    public static string StartupShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Claude Profile Switcher.lnk");

    public static SettingsSwitches Switches(SettingsStore settings, string? startupShortcut = null) => new(
        Bool(settings, "KeepInTray") ?? true,
        File.Exists(startupShortcut ?? StartupShortcut),
        Bool(settings, "SignInRouting") ?? false);

    // the Drive account token and the sync key stay here: the page only learns whether a folder is set up
    public static SettingsView Read(SettingsStore settings, string? startupShortcut = null)
    {
        var custom = settings.GetString("Sync.CustomPath");
        var (kind, drive) = !string.IsNullOrEmpty(custom) ? ("custom", custom)
            : !string.IsNullOrEmpty(settings.GetString("Sync.DriveAccountToken")) ? ("google", Folder(settings))
            : ("none", null);
        var roots = (settings.Get("Sync.PathRoots") as JsonObject ?? [])
            .Select(p => (p.Key, Value: p.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : null))
            .Where(p => p.Value is not null)
            .Select(p => new PathRoot(p.Key, p.Value!))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var saved = settings.Get("ListSort") as JsonObject ?? [];
        string? Sort(string table) => saved[table] is JsonValue v && v.TryGetValue<string>(out var choice) ? choice : null;
        var sorts = new ListSort(Sort("Chats"), Sort("From"), Sort("To"), Sort("Storage"), Sort("Drive"));
        return new(Switches(settings, startupShortcut), kind, drive, roots, sorts, HostTheme.Choice(settings));
    }

    private static string Folder(SettingsStore settings) =>
        settings.GetString("Sync.Folder") is { Length: > 0 } folder ? folder : "HarnessSync";

    private static bool? Bool(SettingsStore settings, string name) =>
        settings.Get(name) is JsonValue v && v.TryGetValue<bool>(out var on) ? on : null;
}

/// <summary>What the Settings dialog shows. Reads only.</summary>
public static class SettingsEndpoints
{
    public static void Register(Dispatcher calls, SettingsStore? settings = null)
    {
        calls.Handle<SettingsReadRequest, SettingsView>(_ => Task.Run(() => SettingsView.Read(settings ?? Local())));
    }

    private static SettingsStore Local() => new(Path.Combine(InstallFolders.Current().LocalAppData, "ClaudeProfiles", "settings.json"));
}
