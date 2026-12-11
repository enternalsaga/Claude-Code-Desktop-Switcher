using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>The identity of Claude Code's sign-in, and nothing else of its settings file.</summary>
public sealed record ClaudeCodeAccount(string Uuid, string? Email, string? Name)
{
    /// <summary>What is shown: the email, else the name.</summary>
    public string? Text => Email is { Length: > 0 } ? Email : Name is { Length: > 0 } ? Name : null;
}

/// <summary>
/// Who a profile is signed in as (UI-31), from what the apps store for display. Read only, no network call, no process.
/// No token, cookie or credential file is read, and nothing here is logged. Null when it cannot be told.
/// </summary>
public static partial class ProfileAccounts
{
    private const string UserStatus = "antigravityUnifiedStateSync.userStatus";
    private const string Remembered = "ClaudeAccounts";
    private static readonly object Remembering = new();

    /// <summary>The oauthAccount of ~/.claude.json. The file also holds settings with secrets: only these three keys are taken.</summary>
    public static ClaudeCodeAccount? ClaudeCode(string settingsFile)
    {
        try
        {
            // the CLI writes this file often
            using var stream = new FileStream(settingsFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty("oauthAccount", out var account) || account.ValueKind != JsonValueKind.Object) return null;
            string? Text(string key) => account.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            return Text("accountUuid") is { Length: > 0 } uuid ? new(uuid, Text("emailAddress"), Text("displayName")) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// The accounts Claude Code has been signed in to, by uuid, so that a profile stays named after the CLI moved on. Kept in the
    /// switcher's settings as email and displayName only; the account the CLI is on now wins and is written when it changed.
    /// </summary>
    /// <param name="write">False while the old switcher runs: nothing is saved then.</param>
    public static IReadOnlyDictionary<string, ClaudeCodeAccount> Remember(SettingsStore settings, ClaudeCodeAccount? cli, bool write)
    {
        lock (Remembering)
        {
            var saved = settings.Get(Remembered) as JsonObject ?? [];
            var known = new Dictionary<string, ClaudeCodeAccount>(StringComparer.OrdinalIgnoreCase);
            string? Text(JsonNode? entry, string key) => (entry as JsonObject)?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            foreach (var (uuid, entry) in saved) known[uuid] = new(uuid, Text(entry, "email"), Text(entry, "displayName"));
            if (cli?.Text is null) return known;

            var changed = !known.TryGetValue(cli.Uuid, out var before) || before.Email != cli.Email || before.Name != cli.Name;
            known[cli.Uuid] = cli;
            if (!write || !changed) return known;
            saved[cli.Uuid] = new JsonObject { ["email"] = cli.Email, ["displayName"] = cli.Name };
            try { settings.Set(Remembered, saved); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the next refresh tries again
            return known;
        }
    }

    /// <summary>
    /// A Desktop profile stores its account's uuid (a folder of its chats) but no address, so it is named only once Claude
    /// Code has been signed in to the same account. The account is the one of the newest chat: older ones stay behind.
    /// </summary>
    public static string? ClaudeProfile(string? sessionRoot, IReadOnlyDictionary<string, ClaudeCodeAccount> known)
    {
        if (known.Count == 0 || sessionRoot is null || !Directory.Exists(sessionRoot)) return null;
        try
        {
            var current = new DirectoryInfo(sessionRoot).EnumerateDirectories()
                // a junction whose target is gone cannot be listed
                .Select(account => (account.Name, Newest: account.EnumerateDirectories()
                    .Where(org => org.LinkTarget is not { } target || Directory.Exists(target))
                    .SelectMany(org => org.EnumerateFiles("local_*.json")).Select(f => f.LastWriteTimeUtc).DefaultIfEmpty().Max()))
                .Where(a => a.Newest != default)
                .OrderByDescending(a => a.Newest)
                .Select(a => a.Name)
                .FirstOrDefault();
            return current is not null && known.TryGetValue(current, out var account) ? account.Text : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex("""^\s*model_provider\s*=\s*["']([^"']*)["']""")]
    private static partial Regex ModelProvider();

    /// <summary>
    /// "API key" when config.toml names a provider other than OpenAI. auth.json is not opened and Codex is not started, so a
    /// ChatGPT sign-in is not named.
    /// </summary>
    public static string? Codex(string codexHome)
    {
        var config = Path.Combine(codexHome, "config.toml");
        if (!File.Exists(config)) return null;
        try
        {
            // the root keys end at the first table
            var provider = File.ReadLines(config).TakeWhile(l => !l.TrimStart().StartsWith('['))
                .Select(l => ModelProvider().Match(l)).FirstOrDefault(m => m.Success)?.Groups[1].Value;
            return provider is null or "openai" ? null : "API key";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The email, else the name, of the app's userStatus. One row is asked for by its key; the token row never is.</summary>
    public static string? Antigravity(string? userDataDir)
    {
        if (userDataDir is null) return null;
        var database = Path.Combine(userDataDir, "User", "globalStorage", "state.vscdb");
        if (!File.Exists(database)) return null;
        try
        {
            // read in place: a snapshot copy of this file would copy the token with it
            using var reader = new SqliteReader(database);
            reader.Query("PRAGMA busy_timeout=500");
            var value = reader.Query($"select value from ItemTable where key = '{UserStatus}'").FirstOrDefault()?["value"];
            var text = value is byte[] bytes ? Encoding.UTF8.GetString(bytes) : value as string;
            if (text is null) return null;
            // base64 of {1: {2: {1: base64 of the status}}}; in the status, 3 is the name and 7 the email
            var wrapped = AgyProto.Field(Convert.FromBase64String(text), 1, 2, 1);
            if (wrapped is null) return null;
            var status = Convert.FromBase64String(Encoding.UTF8.GetString(wrapped));
            return Field(status, 7) ?? Field(status, 3);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { return null; }
    }

    private static string? Field(byte[] message, int number) =>
        AgyProto.Field(message, number) is { Length: > 0 } bytes ? Encoding.UTF8.GetString(bytes) : null;
}
