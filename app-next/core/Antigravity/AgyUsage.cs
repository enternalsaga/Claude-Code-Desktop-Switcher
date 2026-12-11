using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Switcher.Core;

/// <summary>One group of models that share a quota; the Gemini one is the profile's own.</summary>
public sealed record AgyUsageGroup(string Name, bool Gemini, QuotaWindow? FiveHour, QuotaWindow? SevenDay);

/// <summary>The last good answer of "agy usage" for a profile, as it is kept on disk.</summary>
public sealed record AgyUsageReading(string CapturedAt, IReadOnlyList<AgyUsageGroup> Groups);

public sealed record AgyOutput(int ExitCode, string Text);

/// <summary>
/// The quota of an Antigravity account, asked of the agy CLI ("agy usage --json", which costs no quota) when the user asks
/// and never by itself. Its raw answer is not kept or logged, and no token or credential is read.
/// </summary>
public sealed class AgyUsage(Func<string?> find, Func<ProcessStartInfo, TimeSpan, AgyOutput> run, string folder)
{
    public const string SignInNote = "Sign in to the agy CLI for this account to see its quota";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const int Limit = 1 << 20;

    /// <summary>Where the last reading of a profile is kept; null for the IDE, whose account is not known.</summary>
    public string? CacheFile(AgyProfile profile) => profile.Kind == "app" ? Path.Combine(folder, profile.Id + ".json") : null;

    public QuotaProfile Quota(AgyProfile profile) => new(profile.Id, profile.Name, CacheFile: CacheFile(profile));

    /// <summary>The last good reading, or null.</summary>
    public static AgyUsageReading? Read(string? file)
    {
        if (file is null || !File.Exists(file)) return null;
        try
        {
            return JsonSerializer.Deserialize<AgyUsageReading>(File.ReadAllText(file), Json) is { CapturedAt: not null, Groups: not null } read
                ? read : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public void Forget(AgyProfile profile)
    {
        if (CacheFile(profile) is { } file && File.Exists(file)) File.Delete(file);
    }

    /// <summary>agy.exe of the real user: on the PATH, else where its installers put it.</summary>
    public static string? FindCli(string? path, string localAppData, string userProfile) => (path ?? "")
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(Path.IsPathFullyQualified)
        .Append(Path.Combine(localAppData, "agy", "bin"))
        .Append(Path.Combine(userProfile, ".local", "bin"))
        .Select(d => Path.Combine(d, "agy.exe"))
        .FirstOrDefault(File.Exists);

    /// <summary>The app of the computer as the user has it; an added account in its own user folder.</summary>
    public static ProcessStartInfo Info(string exe, AgyProfile profile)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = profile.IsolatedHome ?? System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile),
        };
        info.ArgumentList.Add("usage");
        info.ArgumentList.Add("--json");
        if (!profile.IsDefault)
            foreach (var (name, value) in AgyApp.Environment(profile))
                if (value is null) info.Environment.Remove(name);
                else info.Environment[name] = value;
        return info;
    }

    /// <summary>Runs it, both outputs drained at once; past the timeout its whole process tree is ended.</summary>
    public static AgyOutput Run(ProcessStartInfo info, TimeSpan timeout)
    {
        using var process = Process.Start(info) ?? throw new IOException("agy did not start.");
        process.StandardInput.Close();
        var output = Drain(process.StandardOutput);
        var errors = Drain(process.StandardError);
        if (process.WaitForExit(timeout) && Task.WaitAll([output, errors], TimeSpan.FromSeconds(2)))
            return new(process.ExitCode, output.Result);
        try { process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        throw new TimeoutException();
    }

    // what is past the limit is read and dropped, so that the child is never stuck on a full pipe
    private static async Task<string> Drain(StreamReader reader)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            if (text.Length < Limit) text.Append(buffer, 0, read);
        return text.ToString();
    }

    /// <summary>Asks agy and keeps a good answer. Null when it did, else why not; the kept reading then stays.</summary>
    public string? Refresh(AgyProfile profile, DateTime nowUtc)
    {
        if (CacheFile(profile) is not { } file) return "not available";
        try
        {
            if (profile.IsolatedHome is { } home)
            {
                AgyPaths.CheckIsolated(home);
                // without a sign-in of its own agy would start one; only whether the file is there is asked
                if (!File.Exists(Path.Combine(home, ".gemini", "antigravity-cli", "antigravity-oauth-token"))) return SignInNote;
            }
            if (find() is not { } exe) return "agy is not installed";
            var answer = run(Info(exe, profile), Timeout);
            if (Parse(answer.Text, out var refused) is not { } groups)
                return !refused && answer.ExitCode == 0 ? "agy gave an answer that could not be read"
                    : profile.IsDefault ? "agy could not read the quota. Check that the agy CLI is signed in." : SignInNote;
            var reading = new AgyUsageReading(nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture), groups);
            Directory.CreateDirectory(folder);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(reading, Json));
            File.Move(file + ".tmp", file, overwrite: true);
            return null;
        }
        catch (TimeoutException) { return "agy did not answer in time"; }
        catch (AgyException ex) { return ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return "the quota could not be read";
        }
    }

    // null without a good answer; refused when agy itself reported something else than success
    private static List<AgyUsageGroup>? Parse(string text, out bool refused)
    {
        refused = false;
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            refused = root.GetProperty("status").GetString() != "SUCCESS";
            if (refused) return null;
            var groups = new List<AgyUsageGroup>();
            foreach (var group in root.GetProperty("command").GetProperty("data").GetProperty("groups").EnumerateArray())
            {
                QuotaWindow? fiveHour = null, sevenDay = null;
                var gemini = false;
                foreach (var bucket in group.GetProperty("buckets").EnumerateArray())
                {
                    gemini |= bucket.GetProperty("id").GetString()!.StartsWith("gemini-", StringComparison.Ordinal);
                    var used = Math.Clamp((1 - bucket.GetProperty("remaining_fraction").GetDouble()) * 100, 0, 100);
                    var window = new QuotaWindow(used, bucket.TryGetProperty("reset_time", out var at) ? at.GetString() : null);
                    var kind = bucket.GetProperty("window").GetString();
                    if (kind == "5h") fiveHour = window;
                    else if (kind == "weekly") sevenDay = window;
                }
                groups.Add(new(group.GetProperty("name").GetString()!, gemini, fiveHour, sevenDay));
            }
            return groups.Any(g => g.Gemini) ? groups : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }
}
