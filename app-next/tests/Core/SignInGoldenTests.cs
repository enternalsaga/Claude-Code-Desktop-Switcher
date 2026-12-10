using System.Text.Json;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>A key of its own under HKCU\Software\ClaudeSwitcherTest, removed at the end. The real handlers are never touched.</summary>
public sealed class RegistrySandbox : IDisposable
{
    private const string Root = @"Software\ClaudeSwitcherTest";

    public string Path { get; } = $@"{Root}\{Guid.NewGuid():N}";

    public RouterKeys Keys => new($@"{Path}\Classes", $@"{Path}\App\Capabilities", $@"{Path}\RegisteredApplications");

    public void Dispose()
    {
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(Path, throwOnMissingSubKey: false);
        var empty = false;
        using (var parent = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Root)) empty = parent is { SubKeyCount: 0, ValueCount: 0 };
        // another test may have made its key in between
        if (empty) try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(Root, throwOnMissingSubKey: false); } catch (InvalidOperationException) { }
    }

    /// <summary>Every key and value under the sandbox, with the sandbox name taken out.</summary>
    public List<string> Tree()
    {
        var lines = new List<string>();
        Walk(Path, "");
        return lines;

        void Walk(string key, string shown)
        {
            using var found = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key);
            if (found is null) return;
            if (shown.Length > 0) lines.Add(shown);
            foreach (var n in found.GetValueNames().Order(StringComparer.OrdinalIgnoreCase))
                lines.Add($"{shown}|{n}={found.GetValue(n)?.ToString()!.Replace(Path, "~")}");
            foreach (var s in found.GetSubKeyNames().Order(StringComparer.OrdinalIgnoreCase))
                Walk($@"{key}\{s}", shown.Length > 0 ? $@"{shown}\{s}" : s);
        }
    }
}

/// <summary>Sign-in routing against what the PowerShell app answers (tests\Golden\SignIn).</summary>
public class SignInGoldenTests
{
    private static JsonElement Golden(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "SignIn", name + ".json")));
        return doc.RootElement.Clone();
    }

    private static string? Text(JsonElement o, string name) => o.GetProperty(name).GetString();

    [Fact]
    public void LinkChecks()
    {
        var actual = Golden("links").EnumerateArray().Select(c => Text(c, "link")!)
            .Select(link => new { link, safe = Links.IsSafe(link), signIn = Links.IsSignIn(link), shape = link.Length > 0 ? Links.Shape(link) : null }).ToList();
        ParityAssert.Golden("SignIn", "links", actual);
    }

    [Fact]
    public void TargetChoice()
    {
        var actual = Golden("targets").EnumerateArray().Select(c =>
        {
            var workSignedIn = c.GetProperty("workSignedIn").GetBoolean();
            var pending = Text(c, "pending")!;
            var front = c.GetProperty("front").GetInt32();
            RouteProfile[] all =
            [
                new("Default", "Default", true, "", 10), new("Work", "Work", false, "", 20, workSignedIn),
                new("Fresh", "Fresh", false, "", 30, false), new("Closed", "Closed", false, ""),
            ];
            var pick = SignInTargets.ForSignIn(all, pending, front);
            return new { workSignedIn, pending, front, target = pick?.Target.Id, reason = pick?.Reason, recent = SignInTargets.ForOtherLink(all, front)?.Id };
        }).ToList();
        ParityAssert.Golden("SignIn", "targets", actual);
    }

    [Fact]
    public void SignedInDetection()
    {
        using var temp = new TempFolder();
        var actual = Golden("signedIn").EnumerateArray().Select(c => Text(c, "config")!).Select(config =>
        {
            temp.Write("config.json", config);
            return new { config, signedIn = SignInTargets.IsSignedIn(temp.Path) };
        }).ToList();
        ParityAssert.Golden("SignIn", "signedIn", actual);
        Assert.Null(SignInTargets.IsSignedIn(Path.Combine(temp.Path, "never-started")));
    }

    [Fact]
    public void RegistryRoundTrip()
    {
        using var temp = new TempFolder();
        using var sandbox = new RegistrySandbox();
        var registry = new UserRegistry();
        var keys = sandbox.Keys;
        string? progId = null;
        const string script = @"C:\Tools\Claude Switcher\ClaudeSwitcher.ps1";
        var command = RouterRegistration.PowerShellCommand(script, Environment.GetEnvironmentVariable("SystemRoot")!, headless: true);
        var router = new RouterRegistration(registry, keys, temp.Path, command, () => progId);
        const string original = "\"C:\\Claude\\Claude.exe\" \"%1\"";
        var steps = new List<object>();

        void Step(string name, List<string>? done = null)
        {
            object? backup = null;
            if (File.Exists(router.BackupPath))
            {
                var b = JsonNode.Parse(File.ReadAllText(router.BackupPath))!;
                backup = new
                {
                    command = b["Command"]?.ToString(), keyExisted = b["KeyExisted"]!.GetValue<bool>(),
                    description = b["Description"]?.ToString(), urlProtocol = b["UrlProtocol"]?.ToString(),
                };
            }
            // the PowerShell tree shows the command, which holds the Windows folder
            steps.Add(new { name, registered = router.IsRegistered(), done = done ?? [], backup, tree = sandbox.Tree() });
        }

        registry.SetValue(keys.SchemeCommandKey, "", original);
        registry.SetValue(keys.AppList, "SomeOtherApp", @"Software\Other\Capabilities");
        router.Register(); Step("register over an original");
        registry.SetValue(keys.SchemeCommandKey, "", original); Step("claude takes it back");
        router.Register(); Step("register again");
        progId = RouterKeys.ProgId; Step("revert while chosen", router.Unregister());
        progId = "AppXclaude"; Step("revert once claude is picked", router.Unregister());
        registry.DeleteKey(keys.SchemeKey);
        router.Register(); Step("register with no original");
        Step("revert with no original", router.Unregister());
        registry.SetValue(keys.SchemeKey, "URL Protocol", "");
        router.Register(); Step("register over a bare key");
        Step("revert to the bare key", router.Unregister());
        registry.SetValue(keys.SchemeKey, "", "Claude link");
        router.Register(); Step("register over a described key");
        Step("revert to the described key", router.Unregister());
        router.Register(); File.Delete(router.BackupPath); Step("backup lost");
        Step("revert without a backup", router.Unregister());
        Step("nothing left", router.Unregister());

        var chosen = Golden("registry").GetProperty("chosen").EnumerateArray().Select(c =>
        {
            router.Register();
            var kind = Text(c, "kind")!;
            progId = Text(c, "progId");
            return new { kind, progId = Text(c, "progId"), chosen = router.IsChosen(kind == "Msix") };
        }).ToList();

        var shownCommand = command.Replace(Environment.GetEnvironmentVariable("SystemRoot")!, "~");
        ParityAssert.Golden("SignIn", "registry", new { command = shownCommand, steps, chosen });
    }
}
