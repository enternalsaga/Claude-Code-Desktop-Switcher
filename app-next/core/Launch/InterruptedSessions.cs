using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>What the notice of one profile names after the switcher restarted it.</summary>
public sealed record InterruptedNotice(string ProfileId, string ProfileName, IReadOnlyList<string> Titles);

/// <summary>
/// The Code sessions that were working when the switcher restarted a profile, kept in .switcher\interrupted until the notice
/// has been shown. The file is shared with the PowerShell app.
/// </summary>
public sealed class InterruptedSessions(string switcherHome)
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Folder => Path.Combine(switcherHome, "interrupted");

    public string FileFor(string profileId) => Path.Combine(Folder, Regex.Replace(profileId, "[^A-Za-z0-9._-]", "_") + ".json");

    /// <summary>Written just before a restart; without a working session there is no file.</summary>
    public void Save(string profileId, string profileName, IReadOnlyList<WorkingSession> sessions)
    {
        var file = FileFor(profileId);
        if (sessions.Count == 0)
        {
            if (File.Exists(file)) File.Delete(file); // Delete throws when the folder is not there
            return;
        }
        Directory.CreateDirectory(Folder);
        var doc = new JsonObject
        {
            ["profileId"] = profileId,
            ["profileName"] = profileName,
            ["savedAt"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["sessions"] = new JsonArray([.. sessions.Select(s => (JsonNode)new JsonObject
                { ["id"] = s.Id, ["title"] = s.Title, ["cwd"] = s.Cwd, ["cliSessionId"] = s.CliSessionId })]),
        };
        File.WriteAllText(file, doc.ToJsonString(Indented), new UTF8Encoding(false));
    }

    /// <summary>The notice for one profile, once: its file is deleted. Null when there is nothing to name.</summary>
    public InterruptedNotice? Take(string profileId, string profileName)
    {
        var file = FileFor(profileId);
        if (!File.Exists(file)) return null;
        var titles = new List<string>();
        try
        {
            if (JsonNode.Parse(File.ReadAllText(file))?["sessions"] is JsonArray sessions)
                titles = [.. sessions.Select(s => s?["title"]?.ToString() ?? "").Where(t => t.Length > 0)];
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { }
        TryDelete(file);
        return titles.Count == 0 ? null : new InterruptedNotice(profileId, profileName, titles);
    }

    /// <summary>At start-up: the notices never shown. A file of a profile that is gone is dropped.</summary>
    public List<InterruptedNotice> TakePending(IReadOnlyList<ProfileListItem> profiles)
    {
        var notices = new List<InterruptedNotice>();
        if (!Directory.Exists(Folder)) return notices;
        foreach (var file in Directory.GetFiles(Folder, "*.json"))
        {
            var profile = profiles.FirstOrDefault(p => FileFor(p.Id).Equals(file, StringComparison.OrdinalIgnoreCase));
            if (profile is null) TryDelete(file);
            else if (Take(profile.Id, profile.Name) is { } notice) notices.Add(notice);
        }
        return notices;
    }

    /// <summary>
    /// Restarts the profile, with what was working there saved first. <paramref name="excludeIds"/> are chats just copied in.
    /// When it did not quit or start again, nothing was interrupted and nothing is kept.
    /// </summary>
    public async Task<RestartResult> RestartAsync(ProfileLauncher launcher, ProfileListItem profile, string sessionRoot, int pid,
        IEnumerable<string>? excludeIds = null, CancellationToken ct = default)
    {
        Save(profile.Id, profile.Name, WorkingSessions.Find(sessionRoot, excludeIds));
        var result = await launcher.RestartAsync(profile.Id, pid, ct).ConfigureAwait(false);
        if (result.Status == "failed") Save(profile.Id, profile.Name, []);
        return result;
    }

    /// <summary>The question before a restart that lists chats moved or pulled in: it names what the restart stops.</summary>
    public static string RestartPrompt(string profileName, int count, string verb, IReadOnlyList<WorkingSession> working)
    {
        var now = working.Count > 0
            ? "these Code sessions that are working now: " + string.Join(", ", working.Select(w => w.Title))
            : "no Code session (none is working now)";
        return $"'{profileName}' must restart to list {count} {verb} chat(s). Restarting stops {now}. Save or finish what you need first.\n\nRestart now?";
    }

    public static string NoticeText(string profileName, IEnumerable<string> titles, string quitMode)
    {
        var names = string.Join(", ", titles);
        return quitMode == GracefulQuit.Forced
            ? $"These sessions were working when '{profileName}' had to be forced to quit: {names}. Claude cannot resume them by itself: click Try again in each.\n\nOpen '{profileName}' now?"
            : $"These sessions were working when '{profileName}' restarted: {names}. Claude resumes them when it opens; one that was waiting for your approval shows Try again.\n\nOpen '{profileName}' now?";
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
