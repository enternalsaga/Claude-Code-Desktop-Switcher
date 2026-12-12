using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>
/// Two profiles (A and B), a .claude home and an archive in a temp folder. The running apps and the launcher are doubles: no
/// real profile is quit or started.
/// </summary>
internal sealed class ChatPipelineFixture : IDisposable, IProfileState, IProfileLauncher
{
    public readonly TempFolder Temp = new();

    public ChatPipelineFixture()
    {
        foreach (var id in new[] { "A", "B" }) Directory.CreateDirectory(Store(id));
        Archive = Path.Combine(Temp.Path, "archive");
        Home = Path.Combine(Temp.Path, ".claude");
        Pipeline = Make(Archive);
    }

    public string Archive { get; }
    public string Home { get; }
    public ChatPipeline Pipeline { get; }

    public HashSet<string> Open { get; } = [];
    public HashSet<string> WillNotQuit { get; } = [];
    public List<string> Events { get; } = [];

    public ChatPipeline Make(string? archive, IProfileLauncher? launcher = null, TransferService? transfer = null) =>
        new(Profiles, Home, new SafeWriter(Path.Combine(Temp.Path, "switcher")), this, launcher ?? this, archive, transfer: transfer);

    public string Root(string profile) => Path.Combine(Temp.Path, profile, "claude-code-sessions");
    public string Store(string profile) => Path.Combine(Root(profile), $"account-{profile}", $"org-{profile}");

    private List<ChatProfile> Profiles() => new[] { "A", "B" }
        .Select(id => new ChatProfile(id, id, Path.Combine(Temp.Path, id), Root(id), Store(id))).ToList();

    /// <summary>A chat record and its transcript; the id is "local_" + name.</summary>
    public string Chat(string profile, string name, long activity, string? parent = null)
    {
        var cli = CliOf(name);
        var link = parent is null ? "" : $",\"spawnedFrom\":{{\"sessionId\":\"{parent}\",\"sideSession\":true,\"title\":\"\"}}";
        var id = "local_" + name;
        File.WriteAllText(Record(profile, id),
            $"{{\"sessionId\":\"{id}\",\"cliSessionId\":\"{cli}\",\"title\":\"{name}\",\"cwd\":\"D:\\\\p\",\"lastActivityAt\":{activity}{link}}}");
        Temp.Write($@".claude\projects\D--p\{cli}.jsonl",
            $"{{\"parentUuid\":null,\"uuid\":\"{name}-1\",\"type\":\"user\",\"sessionId\":\"{cli}\",\"message\":{{\"role\":\"user\",\"content\":\"{name}\"}}}}\n");
        return id;
    }

    public static string CliOf(string name) => new Guid(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(name))).ToString();

    public string Record(string profile, string id) => Path.Combine(Store(profile), id + ".json");

    /// <summary>The chat it is drawn under: "Nest under" when that one is listed, else who started it unless it was detached.</summary>
    public string ParentOf(string profile, string id)
    {
        var head = ChatHead.Read(Record(profile, id))!;
        if (head.FirstValue("displayParentSessionId") is { } placed && File.Exists(Record(profile, placed))) return placed;
        return head.Values.GetValueOrDefault("lineageDetached") is true ? "" : head.SpawnedFrom?.FirstValue("sessionId") ?? "";
    }

    public SortedDictionary<string, string> Files() => new(Directory.GetFiles(Temp.Path, "*", SearchOption.AllDirectories)
        .ToDictionary(f => f[Temp.Path.Length..], File.ReadAllText), StringComparer.Ordinal);

    public IdleResult Check(string profilePath) => Open.Contains(Path.GetFileName(profilePath))
        ? new IdleResult(false, [1], "running") : new IdleResult(true, [], "");

    public Task<bool> StopAsync(string profilePath, CancellationToken ct = default)
    {
        var id = Path.GetFileName(profilePath);
        Events.Add("stop " + id);
        if (WillNotQuit.Contains(id)) return Task.FromResult(false);
        Open.Remove(id);
        return Task.FromResult(true);
    }

    public Task<LaunchResult> LaunchAsync(string profileId, CancellationToken ct = default)
    {
        Events.Add("launch " + profileId);
        Open.Add(profileId);
        return Task.FromResult(new LaunchResult("started"));
    }

    public void Dispose() => Temp.Dispose();
}
