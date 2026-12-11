using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>A user folder in %TEMP% with fake Antigravity installs and data. No process is looked for and nothing is started.</summary>
public sealed class AntigravityFixture : IProcessSource, IDisposable
{
    public readonly TempFolder Temp = new();
    public readonly List<ProcessInfo> Processes = [];
    /// <summary>A sign-in lock of this test alone: with the real name another test, or another run, makes it "busy".</summary>
    public string LoginLock { get; } = @"Local\SwitcherTest-Login-" + Guid.NewGuid().ToString("N");

    public AntigravityFixture()
    {
        Map = new RunningMap(this);
        Guard = new ProfileGuard(Map);
        Writer = new SafeWriter(At("switcher"));
        Profiles = new AgyProfiles(At("Programs"), At("home"), exe => Map.Antigravity(exe, fresh: true), _ => "1.2.3");
    }

    public RunningMap Map { get; }
    public ProfileGuard Guard { get; }
    public SafeWriter Writer { get; }
    public AgyProfiles Profiles { get; }

    public string At(string relative) => Path.Combine(Temp.Path, relative);
    public void Dispose() => Temp.Dispose();
    public IReadOnlyList<ProcessInfo> Find(string? exeName) =>
        Processes.Where(p => exeName is null || (p.ExecutablePath is null ? "Antigravity.exe" : Path.GetFileName(p.ExecutablePath)).Equals(exeName, StringComparison.OrdinalIgnoreCase)).ToList();

    public string AppExe => At(@"Programs\Antigravity\Antigravity.exe");

    public AgyProfile Profile(string kind = "app", string? dataDir = null) => new(kind, kind == "app" ? "Antigravity" : "Antigravity IDE",
        kind == "app" ? AppExe : At(@"Programs\Antigravity IDE\Antigravity IDE.exe"), "1.2.3",
        dataDir ?? At(kind == "app" ? @"home\.gemini\antigravity" : @"home\.gemini\antigravity-ide"), null, Kind: kind);

    public static JsonNode Golden(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "Antigravity", name + ".json")))!;

    /// <summary>A database made with winsqlite3 itself from the golden SQL.</summary>
    public static void Database(string path, JsonNode sql)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CodexFixture.Execute(path, string.Join(';', sql.AsArray().Select(s => s!.ToString())));
    }
}
