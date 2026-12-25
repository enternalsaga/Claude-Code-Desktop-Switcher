namespace Switcher.Core;

/// <summary>Is a profile's app open, and closing it before a write. Tests use a double: they never close a real app.</summary>
public interface IProfileState
{
    IdleResult Check(string profilePath);

    /// <summary>Quits the profile's app the normal way; false when it is still open afterwards.</summary>
    Task<bool> StopAsync(string profilePath, CancellationToken ct = default);
}

/// <summary>Stop-ChatOpsProfile: quit gracefully, then wait until the running map no longer holds the profile.</summary>
public sealed class ProfileState(ProfileGuard guard, System.Text.RegularExpressions.Regex desktopExe, string defaultProfilePath,
    GracefulQuit quit, TimeSpan? wait = null) : IProfileState
{
    public IdleResult Check(string profilePath) => guard.TestClaude(profilePath, desktopExe, defaultProfilePath);

    public async Task<bool> StopAsync(string profilePath, CancellationToken ct = default)
    {
        foreach (var pid in Check(profilePath).Pids) await quit.StopGracefullyAsync(pid, "claude", ct: ct).ConfigureAwait(false);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!Check(profilePath).Idle && watch.Elapsed < (wait ?? TimeSpan.FromSeconds(15)))
            await Task.Delay(300, ct).ConfigureAwait(false);
        return Check(profilePath).Idle;
    }
}

public sealed partial class ChatPipeline
{
    /// <summary>A chat as the steps planned so far leave it. Gone says why an earlier step consumed it.</summary>
    private sealed class SimChat
    {
        public required string Id { get; init; }
        public required string Title { get; set; }
        public string Parent { get; set; } = "";
        /// <summary>Claude Desktop does not show it, by the link an older SessionJanus wrote (<see cref="HiddenChats.OldLink"/>).</summary>
        public bool OldLink { get; set; }
        public double Activity { get; set; }
        /// <summary>The size of the record file as the list found it (UI-61).</summary>
        public long Bytes { get; set; }
        public string Cli { get; set; } = "";
        public IReadOnlyList<string> PreviousTitles { get; set; } = [];
        public bool Consumed { get; set; }
        public string Why { get; set; } = "merged";
        public DateTime Updated { get; init; }

        public SimChat Copy() => (SimChat)MemberwiseClone();
    }

    /// <summary>The chats of the profiles as the plan sees them, read from disk when first asked for.</summary>
    private sealed class World(IReadOnlyList<ChatProfile> all, CancellationToken ct)
    {
        private readonly Dictionary<string, Dictionary<string, SimChat>> _chats = new(Same);

        public IReadOnlyList<ChatProfile> All => all;

        public ChatProfile? Profile(string? id) => all.FirstOrDefault(p => Same.Equals(p.Id, id));

        public Dictionary<string, SimChat> Chats(ChatProfile profile)
        {
            if (_chats.TryGetValue(profile.Id, out var known)) return known;
            var chats = new Dictionary<string, SimChat>(Same);
            var sessions = CodeSessions.List(profile.SessionRoot, ct);
            var listed = sessions.Select(s => s.Id).ToHashSet(Same);
            foreach (var s in sessions)
            {
                var head = ChatHead.Read(s.File);
                chats[s.Id] = new SimChat
                {
                    Id = s.Id, Title = s.Title, Activity = s.Activity, Updated = s.UpdatedUtc, Bytes = SizeOf(s.File),
                    OldLink = s.OldLink,
                    Parent = ChatTree.Under(s.Id, s.DisplayParent, s.Parent, s.SpawnedFrom, listed),
                    Cli = head?.FirstValue("cliSessionId") ?? "", PreviousTitles = head?.PreviousTitles ?? [],
                };
            }
            return _chats[profile.Id] = chats;
        }

        // the length from the directory entry: the record is not read again
        private static long SizeOf(string file)
        {
            try { return new FileInfo(file).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
        }

        /// <summary>The ids above a chat, nearest first; records that already form a loop end it.</summary>
        public List<string> Above(Dictionary<string, SimChat> chats, string id)
        {
            var seen = new HashSet<string>(Same) { id };
            var above = new List<string>();
            for (var at = id; chats.TryGetValue(at, out var chat) && chats.ContainsKey(chat.Parent) && seen.Add(chat.Parent); at = chat.Parent)
                above.Add(chat.Parent);
            return above;
        }
    }

    /// <summary>The record files of a chat in a profile (an earlier copy can sit under a second account).</summary>
    private static List<string> Records(string sessionRoot, string chatId)
    {
        var found = new List<string>();
        if (!Directory.Exists(sessionRoot)) return found;
        foreach (var account in Folders(sessionRoot))
            foreach (var org in Folders(account))
            {
                var file = Path.Combine(org, chatId + ".json");
                if (File.Exists(file)) found.Add(file);
            }
        return found;
    }

    // a junction whose target is gone must not stop a write
    private static IEnumerable<string> Folders(string folder) => SafeScan.SubFolders(new DirectoryInfo(folder)).Select(d => d.FullName);
}
