using System.Diagnostics;

namespace Switcher.Core;

/// <summary>One installed app. There is exactly one account per app: the sign-in is shared by the whole computer.</summary>
public sealed record AgyProfile(string Id, string Name, string Exe, string? Version, string DataDir, int? Pid)
{
    /// <summary>app or ide.</summary>
    public string Kind => Id;
}

/// <summary>
/// Antigravity and Antigravity IDE (Harness.Antigravity.Profiles.ps1). Nothing here reads or writes credentials.
/// <paramref name="running"/> gives the main process of an exe (<see cref="RunningMap.Antigravity"/>).
/// </summary>
public sealed class AgyProfiles(string programsDir, string userProfile, Func<string, int?> running, Func<string, string?>? version = null)
{
    private static readonly (string Id, string Name, string Exe, string Data)[] Apps =
    [
        ("app", "Antigravity", @"Antigravity\Antigravity.exe", @".gemini\antigravity"),
        ("ide", "Antigravity IDE", @"Antigravity IDE\Antigravity IDE.exe", @".gemini\antigravity-ide"),
    ];

    public List<AgyProfile> Get() => Apps
        .Select(a => (a, Exe: Path.Combine(programsDir, a.Exe)))
        .Where(x => File.Exists(x.Exe))
        .Select(x => new AgyProfile(x.a.Id, x.a.Name, x.Exe,
            version is null ? FileVersionInfo.GetVersionInfo(x.Exe).ProductVersion : version(x.Exe),
            Path.Combine(userProfile, x.a.Data), running(x.Exe)))
        .ToList();

    /// <summary>
    /// focused when its window could be brought forward, else started: with no arguments and no environment of ours, as the
    /// user would start it.
    /// </summary>
    public string Launch(AgyProfile profile, Func<int, bool> showWindow, Action<string> start)
    {
        if (running(profile.Exe) is { } pid && showWindow(pid)) return "focused";
        start(profile.Exe);
        return "started";
    }
}
