using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>A user folder in %TEMP% with fake Codex homes. No process is looked for and nothing is started.</summary>
public sealed class CodexFixture : IProcessSource, ICodexSystem, IDisposable
{
    public readonly TempFolder Temp = new();
    public readonly List<ProcessInfo> Processes = [];
    public readonly List<(string File, string Arguments, IReadOnlyDictionary<string, string>? Environment)> Started = [];
    public CodexPackage? Installed;
    public bool SignsIn;

    public CodexFixture()
    {
        Settings = new SettingsStore(At("settings.json"));
        Profiles = new CodexProfiles(Temp.Path, Settings, () => Map.Codex(fresh: true), new ProfileGuard(Map = new RunningMap(this)));
        App = new CodexApp(Profiles, this, _ => true, LoginLock);
    }

    /// <summary>A sign-in lock of this test alone: with the real name another test, or another run, makes it "busy".</summary>
    public string LoginLock { get; } = @"Local\SwitcherTest-Login-" + Guid.NewGuid().ToString("N");
    public SettingsStore Settings { get; }
    public RunningMap Map { get; private set; } = null!;
    public CodexProfiles Profiles { get; }
    public CodexApp App { get; }

    public string At(string relative) => Path.Combine(Temp.Path, relative);
    public void Dispose() => Temp.Dispose();

    public IReadOnlyList<ProcessInfo> Find(string? exeName) => Processes;
    public CodexPackage? Package() => Installed;
    public string? CodexOnPath() => null;
    public void Start(string file, string arguments, IReadOnlyDictionary<string, string>? environment = null) => Started.Add((file, arguments, environment));

    public void Login(string codexExe, IReadOnlyDictionary<string, string> environment)
    {
        Started.Add((codexExe, "login", environment));
        if (SignsIn) File.WriteAllText(Path.Combine(environment["CODEX_HOME"], "auth.json"), "{}");
    }

    public void Install()
    {
        Temp.Write(@"package\app\ChatGPT.exe", "");
        Temp.Write(@"package\app\resources\codex.exe", "");
        Temp.Write(@"package\AppxManifest.xml", "<Package><Applications><Application Id=\"Codex\"/></Applications></Package>");
        Installed = new CodexPackage(At("package"), "1.2.3.0", "OpenAI.Codex_fake");
    }

    /// <summary>The golden chat database, made with winsqlite3 itself; {root} in it is the home.</summary>
    public CodexProfile ChatHome()
    {
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "Codex", "chats.json")))!;
        var home = At("home");
        foreach (var file in golden["files"]!.AsArray()) Temp.Write(Path.Combine("home", file!.ToString()), "{}");
        Execute(Path.Combine(home, "state_5.sqlite"), string.Join(';', golden["sql"]!.AsArray().Select(s => s!.ToString())).Replace("{root}", home));
        return new CodexProfile("fx", "Fixture", false, home, null, null);
    }

    public static void Execute(string database, string sql)
    {
        Assert.Equal(0, sqlite3_open_v2(Encoding.UTF8.GetBytes(database + "\0"), out var db, 6, 0));
        var rc = sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), 0, 0, 0);
        _ = sqlite3_close(db);
        Assert.Equal(0, rc);
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] file, out nint db, int flags, nint vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_exec(nint db, byte[] sql, nint callback, nint argument, nint error);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(nint db);
}
