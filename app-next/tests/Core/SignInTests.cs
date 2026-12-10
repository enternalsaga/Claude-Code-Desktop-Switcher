using System.Globalization;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Cases of tests\SignInRouting.Tests.ps1 and the router itself, on an in-memory registry and a host double.</summary>
public sealed class SignInTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    internal sealed class MemoryRegistry : IUserRegistry
    {
        public Dictionary<string, Dictionary<string, string>> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool KeyExists(string key) => Keys.Keys.Any(k => Under(k, key));
        public string? GetValue(string key, string name) => Keys.GetValueOrDefault(key)?.GetValueOrDefault(name);
        public bool HasContent(string key) => Keys.Any(k => Under(k.Key, key) && (k.Key.Length > key.Length || k.Value.Count > 0));
        public void DeleteValue(string key, string name) => Keys.GetValueOrDefault(key)?.Remove(name);

        public void SetValue(string key, string name, string value)
        {
            if (!Keys.TryGetValue(key, out var values)) Keys[key] = values = new(StringComparer.OrdinalIgnoreCase);
            values[name] = value;
        }

        public void DeleteKey(string key)
        {
            foreach (var k in Keys.Keys.Where(k => Under(k, key)).ToList()) Keys.Remove(k);
        }

        private static bool Under(string key, string parent) =>
            key.Equals(parent, StringComparison.OrdinalIgnoreCase) || key.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Host(params RouteProfile[] profiles) : IRouteHost
    {
        public List<string> Opened { get; } = [];
        public int Front { get; set; }
        public bool Broken { get; set; }

        public IReadOnlyList<RouteProfile> Profiles() => Broken ? throw new IOException("no list") : profiles;
        public int FrontmostPid(IReadOnlyList<int> processIds) => processIds.Contains(Front) ? Front : 0;

        public Task OpenAsync(string link, RouteProfile? target, CancellationToken ct = default)
        {
            Opened.Add(target?.Id ?? "Default");
            return Task.CompletedTask;
        }
    }

    private MemoryRegistry _registry = new();

    private (SignInRouter Router, Host Host, PendingSignIn Pending, RouterRegistration Registration) Make()
    {
        var work = Directory.CreateDirectory(Path.Combine(_temp.Path, "Work")).FullName;
        var fresh = Directory.CreateDirectory(Path.Combine(_temp.Path, "Fresh")).FullName;
        File.WriteAllText(Path.Combine(work, "config.json"), "{\"windowSizeWasSignedIn\":true}");
        File.WriteAllText(Path.Combine(fresh, "config.json"), "{\"windowSizeWasSignedIn\":false}");
        var host = new Host(new RouteProfile("Default", "Default", true, "", 10), new RouteProfile("Work", "Đề án", false, work, 20),
            new RouteProfile("Fresh", "Fresh", false, fresh, 30));
        var home = Path.Combine(_temp.Path, ".switcher");
        var registration = new RouterRegistration(_registry, RouterKeys.Windows, home, "\"x.exe\" -HandleLink \"%1\"", () => null);
        var pending = new PendingSignIn(home);
        var router = new SignInRouter(new SettingsStore(Path.Combine(_temp.Path, "settings.json")), new ProfilePaths(_temp.Path, "x", msix: false),
            registration, pending, new RouterLog(home), host, (_, _) => Task.CompletedTask);
        return (router, host, pending, registration);
    }

    private string Log() => File.ReadAllText(Path.Combine(_temp.Path, ".switcher", "sign-in-router.log"));

    [Fact(DisplayName = "Pending sign-in not read back, not cleared, expired and unreadable markers are removed")]
    public void ThePendingMarker()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("vi-VN");
        try
        {
            var pending = new PendingSignIn(_temp.Path);
            pending.Set("Work");
            Assert.Equal("Work", pending.Get());
            pending.Clear();
            Assert.Null(pending.Get());
            pending.Set("Work", -1);
            Assert.Null(pending.Get());
            Assert.False(File.Exists(pending.FilePath));
            File.WriteAllText(pending.FilePath, "garbage");
            Assert.Null(pending.Get());
            Assert.False(File.Exists(pending.FilePath));
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Fact(DisplayName = "-ClaudePath or -Revert riding along with a link is refused")]
    public void ALinkComesAlone()
    {
        Assert.True(Links.IsHandleLinkAlone(["HandleLink"]));
        Assert.False(Links.IsHandleLinkAlone(["HandleLink", "ClaudePath"]));
        Assert.False(Links.IsHandleLinkAlone(["HandleLink", "Revert"]));
        Assert.True(Links.IsHandleLinkAlone([]));
        Assert.True(Links.IsHandleLinkAlone(["ClaudePath", "Launch"]));
    }

    [Fact]
    public void ACommandWithoutHandleLinkIsRefused() =>
        Assert.Throws<ArgumentException>(() => new RouterRegistration(_registry, RouterKeys.Windows, _temp.Path, "x.exe %1", () => null));

    [Fact]
    public void PlanReadsOnlyAndApplyChecksEachRowAgain()
    {
        var registration = Make().Registration;
        var plan = registration.Plan();
        Assert.Equal(11, plan.Count);
        Assert.Empty(_registry.Keys);
        Assert.False(File.Exists(registration.BackupPath));

        _registry.SetValue(plan[0].Key, plan[0].Name, plan[0].Value); // done by someone else meanwhile
        var applied = registration.Apply([.. plan, new RouterChange(@"Software\Classes\https", "", "x", null)]);

        Assert.Equal("skipped", applied[0].Status);
        Assert.Equal("not-in-plan", applied[^1].Status);
        Assert.All(applied.Skip(1).SkipLast(1), a => Assert.Equal("done", a.Status));
        Assert.True(registration.IsRegistered());
        Assert.Null(_registry.GetValue(@"Software\Classes\https", ""));
        Assert.Empty(registration.Plan());
    }

    [Fact]
    public async Task RoutingOffPassesToDefaultAndAnUnsafeLinkIsRefusedUnlogged()
    {
        var (router, host, _, _) = Make();
        await router.RouteAsync("claude://login/x");
        await router.RouteAsync("claude://login/x\" -Revert SECRET");
        Assert.Equal(["Default"], host.Opened);
        Assert.DoesNotContain("SECRET", Log());
    }

    [Fact]
    public async Task ASignInGoesToThePendingThenTheSignedOutAccount()
    {
        var (router, host, pending, registration) = Make();
        router.Enable(msix: false);
        pending.Set("Work");
        await router.RouteAsync("claude://login/SECRET");
        Assert.Null(pending.Get());
        await router.RouteAsync("claude://login/SECRET");
        Assert.Equal(["Work", "Fresh"], host.Opened);
        Assert.Contains("Sign-in sent to 'Đề án' (launched while signed out).", Log());
        Assert.DoesNotContain("SECRET", Log());

        host.Broken = true;
        await router.RouteAsync("claude://login/x");
        Assert.Equal("Default", host.Opened[^1]);
        Assert.Contains("Routing failed, sign-in passed to Default: no list", Log());
        Assert.True(registration.IsRegistered());
    }

    [Fact]
    public async Task AnotherLinkGoesToTheNamedThenTheRecentAccount()
    {
        var (router, host, _, _) = Make();
        router.Enable(msix: false);
        await router.RouteAsync("claude://claude.ai/new?q=SECRET");
        host.Front = 20;
        await router.RouteAsync("claude://claude.ai/new");
        new SettingsStore(Path.Combine(_temp.Path, "settings.json")).Set("OpenLinksIn", "Fresh");
        await router.RouteAsync("claude://claude.ai/new");
        Assert.Equal(["Default", "Work", "Fresh"], host.Opened);
        Assert.Contains("Not a sign-in link (claude://claude.ai/new); passed to Default (no Claude window was found).", Log());
        Assert.Contains("opened in 'Fresh' (OpenLinksIn).", Log());
        Assert.DoesNotContain("SECRET", Log());
    }

    [Fact]
    public async Task ALaunchExpectsTheSignInAndTheHandlerIsTakenBack()
    {
        var (router, host, pending, registration) = Make();
        Assert.Equal("off", router.StateText(msix: false));
        router.Enable(msix: false);
        router.BeforeLaunch(host.Profiles()[1]);
        Assert.Null(pending.Get());
        router.BeforeLaunch(host.Profiles()[2]);
        Assert.Equal("Fresh", pending.Get());
        Assert.Equal("on: sign-ins go to the account that asked", router.StateText(msix: false));
        Assert.StartsWith("on, waiting for one step", router.StateText(msix: true));

        _registry.SetValue(RouterKeys.Windows.SchemeCommandKey, "", "claude.exe %1");
        await router.RetakeAsync(2);
        Assert.True(registration.IsRegistered());

        Assert.NotEmpty(router.Disable());
        Assert.False(router.IsOn());
        Assert.Null(pending.Get());
        Assert.Empty(router.Disable());
    }
}
