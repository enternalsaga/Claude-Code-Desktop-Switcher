namespace Switcher.Core;

public sealed record WorkingSession(string Id, string Title, string? Cwd, string? CliSessionId);

/// <summary>
/// The Code sessions working now (Get-ClaudeWorkingSessions): a record holds an open turn, turnOpenAt newer than lastTurnEdgeAt.
/// A turn opened more than <c>maxAge</c> ago is a leftover of a crash.
/// </summary>
public static class WorkingSessions
{
    private static readonly string[] TitleNames = ["title", "name", "summary", "customTitle", "displayName"];
    private static readonly string[] CwdNames = ["cwd", "originCwd", "workingDirectory"];

    public static List<WorkingSession> Find(string sessionRoot, IEnumerable<string>? excludeIds = null, TimeSpan? maxAge = null, DateTime? nowUtc = null)
    {
        var found = new List<WorkingSession>();
        if (!Directory.Exists(sessionRoot)) return found;
        var now = nowUtc ?? DateTime.UtcNow;
        var age = maxAge ?? TimeSpan.FromHours(12);
        var nowMs = new DateTimeOffset(now, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var excluded = new HashSet<string>(excludeIds ?? [], StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };

        // newest first: of a chat kept under two account folders only the newest record counts
        foreach (var file in new DirectoryInfo(sessionRoot).EnumerateFiles("local_*.json", options)
                     .Where(f => f.LastWriteTimeUtc > now - age).OrderByDescending(f => f.LastWriteTimeUtc))
        {
            var id = Path.GetFileNameWithoutExtension(file.Name);
            if (!seen.Add(id) || excluded.Contains(id)) continue;
            var head = ChatHead.Read(file.FullName);
            if (head?.Number("turnOpenAt") is not double open) continue;
            var edge = head.Number("lastTurnEdgeAt") ?? 0;
            if (open <= edge || nowMs - open > age.TotalMilliseconds) continue;
            found.Add(new WorkingSession(id, head.FirstValue(TitleNames) ?? id, head.FirstValue(CwdNames), head.FirstValue("cliSessionId")));
        }
        return found;
    }
}
