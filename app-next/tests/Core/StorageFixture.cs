using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>
/// Claude sessions, profiles, a store and a "Drive" in a temp folder. The machine is a double: nothing is sent to the real
/// Recycle Bin, no real drive is asked about and no program is run.
/// </summary>
internal sealed class StorageFixture : IDisposable
{
    public const string Id = "11111111-2222-3333-4444-555555555555", Machine = "aaaaaaaa-0000-4000-8000-000000000001";
    public readonly TempFolder Temp = new();
    public readonly List<string> Recycled = [];
    public StorageVolume Bin = new(DriveType.Fixed, false, 0, 1000);
    public DateTimeOffset Now = DateTimeOffset.UtcNow.AddDays(1);

    public string In(params string[] parts) => Path.Combine([Temp.Path, .. parts]);
    public string Projects => In(".claude", "projects");
    public string SessionRoot => In("Work", "claude-code-sessions");
    public string Store => In("store");
    public string Drive => In("drive");
    public string Work => In("scratch");
    public string Transcript => Path.Combine(Projects, "D--p", Id + ".jsonl");
    public string ToolFile => Path.Combine(Projects, "D--p", Id, "tool-results", "big.txt");
    public string Meta => Path.Combine(SessionRoot, "acc", "org", "local_1.json");

    public StorageRoots Roots => new(Projects, [new("Work", "Work", SessionRoot, true)], [], []);
    public StorageMachine Probes => new(_ => false, _ => Bin, path =>
    {
        Recycled.Add(path);
        File.Delete(path);
    }, Clock: () => Now);

    public StorageSession Session()
    {
        Temp.Write(@".claude\projects\D--p\" + Id + ".jsonl",
            """{"type":"user","message":{"role":"user","content":"Fix the build."}}""" + "\n" +
            """{"type":"assistant","message":{"role":"assistant","content":[{"type":"tool_use","id":"t1","name":"Bash","input":{"command":"make"}}]}}""" + "\n" +
            "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"t1\",\"content\":\"" + new string('z', 20000) + "\"}]}}\n");
        Temp.Write($@".claude\projects\D--p\{Id}\tool-results\big.txt", new string('y', 20000));
        Temp.Write(@"Work\claude-code-sessions\acc\org\local_1.json", """{"sessionId":"local_1","cwd":"D:\\p"}""");
        StoragePart[] parts =
        [
            new("transcript", Transcript, "file", new FileInfo(Transcript).Length),
            new("cli-dir", Path.Combine(Projects, "D--p", Id), "dir", 20000),
            new("profile-meta", Meta, "file", new FileInfo(Meta).Length, ProfileId: "Work"),
        ];
        return new("claude:" + Id, "claude", Id, "Fix the build", @"D:\p", null, parts.Sum(p => p.Bytes), parts, [new("Work", "Work")],
            new StorageFlags(Trimmable: true));
    }

    public SortedDictionary<string, string> Files() => new(new[] { In(".claude"), In("Work") }.Where(Directory.Exists)
        .SelectMany(d => Directory.GetFiles(d, "*", SearchOption.AllDirectories))
        .ToDictionary(f => f[Temp.Path.Length..], File.ReadAllText), StringComparer.Ordinal);

    public void Dispose() => Temp.Dispose();
}
