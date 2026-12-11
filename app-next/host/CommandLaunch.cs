using System.Text.RegularExpressions;
using Switcher.Core;

namespace Switcher;

/// <summary>
/// "-Launch &lt;profile&gt;", "-Launch codex:&lt;id&gt;" and "-Launch antigravity:&lt;id&gt;", as ClaudeSwitcher.ps1 takes them. A shortcut
/// asks for this, so it is not held back by the write gate. Throws with the message to show.
/// </summary>
public sealed class CommandLaunch(Func<ProfileRunServices> claude, Func<CodexServices> codex, Func<AgyServices> agy)
{
    public static CommandLaunch Windows() => new(() => ProfileRunServices.Shared.Value, CodexServices.Windows, AgyServices.Windows);

    /// <param name="stay">This process ends after the call, so the work on the new window is waited for.</param>
    public async Task RunAsync(string value, bool stay)
    {
        var other = Regex.Match(value, "^(codex|antigravity):(.+)$");
        if (!other.Success) await Claude(value, stay);
        else if (other.Groups[1].Value == "codex") Codex(other.Groups[2].Value);
        else Antigravity(other.Groups[2].Value);
    }

    private async Task Claude(string value, bool stay)
    {
        var s = claude();
        var all = s.List();
        var profile = Named(all, value, p => p.Id, p => p.Name) ?? throw Unknown("Claude", value, all.Select(p => p.Name));
        var result = await s.Launcher.LaunchAsync(profile.Id);
        if (result.Status == "failed") throw new InvalidOperationException(result.Reason);
        if (result.Status != "started") return;
        if (!stay) s.Started(profile, result);
        else if (s.Finish is { } finish) await finish(profile, result);
    }

    private void Codex(string value)
    {
        var s = codex();
        // test profiles too, which the lists hide
        var all = s.Profiles.Get(includeTest: true);
        var profile = Named(all, value, p => p.Id, p => p.Name) ?? throw Unknown("Codex", value, s.Profiles.Get().Select(p => p.Name));
        s.App.Start(profile);
    }

    private void Antigravity(string value)
    {
        var s = agy();
        // test profiles too, which the lists hide
        var all = s.Profiles.Get(includeTest: true);
        var profile = Named(all, value, p => p.Id, p => p.Name) ?? throw Unknown("Antigravity", value, s.Profiles.Get().Select(p => p.Name));
        s.App.Start(profile);
    }

    // by id first, then by name
    private static T? Named<T>(IReadOnlyList<T> all, string value, Func<T, string> id, Func<T, string> name) where T : class =>
        all.FirstOrDefault(p => id(p).Equals(value, StringComparison.OrdinalIgnoreCase))
        ?? all.FirstOrDefault(p => name(p).Equals(value, StringComparison.OrdinalIgnoreCase));

    private static InvalidOperationException Unknown(string app, string value, IEnumerable<string> known) =>
        new($"There is no {app} profile called '{value}'.\r\n\r\nProfiles: {string.Join(", ", known)}");
}
