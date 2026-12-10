using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>pending-sign-in.json: the profile whose sign-in is expected next, shared with the PowerShell app.</summary>
public sealed class PendingSignIn(string switcherHome, Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.Now);

    public string FilePath { get; } = Path.Combine(switcherHome, "pending-sign-in.json");

    public void Set(string profileId, int minutes = 15)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var json = new JsonObject { ["Profile"] = profileId, ["Expires"] = _now().AddMinutes(minutes).ToString("o", CultureInfo.InvariantCulture) };
        File.WriteAllText(FilePath, json.ToJsonString(), new UTF8Encoding(true));
    }

    public void Clear()
    {
        if (File.Exists(FilePath)) File.Delete(FilePath);
    }

    /// <summary>The profile id, or null. An expired or unreadable marker is removed.</summary>
    public string? Get()
    {
        if (!File.Exists(FilePath)) return null;
        try
        {
            var marker = JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject;
            var expires = DateTimeOffset.Parse(marker!["Expires"]!.GetValue<string>(), CultureInfo.InvariantCulture);
            if (expires >= _now()) return marker["Profile"]?.ToString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or
                                       ArgumentException or InvalidOperationException or NullReferenceException) { }
        try { Clear(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }
}

/// <summary>sign-in-router.log: one line per link. Logging never fails a sign-in.</summary>
public sealed class RouterLog(string switcherHome)
{
    public string FilePath { get; } = Path.Combine(switcherHome, "sign-in-router.log");

    public void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            // grows large only over years: start over past 100 KB
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 100 * 1024) File.Delete(FilePath);
            File.AppendAllText(FilePath, $"[{DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}] {message}\r\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
