using System.Diagnostics;
using System.Xml.Linq;
using Windows.Management.Deployment;

namespace Switcher.Core;

public sealed record CodexPackage(string InstallLocation, string Version, string FamilyName);

/// <summary>The installed Codex desktop app; every path is null when it is not installed.</summary>
public sealed record CodexInstall(bool Installed, string? Exe = null, string? CodexExe = null, string? Version = null,
    string? Aumid = null, string? InstallLocation = null);

/// <summary>Where Windows is asked about Codex, and where processes are started. Tests replace it.</summary>
public interface ICodexSystem
{
    CodexPackage? Package();

    /// <summary>codex.exe on PATH (never a .cmd shim), or null.</summary>
    string? CodexOnPath();

    void Start(string file, string arguments, IReadOnlyDictionary<string, string>? environment = null);

    /// <summary>Runs "codex login" in its own console window and waits for it.</summary>
    void Login(string codexExe, IReadOnlyDictionary<string, string> environment);
}

public sealed class WindowsCodexSystem : ICodexSystem
{
    public CodexPackage? Package()
    {
        var package = new PackageManager().FindPackagesForUser(string.Empty)
            .FirstOrDefault(p => p.Id.Name.Equals("OpenAI.Codex", StringComparison.OrdinalIgnoreCase));
        if (package is null) return null;
        var v = package.Id.Version;
        return new(package.InstalledPath, $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}", package.Id.FamilyName);
    }

    public string? CodexOnPath() => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(folder => Path.Combine(folder.Trim('"'), "codex.exe")).FirstOrDefault(File.Exists);

    public void Start(string file, string arguments, IReadOnlyDictionary<string, string>? environment = null)
    {
        using var process = Process.Start(Info(file, arguments, environment));
    }

    // "start /wait" gives codex.exe its own console window for the OAuth link, and cmd waits for it
    public void Login(string codexExe, IReadOnlyDictionary<string, string> environment)
    {
        var info = Info("cmd.exe", $"/c start \"Codex login\" /wait \"{codexExe}\" login", environment);
        info.CreateNoWindow = true;
        using var process = Process.Start(info);
        process?.WaitForExit();
    }

    // the variables are set for the child only; this process keeps its own
    private static ProcessStartInfo Info(string file, string arguments, IReadOnlyDictionary<string, string>? environment)
    {
        var info = new ProcessStartInfo(file, arguments) { UseShellExecute = false };
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) info.Environment[name] = value;
        return info;
    }
}

/// <summary>Find, launch, sign in and shortcut (src\Harness.Codex.Profiles.ps1). auth.json is only tested for, never read.</summary>
/// <param name="loginLock">"codex login" has one fixed port, so one at a time, machine wide. Tests give a name of their own.</param>
public sealed class CodexApp(CodexProfiles profiles, ICodexSystem system, Func<int, bool> showWindow, string? loginLock = null)
{
    private const string LoginMutex = @"Local\HarnessSwitcher-CodexLogin";

    public CodexInstall Find()
    {
        var package = system.Package();
        var exe = package is null ? null : Path.Combine(package.InstallLocation, "app", "ChatGPT.exe");
        if (package is null || !File.Exists(exe)) return new CodexInstall(false);
        var codex = Path.Combine(package.InstallLocation, "app", "resources", "codex.exe");
        return new CodexInstall(true, exe, File.Exists(codex) ? codex : system.CodexOnPath(), package.Version,
            $"{package.FamilyName}!{AppId(package.InstallLocation)}", package.InstallLocation);
    }

    private static string AppId(string location)
    {
        var manifest = Path.Combine(location, "AppxManifest.xml");
        if (!File.Exists(manifest)) return "App";
        try
        {
            var ids = XDocument.Load(manifest).Descendants().Where(e => e.Name.LocalName == "Application")
                .Select(e => (string?)e.Attribute("Id")).OfType<string>().ToList();
            return ids.Count > 0 && !ids.Contains("App", StringComparer.OrdinalIgnoreCase) ? ids[0] : "App";
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException) { return "App"; }
    }

    private static Dictionary<string, string> Environment(CodexProfile profile)
    {
        var variables = new Dictionary<string, string> { ["CODEX_HOME"] = profile.CodexHome };
        if (profile.UserDataDir is not null) variables["CODEX_ELECTRON_USER_DATA_PATH"] = profile.UserDataDir;
        return variables;
    }

    /// <summary>"focused" when the profile was already open, "started" otherwise.</summary>
    public string Start(CodexProfile profile)
    {
        var install = Find();
        if (!install.Installed) throw new CodexException("The Codex desktop app (OpenAI.Codex) is not installed.");
        var open = profiles.Get(includeTest: true).FirstOrDefault(p => p.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase))?.Pid;
        if (open is { } pid && showWindow(pid)) return "focused";
        // through the shell, so the app keeps its package identity
        if (profile.IsDefault) system.Start("explorer.exe", $"shell:AppsFolder\\{install.Aumid}");
        else
        {
            Directory.CreateDirectory(profile.UserDataDir!);
            system.Start(install.Exe!, $"--user-data-dir=\"{profile.UserDataDir}\"", Environment(profile));
        }
        return "started";
    }

    /// <summary>
    /// "codex login" with the profile's CODEX_HOME: the app's own button does not work in a second instance, and the callback
    /// port is fixed, so one at a time. "signed-in", "cancelled" or "busy". Call it off the UI thread.
    /// </summary>
    public string Login(CodexProfile profile)
    {
        var codex = Find().CodexExe ?? throw new CodexException("Could not find codex.exe (neither in the Codex app nor on PATH).");
        using var mutex = new Mutex(false, loginLock ?? LoginMutex);
        var held = false;
        try
        {
            try { held = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { held = true; }
            if (!held) return "busy";
            Directory.CreateDirectory(profile.CodexHome);
            system.Login(codex, Environment(profile));
            return File.Exists(Path.Combine(profile.CodexHome, "auth.json")) ? "signed-in" : "cancelled";
        }
        finally
        {
            if (held) mutex.ReleaseMutex();
        }
    }

    /// <summary>
    /// A new profile, signed in and opened: "started", "focused", "cancelled" or "busy". A profile that never got signed in is
    /// removed again.
    /// </summary>
    public string AddAccount(string name)
    {
        var profile = profiles.Create(name);
        string state;
        try { state = Login(profile); }
        catch
        {
            profiles.Remove(profile);
            throw;
        }
        if (state == "signed-in") return Start(profile);
        profiles.Remove(profile);
        return state;
    }

    /// <summary>"Codex - &lt;name&gt;.lnk" in the folder; returns its path.</summary>
    public string Shortcut(CodexProfile profile, string directory, LauncherCommand launcher)
    {
        var install = Find();
        var (target, arguments, show) = profile.IsDefault
            ? ("explorer.exe", $"shell:AppsFolder\\{install.Aumid}", 1)
            : launcher.Link($"-Launch \"codex:{profile.Id}\"");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"Codex - {profile.Name}.lnk");
        ShellLinks.Save(path, new(target, arguments, $"{install.Exe},0", $"Open Codex with the '{profile.Name}' account",
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), show));
        return path;
    }
}
