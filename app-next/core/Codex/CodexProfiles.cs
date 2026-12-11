
namespace Switcher.Core;

/// <summary>A CODEX_HOME plus its Electron data folder. UserDataDir is null for Default, Pid when its app is not open.</summary>
public sealed record CodexProfile(string Id, string Name, bool IsDefault, string CodexHome, string? UserDataDir, int? Pid);

/// <summary>
/// The Codex profiles under .codex-profiles of the user folder (src\Harness.Codex.Profiles.ps1). Labels are kept in
/// settings.json under Harnesses.codex.Labels. <paramref name="running"/> maps an Electron folder to a PID, "" for Default
/// (<see cref="RunningMap.Codex"/>).
/// </summary>
public sealed class CodexProfiles(string userProfile, SettingsStore settings, Func<IReadOnlyDictionary<string, int>> running, ProfileGuard guard)
{
    private const string Default = "Default";
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    public string Root => Path.Combine(userProfile, ".codex-profiles");

    /// <summary>Folders named spike* are test profiles: listed only with <paramref name="includeTest"/>, which lookups by name use.</summary>
    public List<CodexProfile> Get(bool includeTest = false) => List(running(), includeTest);

    /// <summary>
    /// The same profiles without asking Windows what runs: every Pid is null. For finding one and its folders; whoever shows
    /// the running status takes <see cref="Get"/>, and a write asks its guard.
    /// </summary>
    public List<CodexProfile> Known(bool includeTest = false) => List(new Dictionary<string, int>(), includeTest);

    private List<CodexProfile> List(IReadOnlyDictionary<string, int> pids, bool includeTest)
    {
        var labels = Labels();
        int? Pid(string key) => pids.TryGetValue(key, out var pid) ? pid : null;
        string Name(string id) => labels.GetValueOrDefault(id) is { Length: > 0 } label ? label : id;

        var list = new List<CodexProfile> { new(Default, Name(Default), true, Path.Combine(userProfile, ".codex"), null, Pid("")) };
        if (!Directory.Exists(Root)) return list;
        list.AddRange(new DirectoryInfo(Root).GetDirectories()
            .Where(d => includeTest || !d.Name.StartsWith("spike", StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d.Name, StringComparer.InvariantCultureIgnoreCase)
            .Select(d =>
            {
                var electron = Path.Combine(d.FullName, "electron");
                return new CodexProfile(d.Name, Name(d.Name), false, d.FullName, electron, Pid(electron.TrimEnd('\\')));
            }));
        return list;
    }

    public CodexProfile? Resolve(string name) => Known(includeTest: true).FirstOrDefault(p => Same.Equals(p.Id, name) || Same.Equals(p.Name, name));

    public Dictionary<string, string> Labels() => ProfileLabels.Read(settings, "codex");

    public void SetLabel(string id, string label) => ProfileLabels.Set(settings, "codex", id, label);

    /// <summary>Why a name cannot be used, or null. <paramref name="exceptId"/> is the profile being renamed.</summary>
    public string? NameProblem(string name, string? exceptId = null) =>
        ProfileNames.Problem(name, () => Known().Where(p => !Same.Equals(p.Id, exceptId)).Select(p => (p.Id, p.Name)));

    public CodexProfile Create(string name)
    {
        if (NameProblem(name) is { } problem) throw new CodexException(problem);
        Directory.CreateDirectory(Path.Combine(Root, name, "electron"));
        return Known().First(p => Same.Equals(p.Id, name));
    }

    public void Rename(CodexProfile profile, string newName)
    {
        if (NameProblem(newName, profile.Id) is { } problem) throw new CodexException(problem);
        SetLabel(profile.Id, newName);
    }

    public void Remove(CodexProfile profile)
    {
        if (profile.IsDefault) throw new CodexException("The Default Codex profile cannot be removed.");
        var idle = guard.TestCodex(profile.IsDefault, profile.UserDataDir);
        if (!idle.Idle)
            throw new CodexException($"profile-running: {profile.Name}" +
                (idle.Reason == "cannot-check" ? " (the running apps could not be checked)" : " is running. Close it first."));
        var root = Path.GetFullPath(Root).TrimEnd('\\') + "\\";
        var folder = new DirectoryInfo(Path.GetFullPath(profile.CodexHome));
        if (!folder.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase) || Same.Equals(folder.FullName.TrimEnd('\\'), root.TrimEnd('\\')))
            throw new CodexException($"Refusing to delete a folder outside {root}");
        if (folder.Exists)
        {
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new CodexException("Refusing to delete a junction or symbolic link.");
            // read-only files (git objects) would stop the delete; links are neither followed nor changed
            foreach (var file in folder.EnumerateFiles("*", new EnumerationOptions
                     { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                if (file.IsReadOnly) file.IsReadOnly = false;
            folder.Delete(recursive: true);
        }
        SetLabel(profile.Id, "");
    }
}

/// <summary>A Codex step that is refused or failed; the message is the one the PowerShell app shows.</summary>
public sealed class CodexException(string message) : IOException(message);
