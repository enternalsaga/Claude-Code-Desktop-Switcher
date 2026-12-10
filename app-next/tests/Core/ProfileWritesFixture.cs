using System.Text.RegularExpressions;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>A LocalAppData and a switcher home of their own in the temp folder; the process list is a double.</summary>
internal sealed class ProfileWritesFixture : IDisposable, IProcessSource, IProfileShortcuts
{
    private readonly TempFolder _temp = new();

    public ProfileWritesFixture()
    {
        Local = Path.Combine(_temp.Path, "Local");
        Paths = new ProfilePaths(Local, Path.Combine(Local, @"Packages\Claude_test\LocalCache\Roaming\Claude"), msix: true);
        Settings = new SettingsStore(Path.Combine(Paths.ProfileRoot, "settings.json"));
        Home = Path.Combine(Paths.ProfileRoot, ".switcher");
        Writes = Make();
    }

    public string Local { get; }
    public string Home { get; }
    public ProfilePaths Paths { get; }
    public SettingsStore Settings { get; }
    public ProfileWrites Writes { get; }

    /// <summary>Folders whose app is "open".</summary>
    public List<string> Running { get; } = [];
    public bool CannotList { get; set; }
    public List<string> Log { get; } = [];
    public List<string> Shortcuts { get; } = [];
    public List<string> Made { get; } = [];

    public ProfileWrites Make(Action<string, string>? junction = null) => new(Paths, Settings, new SafeWriter(Home),
        new ProfileGuard(new RunningMap(this)), new Regex(@"^C:\\app\\"), Home, this, Log.Add, junction);

    public string At(string relative) => Path.Combine(Local, relative);

    /// <summary>"d|folder" or "f|file" (the file holds its own relative path).</summary>
    public void Seed(string entry)
    {
        var parts = entry.Split('|');
        if (parts[0] == "d") Directory.CreateDirectory(At(parts[1]));
        else _temp.Write(Path.Combine("Local", parts[1]), parts[1]);
    }

    public List<string> Tree()
    {
        var lines = new List<string>();
        Walk(new DirectoryInfo(Local), "");
        // the backups SafeWrite keeps and the .bak are this port's own bookkeeping
        return lines.Where(l => !l.StartsWith(@"ClaudeProfiles\.switcher\backups") && !l.Contains("settings.json"))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();

        void Walk(DirectoryInfo folder, string shown)
        {
            foreach (var entry in folder.GetFileSystemInfos())
            {
                var name = shown.Length > 0 ? $@"{shown}\{entry.Name}" : entry.Name;
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) lines.Add($"{name} ->");
                else if (entry is DirectoryInfo child) { lines.Add(name + "\\"); Walk(child, name); }
                else lines.Add(name);
            }
        }
    }

    public IReadOnlyList<ProcessInfo> Find(string? exeName) => CannotList
        ? throw new InvalidOperationException("no process list")
        : Running.Select((folder, i) => new ProcessInfo(100 + i, 1, $"\"C:\\app\\Claude.exe\" --user-data-dir=\"{folder}\"", @"C:\app\Claude.exe")).ToList();

    public IReadOnlyList<string> Remove(string label)
    {
        Shortcuts.Add(label);
        return label == "Work" ? [@"D:\Desk\Claude - Work.lnk"] : [];
    }

    public void Create(ProfileListItem profile, string directory) => Made.Add($"{profile.Name}|{directory}");

    public void Dispose() => _temp.Dispose();
}
