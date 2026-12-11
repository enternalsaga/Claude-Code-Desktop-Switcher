using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher;

/// <summary>
/// The tray rows that write (Invoke-AddAccount, Switch-SignInRouting, the startup shortcut). Each is a call or two of the
/// bridge, so the write gate decides it exactly as it does for the page.
/// </summary>
/// <param name="send">A bridge method and its parameters; the reply of the dispatcher, or null before it is there.</param>
/// <param name="ask">A yes or no question.</param>
/// <param name="tell">A message; true for a warning.</param>
/// <param name="askName">The name for a new account, or null when the user cancels.</param>
public sealed class TrayActions(Func<string, object, Task<string?>> send, Func<string, bool> ask, Action<string, bool> tell,
    Func<string, string?>? askName = null)
{
    public const string RoutingQuestion =
        "Send browser sign-ins to the account that asked for them?\n\n" +
        "Signing in to Claude finishes with a claude:// link, and Windows sends all of those to your original account. With this on, " +
        "the switcher handles those links and passes each sign-in to the new account instead. Other links still go to your original account.\n\n" +
        "This changes which program Windows uses for claude:// links. The original is saved, and turning it off puts it back.";

    private const string PickQuestion =
        "One more step, which only you can do: Windows lets the Store version of Claude keep claude:// links unless you choose otherwise.\n\n" +
        "In Default apps, set CLAUDE to \u201CClaude Profile Router\u201D, then sign in. Open Default apps now?";

    public async Task AddAccountAsync()
    {
        if (await Call("profile.add", new { }) is not { } result) return;
        if (Text(result, "status") == "ask-routing")
        {
            if (await Call("profile.add", new { sendSignIns = ask(RoutingQuestion) }) is not { } added) return;
            result = added;
        }
        var reason = Text(result, "reason");
        if (Text(result, "status") == "failed") tell($"Could not add an account: {reason}", true);
        else if (reason is not null) tell($"{Text(result, "name")} was added but did not start: {reason}", true);
        else tell($"Sign in to '{Text(result, "name")}' in the new Claude window.", false);
        await Pick(result);
    }

    public async Task StartWithWindowsAsync(bool on) => await Call("settings.set", new { startWithWindows = on });

    public async Task SignInsAsync(bool on)
    {
        if (on && !ask(RoutingQuestion)) return;
        if (await Call("routing.set", new { on }) is not { } result) return;
        if (result["pickNeeded"]!.GetValue<bool>()) await Pick(result);
        else if (on) tell("Sign-in routing is on. Browser sign-ins now go to the account that asked for them.", false);
        else tell(string.Join("\n", ["Sign-in routing is off. Browser sign-ins go to your original account again.",
            .. result["done"]!.AsArray().Select(d => d!.GetValue<string>())]), false);
    }

    /// <summary>The installed harnesses and their profiles, or null before the bridge is there. Reads only, so no balloons.</summary>
    public async Task<IReadOnlyList<TrayHarness>?> ReadHarnessesAsync()
    {
        var found = new List<TrayHarness>();
        foreach (var (id, label) in new[] { ("codex", "Codex"), ("agy", "Antigravity") })
        {
            if (await send($"{id}.profiles", new { }) is not { } reply) return null;
            if (TrayHost.Failure(reply) is not null)
            {
                found.Add(new(id, label, null));
                continue;
            }
            var list = JsonNode.Parse(reply)!["result"].Deserialize<HarnessProfilesResult>(JsonSerializerOptions.Web)!;
            if (list.Installed) found.Add(new(id, label, list.Profiles));
        }
        return found;
    }

    public async Task LaunchHarnessAsync(string harness, HarnessProfile account)
    {
        if (await Call($"{harness}.launch", new { profileId = account.Id }) is not { } result) return;
        if (Text(result, "status") == "failed") tell(Text(result, "reason") ?? $"{account.Name} could not be started.", true);
    }

    public Task AddCodexAccountAsync() => AddHarnessAccountAsync("codex");

    public async Task AddHarnessAccountAsync(string harness)
    {
        var (label, codex) = (Label(harness), harness == "codex");
        if (askName?.Invoke($"Name for the new {label} account:") is not { } name || name.Trim().Length == 0) return;
        // codex.addAccount answers when its sign-in ended, agy.addAccount as soon as the app was opened for it
        if (codex) tell("Follow the sign-in steps that open next. The account is added when the sign-in ends.", false);
        if (await Call($"{harness}.addAccount", new { name }) is not { } result) return;
        var status = Text(result, "status");
        if (status == "busy") tell(codex ? "Another Codex sign-in is already running. Finish it first."
            : "Another Antigravity account is being added. Try again.", true);
        else if (status == "cancelled") tell("The sign-in did not finish, so no account was added.", false);
        else if (status == "failed") tell($"Could not add the account: {Text(result, "reason")}", true);
        else if (status == "started") tell(AgySignIn, false);
    }

    private const string AgySignIn = "Sign in inside the Antigravity window that opens. Its browser window stays open: close it when you are done.";

    public Task CodexShortcutAsync(HarnessProfile account) => HarnessShortcutAsync("codex", account);

    public async Task HarnessShortcutAsync(string harness, HarnessProfile account)
    {
        if (await Call($"{harness}.shortcuts", new { profileId = account.Id }) is not { } result) return;
        if (Text(result, "status") == "done")
            tell($"Added shortcuts for {Label(harness)} '{account.Name}' on the Desktop and in the Start menu.", false);
        else tell($"Could not add the shortcut: {Text(result, "reason")}", true);
    }

    private static string Label(string harness) => harness == "codex" ? "Codex" : "Antigravity";

    private async Task Pick(JsonNode result)
    {
        if (result["pickNeeded"]!.GetValue<bool>() && ask(PickQuestion)) await Call("routing.openDefaultApps", new { });
    }

    private async Task<JsonNode?> Call(string method, object parameters)
    {
        if (await send(method, parameters) is not { } reply) return null;
        if (TrayHost.Failure(reply) is not { } message) return JsonNode.Parse(reply)!["result"];
        tell(message, true);
        return null;
    }

    private static string? Text(JsonNode node, string name) => node[name]?.GetValue<string>();
}
