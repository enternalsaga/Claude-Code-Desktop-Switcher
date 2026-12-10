using System.Text.Json;
using System.Text.Json.Serialization;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Profile writes against what the PowerShell app does on the same seeded folders (tests\Golden\ProfileWrites).</summary>
public class ProfileWritesGoldenTests
{
    private static JsonElement Golden(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "ProfileWrites", name + ".json")));
        return doc.RootElement.Clone();
    }

    private static string? Text(JsonElement o, string name) => o.GetProperty(name).GetString();

    private static SortedDictionary<string, string> Labels(ProfileWritesFixture f) =>
        new(new ProfilesList(f.Paths, f.Settings, () => new Dictionary<string, int>()).Labels(), StringComparer.OrdinalIgnoreCase);

    // one run, as the export script makes it: each step builds on the one before
    [Fact]
    public void NamesLabelsTheMoveAndDeletes()
    {
        using var f = new ProfileWritesFixture();
        var seed = Golden("seed").EnumerateArray().Select(e => e.GetString()!).ToList();
        seed.ForEach(f.Seed);

        var labels = Golden("labels").EnumerateArray().Select(s =>
        {
            var id = Text(s, "id")!;
            var label = Text(s, "label");
            f.Writes.SetLabel(id, label);
            return new { id, label, labels = Labels(f) };
        }).ToList();
        ParityAssert.Golden("ProfileWrites", "labels", labels);

        var names = Golden("names").EnumerateArray().Select(c =>
        {
            var name = Text(c, "name")!;
            var except = Text(c, "except")!;
            return new { name, except, problem = f.Writes.NameProblem(name, except)?.Replace(f.Local, "~") };
        }).ToList();
        ParityAssert.Golden("ProfileWrites", "names", names);

        var next = new List<string> { f.Writes.NextAccountName() };
        Directory.CreateDirectory(f.At("ClaudeProfile-Account 2"));
        Directory.CreateDirectory(f.At(@"ClaudeProfiles\Account 3"));
        next.Add(f.Writes.NextAccountName());
        Directory.Delete(f.At("ClaudeProfile-Account 2"));
        Directory.Delete(f.At(@"ClaudeProfiles\Account 3"));
        ParityAssert.Golden("ProfileWrites", "next", next);

        f.Running.Add(f.At(@"ClaudeProfiles\Running"));
        f.Writes.MoveLegacy();
        var log = f.Log.Select(l => l.Replace(f.Local, "~")).Order(StringComparer.OrdinalIgnoreCase);
        ParityAssert.Golden("ProfileWrites", "moved", new { tree = f.Tree(), log });

        f.Running.Clear();
        f.Running.Add(f.At("ClaudeProfile-Busy"));
        var cases = Golden("removed").GetProperty("cases").EnumerateArray().Select(c => Text(c, "id")!).Select(id =>
        {
            var plan = f.Writes.PlanRemove(id);
            var result = plan.Status == "would-do" ? f.Writes.Apply(plan) : plan;
            return new { id, problem = result.Status == "done" ? null : result.Reason, labels = Labels(f) };
        }).ToList();
        ParityAssert.Golden("ProfileWrites", "removed", new { cases, tree = f.Tree() });
    }
}
