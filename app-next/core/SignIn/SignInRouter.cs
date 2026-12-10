namespace Switcher.Core;

/// <summary>What the router needs from the machine. The host gives the real one; tests use doubles.</summary>
public interface IRouteHost
{
    /// <summary>The profiles with Pid set for the open ones (SignedIn is filled here).</summary>
    IReadOnlyList<RouteProfile> Profiles();

    /// <summary>The process among these whose window was used most recently, or 0.</summary>
    int FrontmostPid(IReadOnlyList<int> processIds);

    /// <summary>Starts Claude with the link, in that profile or in Default (null). Only ever given a safe link.</summary>
    Task OpenAsync(string link, RouteProfile? target, CancellationToken ct = default);
}

/// <summary>
/// Sends each claude:// link to the account it belongs to (Invoke-SignInRouter) and holds the switch that turns routing on.
/// </summary>
public sealed class SignInRouter(SettingsStore settings, ProfilePaths paths, RouterRegistration registration, PendingSignIn pending,
    RouterLog log, IRouteHost host, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private const string Switch = "SignInRouting", OtherLinks = "OpenLinksIn";
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public bool IsOn() => settings.Get(Switch) is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var on) && on;

    /// <summary>True when sign-ins now reach the router; false while the Store build still needs the pick in Settings.</summary>
    public bool Enable(bool msix)
    {
        registration.Register();
        settings.Set(Switch, true);
        log.Write("Sign-in routing turned on.");
        return registration.IsChosen(msix);
    }

    public List<string> Disable()
    {
        settings.Set(Switch, false);
        pending.Clear();
        log.Write("Sign-in routing turned off.");
        return registration.Unregister();
    }

    public string StateText(bool msix)
    {
        if (!IsOn()) return "off";
        if (!registration.IsRegistered()) return "on, but Claude has the claude:// handler back (taken again at the next launch)";
        if (!registration.IsChosen(msix))
            return $"on, waiting for one step: Settings > Default apps > {RouterKeys.DisplayName} > set it for CLAUDE";
        return "on: sign-ins go to the account that asked";
    }

    /// <summary>Called as a profile launches while routing is on: one that is not signed in yet is about to be.</summary>
    public void BeforeLaunch(RouteProfile profile)
    {
        if (!profile.IsDefault && SignInTargets.IsSignedIn(SignInTargets.DataPath(paths, profile)) != true) pending.Set(profile.Id);
        if (!registration.IsRegistered()) registration.Register();
    }

    /// <summary>Claude rewrites the claude:// key a few seconds into starting: watch for a while and take it back.</summary>
    public async Task RetakeAsync(int seconds = 20, CancellationToken ct = default)
    {
        for (var i = 0; i < seconds; i++)
        {
            await _delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            try
            {
                if (registration.IsRegistered()) continue;
                registration.Register();
                log.Write("Took the claude:// handler back after Claude started.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public async Task RouteAsync(string? link, CancellationToken ct = default)
    {
        if (!Links.IsSafe(link))
        {
            // refused rather than passed on, and never logged: a sign-in link carries a code
            log.Write("Refused a claude:// link that failed validation.");
            return;
        }
        if (!IsOn())
        {
            await host.OpenAsync(link!, null, ct).ConfigureAwait(false);
            log.Write("Routing is off; passed a link to Default.");
            return;
        }
        var routed = Links.IsSignIn(link)
            ? await SignInAsync(link!, ct).ConfigureAwait(false)
            : await OtherAsync(link!, ct).ConfigureAwait(false);
        if (!routed) return;
        // take the key back so the next link is routed too
        await _delay(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
        try { if (!registration.IsRegistered()) registration.Register(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private async Task<bool> SignInAsync(string link, CancellationToken ct)
    {
        try
        {
            var profiles = host.Profiles()
                .Select(p => p.Pid is > 0 && !p.IsDefault ? p with { SignedIn = SignInTargets.IsSignedIn(SignInTargets.DataPath(paths, p)) } : p)
                .ToList();
            var pick = SignInTargets.ForSignIn(profiles, pending.Get(), Front(profiles));
            await host.OpenAsync(link, pick?.Target, ct).ConfigureAwait(false);
            log.Write(pick is null
                ? "Sign-in sent to Default (no other account was waiting for one)."
                : $"Sign-in sent to '{pick.Target.Name}' ({pick.Reason}).");
            pending.Clear();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // losing the sign-in would be worse than sending it to the wrong account
            log.Write($"Routing failed, sign-in passed to Default: {ex.Message}");
            await host.OpenAsync(link, null, ct).ConfigureAwait(false);
            return false;
        }
    }

    // not a sign-in: the account OpenLinksIn names, else the one used most recently (a connector's sign-in returns to the
    // account that started it), else Default
    private async Task<bool> OtherAsync(string link, CancellationToken ct)
    {
        var shape = Links.Shape(link);
        RouteProfile? other = null;
        var reason = "OpenLinksIn";
        var why = "no Claude window was found";
        try { other = Named(); }
        catch (Exception) { }
        if (other is null)
        {
            try
            {
                var profiles = host.Profiles();
                var front = Front(profiles);
                other = SignInTargets.ForOtherLink(profiles, front);
                reason = "its window was used most recently";
                if (front != 0 && profiles.FirstOrDefault(p => p.Pid == front) is { } last)
                    why = $"the Claude window used most recently was '{last.Name}'";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                other = null;
                why = $"the open accounts could not be read: {ex.Message}";
            }
        }
        if (other is null)
        {
            await host.OpenAsync(link, null, ct).ConfigureAwait(false);
            log.Write($"Not a sign-in link ({shape}); passed to Default ({why}).");
            return true;
        }
        try
        {
            await host.OpenAsync(link, other, ct).ConfigureAwait(false);
            log.Write($"Not a sign-in link ({shape}); opened in '{other.Name}' ({reason}).");
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Write($"Could not open a link in '{other.Name}', passed to Default: {ex.Message}");
            await host.OpenAsync(link, null, ct).ConfigureAwait(false);
            return false;
        }
    }

    // the OpenLinksIn setting: an id, else a name; Default and a profile that is gone give null
    private RouteProfile? Named()
    {
        var id = settings.GetString(OtherLinks);
        if (string.IsNullOrEmpty(id) || id.Equals(ProfilePaths.DefaultName, StringComparison.OrdinalIgnoreCase)) return null;
        var all = host.Profiles();
        var hit = all.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ??
                  all.FirstOrDefault(p => p.Name.Equals(id, StringComparison.OrdinalIgnoreCase));
        return hit is { IsDefault: false } ? hit : null;
    }

    private int Front(IReadOnlyList<RouteProfile> profiles) =>
        host.FrontmostPid(profiles.Where(p => p.Pid is > 0).Select(p => p.Pid!.Value).ToList());
}
