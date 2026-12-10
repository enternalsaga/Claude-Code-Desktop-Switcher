using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>One value the registration would write; Current is null when it is not there.</summary>
public sealed record RouterChange(string Key, string Name, string Value, string? Current);

/// <summary>Status is "done", "skipped" (already so) or "not-in-plan".</summary>
public sealed record RouterApplied(string Key, string Name, string Status);

/// <summary>
/// Registers the switcher as a handler of claude:// links under HKCU and takes it back (Register- and Unregister-SignInRouter).
/// What Claude had registered is saved once, before the first change, in claude-handler-backup.json, shared with the PowerShell
/// app. <paramref name="command"/> must hold " -HandleLink ", which is how either app knows its own command and never saves it as
/// the original. <paramref name="linkHandler"/> asks Windows which ProgID really gets the links.
/// </summary>
public sealed class RouterRegistration
{
    private const string Ours = " -HandleLink ";
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly IUserRegistry _registry;
    private readonly Func<string> _command;
    private readonly Func<string?> _linkHandler;

    public RouterRegistration(IUserRegistry registry, RouterKeys keys, string switcherHome, string command, Func<string?> linkHandler)
        : this(registry, keys, switcherHome, () => command, linkHandler)
    {
        if (!command.Contains(Ours, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The router command must contain -HandleLink.", nameof(command));
    }

    /// <summary>For a router that outlives a change of the command (the cutover): it is asked each time.</summary>
    public RouterRegistration(IUserRegistry registry, RouterKeys keys, string switcherHome, Func<string> command, Func<string?> linkHandler)
    {
        (_registry, Keys, _command, _linkHandler) = (registry, keys, command, linkHandler);
        BackupPath = Path.Combine(switcherHome, "claude-handler-backup.json");
    }

    public RouterKeys Keys { get; }

    public string BackupPath { get; }

    /// <summary>The command of a switcher script (ClaudeSwitcher.ps1, SessionManager.ps1): a headless console host, so nothing flashes on screen.</summary>
    public static string PowerShellCommand(string launcherScript, string systemRoot, bool headless)
    {
        var shell = Path.Combine(systemRoot, @"System32\WindowsPowerShell\v1.0\powershell.exe");
        var run = $"-NoProfile -ExecutionPolicy Bypass -File \"{launcherScript}\" -HandleLink \"%1\"";
        return headless
            ? $"\"{Path.Combine(systemRoot, @"System32\conhost.exe")}\" --headless \"{shell}\" {run}"
            : $"\"{shell}\" -WindowStyle Hidden {run}";
    }

    /// <summary>
    /// Both entries point at this command. Claude rewrites the first on every start and a moved switcher changes the command:
    /// either makes this false.
    /// </summary>
    public bool IsRegistered()
    {
        var command = _command();
        return Same(_registry.GetValue(Keys.SchemeCommandKey, ""), command) && Same(_registry.GetValue(Keys.ProgIdCommandKey, ""), command);
    }

    /// <summary>The command under our own ProgID alone: whoever holds the claude:// scheme keeps it.</summary>
    public void RegisterProgId() => _registry.SetValue(Keys.ProgIdCommandKey, "", _command());

    /// <summary>Whether claude:// links reach the router at all.</summary>
    public bool IsChosen(bool msix)
    {
        var progId = _linkHandler();
        if (Same(progId, RouterKeys.ProgId)) return true;
        // the installer build claims nothing in a manifest: with no choice made the links follow the Classes key
        return !msix && (string.IsNullOrEmpty(progId) || Same(progId, RouterKeys.Scheme)) && IsRegistered();
    }

    /// <summary>The values that are not as they should be. Reads only.</summary>
    public List<RouterChange> Plan() => Wanted()
        .Select(w => new RouterChange(w.Key, w.Name, w.Value, _registry.GetValue(w.Key, w.Name)))
        .Where(c => c.Current is null || !string.Equals(c.Current, c.Value, StringComparison.Ordinal))
        .ToList();

    /// <summary>Writes the rows of a plan that are still needed; a row that is none of the router's values is refused.</summary>
    public List<RouterApplied> Apply(IReadOnlyList<RouterChange> plan)
    {
        var now = Plan();
        var wanted = Wanted().ToList();
        Backup();
        return plan.Select(row =>
        {
            var known = wanted.Any(w => Same(w.Key, row.Key) && Same(w.Name, row.Name) && w.Value == row.Value);
            if (!known) return new RouterApplied(row.Key, row.Name, "not-in-plan");
            if (!now.Any(c => Same(c.Key, row.Key) && Same(c.Name, row.Name))) return new RouterApplied(row.Key, row.Name, "skipped");
            _registry.SetValue(row.Key, row.Name, row.Value);
            return new RouterApplied(row.Key, row.Name, "done");
        }).ToList();
    }

    public void Register()
    {
        Backup();
        foreach (var (key, name, value) in Wanted()) _registry.SetValue(key, name, value);
    }

    private IEnumerable<(string Key, string Name, string Value)> Wanted()
    {
        // asked before the first write: it may depend on what is registered
        var command = _command();
        yield return (Keys.SchemeKey, "", $"URL:{RouterKeys.Scheme}");
        yield return (Keys.SchemeKey, "URL Protocol", "");
        yield return (Keys.SchemeCommandKey, "", command);
        // the same command under a ProgID of our own, which is what lets the user pick it in Settings > Default apps
        yield return (Keys.ProgIdKey, "", $"URL:{RouterKeys.Scheme}");
        yield return (Keys.ProgIdKey, "URL Protocol", "");
        yield return (Keys.ProgIdCommandKey, "", command);
        yield return ($@"{Keys.ProgIdKey}\Application", "ApplicationName", RouterKeys.DisplayName);
        yield return (Keys.Capability, "ApplicationName", RouterKeys.DisplayName);
        yield return (Keys.Capability, "ApplicationDescription", "Sends each Claude sign-in to the account that asked for it");
        yield return ($@"{Keys.Capability}\URLAssociations", RouterKeys.Scheme, RouterKeys.ProgId);
        yield return (Keys.AppList, RouterKeys.AppName, Keys.Capability);
    }

    // once, before the first change; the Store build can leave a bare key behind, so the two values are saved apart
    private void Backup()
    {
        if (File.Exists(BackupPath)) return;
        var existing = _registry.GetValue(Keys.SchemeCommandKey, "") ?? "";
        if (existing.Contains(Ours, StringComparison.OrdinalIgnoreCase)) return;
        var json = new JsonObject
        {
            ["Command"] = existing,
            ["KeyExisted"] = _registry.KeyExists(Keys.SchemeKey),
            ["Description"] = _registry.GetValue(Keys.SchemeKey, ""),
            ["UrlProtocol"] = _registry.GetValue(Keys.SchemeKey, "URL Protocol"),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(BackupPath)!);
        File.WriteAllText(BackupPath, json.ToJsonString(Indented), new UTF8Encoding(true));
    }

    /// <summary>Takes the registration back. Returns one line per thing done.</summary>
    public List<string> Unregister()
    {
        var done = new List<string>();
        var backup = ReadBackup();
        var command = backup?["Command"]?.ToString();
        var existed = backup?["KeyExisted"] is JsonValue e && e.TryGetValue<bool>(out var b) ? b : (bool?)null;
        if (!string.IsNullOrEmpty(command))
        {
            _registry.SetValue(Keys.SchemeCommandKey, "", command);
            done.Add("put back the claude:// handler Claude had registered");
        }
        else if ((_registry.GetValue(Keys.SchemeCommandKey, "") ?? "").Contains(Ours, StringComparison.OrdinalIgnoreCase))
        {
            // the whole key goes only when the backup says we made it
            if (existed == false) _registry.DeleteKey(Keys.SchemeKey);
            else RemoveOurCommand();
            done.Add("removed our claude:// handler; Claude registers its own the next time it starts");
        }
        if (existed == true && _registry.KeyExists(Keys.SchemeKey))
        {
            // a key that was there before gets its own two values back, including their absence
            Restore(backup!, "Description", "");
            Restore(backup!, "UrlProtocol", "URL Protocol");
        }
        if (File.Exists(BackupPath)) File.Delete(BackupPath);

        if (Same(_linkHandler(), RouterKeys.ProgId))
        {
            // only Settings can change that choice, and deleting the ProgID would leave claude:// pointing at nothing
            done.Add($"kept '{RouterKeys.DisplayName}': it is still your choice for claude:// links in Settings > Default apps. " +
                     "Links go straight to Default until you pick Claude there, then run -Revert again to remove it");
            return done;
        }
        if (RemoveOwnEntries()) done.Add($"removed '{RouterKeys.DisplayName}' from the apps Windows offers for claude:// links");
        return done;
    }

    private void RemoveOurCommand()
    {
        _registry.DeleteKey(Keys.SchemeCommandKey);
        foreach (var key in new[] { $@"{Keys.SchemeKey}\shell\open", $@"{Keys.SchemeKey}\shell" })
            if (_registry.KeyExists(key) && !_registry.HasContent(key)) _registry.DeleteKey(key);
    }

    private bool RemoveOwnEntries()
    {
        var removed = false;
        if (_registry.KeyExists(Keys.ProgIdKey)) { _registry.DeleteKey(Keys.ProgIdKey); removed = true; }
        if (_registry.KeyExists(Keys.Capability))
        {
            _registry.DeleteKey(Keys.Capability);
            removed = true;
            var parent = Keys.Capability[..Keys.Capability.LastIndexOf('\\')];
            if (_registry.KeyExists(parent) && !_registry.HasContent(parent)) _registry.DeleteKey(parent);
        }
        if (!string.IsNullOrEmpty(_registry.GetValue(Keys.AppList, RouterKeys.AppName)))
        {
            _registry.DeleteValue(Keys.AppList, RouterKeys.AppName);
            removed = true;
        }
        return removed;
    }

    private void Restore(JsonObject backup, string property, string name)
    {
        // a backup from before this was saved has no such property
        if (!backup.ContainsKey(property)) return;
        if (backup[property] is { } value) _registry.SetValue(Keys.SchemeKey, name, value.ToString());
        else _registry.DeleteValue(Keys.SchemeKey, name);
    }

    private JsonObject? ReadBackup()
    {
        try { return File.Exists(BackupPath) ? JsonNode.Parse(File.ReadAllText(BackupPath)) as JsonObject : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
