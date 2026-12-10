using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The pure decisions of the Storage writes against what the PowerShell functions give.</summary>
public sealed class StorageGoldenTests
{
    private static JsonNode Read(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "StorageWrites", name + ".json")))!;

    private static string Text(JsonNode node, string name) => node[name]!.GetValue<string>();

    [Fact]
    public void PathsCliAndRestoreShapesAreDecidedAsInPowerShell()
    {
        string?[] roots = [@"C:\data\projects", @"C:\data\profiles\"];
        foreach (var row in Read("allowed").AsArray())
            Assert.True(row!["ok"]!.GetValue<bool>() == StorageGuard.PathAllowed(Text(row, "path"), roots), Text(row, "path"));
        foreach (var row in Read("cli").AsArray())
            Assert.Equal(Text(row!, "reason"), StorageGuard.CliBlockReason(Text(row!, "cwd"), row!["cli"]!.AsArray().Select(c => c!.GetValue<string>()).ToList()));
        foreach (var row in Read("shapes").AsArray())
            Assert.True(row!["ok"]!.GetValue<bool>() == StorageRestore.ShapeOk(Text(row, "role"), Text(row, "rel"), "11111111-2222-3333-4444-555555555555"),
                $"{Text(row, "role")} {Text(row, "rel")}");
        foreach (var row in Read("moved").AsArray())
            Assert.Equal(Text(row!, "to"), StorageRestore.MapPath(Text(row!, "path"), new Dictionary<string, string> { [@"D:\Old\"] = @"E:\New" }));
    }

    [Fact]
    public void BigOutputsAreCutAsInPowerShell()
    {
        var golden = Read("trim");
        var text = new string('a', 3000) + new string('b', 20000) + new string('c', 2000);
        Assert.Equal((Text(golden, "text"), true), TrimCut.Text(text, "claude:abc"));
        Assert.False(TrimCut.Text(new string('x', 16384), "claude:abc").Cut);

        var claude = TrimCut.ClaudeLine(Text(golden, "claudeIn"), "claude:abc")!.Value;
        Assert.Equal(golden["claudeItems"]!.GetValue<int>(), claude.Items);
        Assert.True(JsonNode.DeepEquals(golden["claudeOut"], JsonNode.Parse(claude.Line)), claude.Line[..200]);
        var codex = TrimCut.CodexLine(Text(golden, "codexIn"), "codex:abc")!.Value;
        Assert.True(JsonNode.DeepEquals(golden["codexOut"], JsonNode.Parse(codex.Line)), codex.Line[..200]);
    }
}
