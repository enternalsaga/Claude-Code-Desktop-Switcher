using System.Text.Json.Nodes;

namespace Switcher;

/// <summary>
/// The tray rows that write (Invoke-AddAccount, Switch-SignInRouting, the startup shortcut). Each is a call or two of the
/// bridge, so the write gate decides it exactly as it does for the page.
/// </summary>
/// <param name="send">A bridge method and its parameters; the reply of the dispatcher, or null before it is there.</param>
/// <param name="ask">A yes or no question.</param>
/// <param name="tell">A message; true for a warning.</param>
public sealed class TrayActions(Func<string, object, Task<string?>> send, Func<string, bool> ask, Action<string, bool> tell)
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
