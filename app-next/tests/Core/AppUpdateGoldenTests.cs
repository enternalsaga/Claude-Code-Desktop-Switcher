using System.Text.Json;
using System.Text.RegularExpressions;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>App update against what the PowerShell app answers (tests\Golden\AppUpdate).</summary>
public class AppUpdateGoldenTests
{
    private static JsonElement Golden(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "AppUpdate", name + ".json")));
        return doc.RootElement.Clone();
    }

    private static string? Text(JsonElement o, string name) => o.GetProperty(name).GetString();
    private static string[] Texts(JsonElement o, string name) => o.GetProperty(name).EnumerateArray().Select(e => e.GetString()!).ToArray();

    private sealed record Spec(string? Claude, string? Codex, string[] Agy)
    {
        public AppVersionSnapshot Snapshot() => new(new(Claude is null ? null : "Msix", Claude, Claude is null ? null : @"C:\c\Claude.exe"), Codex,
            Agy.Select(a => a.Split('=')).Select(p => new AntigravityVersion(p[0], p[1])).ToList());
    }

    private static Spec ReadSpec(JsonElement e) => new(Text(e, "claude"), Text(e, "codex"), Texts(e, "agy"));

    [Fact]
    public void VersionChanges()
    {
        var golden = Golden("versions");
        var old = ReadSpec(golden.GetProperty("old"));
        var saved = old.Snapshot().ToJson();
        var cases = golden.GetProperty("cases").EnumerateArray().Select(c => ReadSpec(c.GetProperty("new")))
            .Select(spec => new { @new = spec, changes = AppVersions.Compare(saved, spec.Snapshot()) }).ToList();
        ParityAssert.Golden("AppUpdate", "versions", new { old, cases });
    }

    private sealed class Listed(IReadOnlyList<ProcessInfo> list) : IProcessSource
    {
        public IReadOnlyList<ProcessInfo> Find(string? exeName) => list;
    }

    [Fact]
    public void StaleProcessesOfAProfile()
    {
        var golden = Golden("processes");
        var processes = golden.GetProperty("processes").EnumerateArray().Select(p => new
        {
            id = p.GetProperty("id").GetInt32(), parent = p.GetProperty("parent").GetInt32(), commandLine = Text(p, "commandLine"), path = Text(p, "path"),
        }).ToList();
        var source = new Listed(processes.Select(p => new ProcessInfo(p.id, p.parent, p.commandLine, p.path)).ToList());
        var cases = golden.GetProperty("cases").EnumerateArray().Select(c => (Path: Text(c, "path")!, IsDefault: c.GetProperty("isDefault").GetBoolean())).Select(c =>
        {
            var profile = new ProfileListItem("x", "x", c.Path, c.IsDefault, null, null);
            var asked = new List<int>();
            var stale = new StaleProcesses(source, new Regex(@"^C:\\app\\"), ids => { asked.AddRange(ids); return false; }).Find(profile).Select(p => p.Id);
            var withWindow = new StaleProcesses(source, new Regex(@"^C:\\app\\"), _ => true).Find(profile).Count;
            return new { path = c.Path, isDefault = c.IsDefault, stale = stale.ToList(), asked, withWindow };
        }).Select(r => new { r.path, r.isDefault, r.asked, r.stale, r.withWindow }).ToList();
        ParityAssert.Golden("AppUpdate", "processes", new { processes, cases });
    }

    private sealed class Silent : IAppControl
    {
        public Task<string> StopAsync(int pid, string expectedName, CancellationToken ct = default) => Task.FromResult("graceful");
        public Task LaunchAsync(string profilePath, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task TheReopenFileStepByStep()
    {
        using var temp = new TempFolder();
        var reopen = new UpdateReopen(temp.Path, @"D:\roam\Claude");
        var t0 = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var actual = new List<object>();
        foreach (var step in Golden("reopen").EnumerateArray())
        {
            var op = Text(step, "op")!;
            var minutes = step.GetProperty("minutes").GetDouble();
            var version = Text(step, "version")!;
            var list = Texts(step, "list");
            var now = t0.AddMinutes(minutes);
            List<string> result = [];
            if (op == "save") reopen.Save(list, version, now);
            else if (op == "toReopen") result = reopen.ToReopen(now, version);
            else result = await reopen.ReopenAsync(now, version, () => list, new Silent());
            var s = reopen.Read();
            var state = File.Exists(reopen.FilePath) ? new { savedAt = s.SavedAt, version = s.Version, profiles = s.Profiles, reopened = s.Reopened } : null;
            actual.Add(new { op, minutes, version, list, result, state });
        }
        ParityAssert.Golden("AppUpdate", "reopen", actual);
    }

    [Fact]
    public void UpdaterMarkers()
    {
        using var temp = new TempFolder();
        var actual = Golden("markers").EnumerateArray().Select(c => Text(c, "config")!).Select(config =>
        {
            temp.Write(@"marker\config.json", config);
            var marker = UpdateReopen.Marker(Path.Combine(temp.Path, "marker"));
            return new { config, marked = marker is not null, from = marker?.From };
        }).ToList();
        ParityAssert.Golden("AppUpdate", "markers", actual);
    }
}
