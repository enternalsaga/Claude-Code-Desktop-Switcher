using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The bundle and its parts. Fake secrets only; every file is in a temp folder.</summary>
public sealed class BundleTests : IDisposable
{
    private static readonly JsonSerializerOptions Web = JsonSerializerOptions.Web;
    private readonly TempFolder tmp = new();

    public void Dispose() => tmp.Dispose();

    private string At(string relative) => Path.Combine(tmp.Path, relative);

    private static JsonElement Golden(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "Bundle", name + ".json"))).RootElement;

    private static string? Str(JsonElement o, string name) => o.GetProperty(name).GetString();

    [Fact]
    public void Redaction_matches_PowerShell()
    {
        var cases = Golden("secrets").EnumerateArray().ToList();
        var got = cases.Select(c =>
        {
            var parts = c.GetProperty("parts").EnumerateArray().Select(p => p.GetString()!).ToArray();
            var scan = SecretScan.Scan(string.Concat(parts));
            return new { parts, text = scan.Text, count = scan.Count };
        }).ToList();
        ParityAssert.Golden("Bundle", "secrets", got);
    }

    [Fact]
    public void Handoff_markdown_matches_PowerShell()
    {
        var entries = Golden("handoff").GetProperty("entries").Deserialize<List<TranscriptEntry>>(Web)!;
        var title = Str(Golden("bundle"), "content")!;
        ParityAssert.Golden("Bundle", "handoff", new
        {
            entries = entries.Select(e => new { role = e.Role, text = e.Text, tool = e.Tool }),
            full = HandoffMarkdown.Create(entries, "claude", title, @"C:\proj", "feature/x", ["task.md", "plan.md"]),
            kept = HandoffMarkdown.Create(entries, "claude", "t", keepTurns: 2),
            empty = HandoffMarkdown.Create([], "codex", "Empty"),
        });
    }

    [Fact]
    public void Cwd_refs_match_PowerShell()
    {
        var roots = new Dictionary<string, string> { ["AI_Software"] = @"H:\AI_Software", ["Proj"] = @"H:\AI_Software\Switcher", ["Docs"] = @"C:\Users\x\Docs\" };
        ParityAssert.Golden("Bundle", "cwdFrom", Golden("cwdFrom").EnumerateArray().Select(c =>
        {
            var r = CwdRefs.From(Str(c, "path")!, roots);
            return new { path = Str(c, "path"), absolute = r.Absolute, root = r.Root, relative = r.Relative };
        }));
        var target = new Dictionary<string, string> { ["AI_Software"] = @"E:\Work", ["Docs"] = @"D:\Documents" };
        ParityAssert.Golden("Bundle", "cwdResolve", Golden("cwdResolve").EnumerateArray().Select(c => new
        {
            absolute = Str(c, "absolute"), root = Str(c, "root"), relative = Str(c, "relative"),
            resolved = CwdRefs.Resolve(new CwdRef(Str(c, "absolute"), Str(c, "root"), Str(c, "relative")), target),
        }));
    }

    [Fact]
    public void A_bundle_has_the_manifest_PowerShell_writes_and_reads_back()
    {
        var golden = Golden("bundle");
        var content = Str(golden, "content")!;
        var files = golden.GetProperty("names").EnumerateArray().Select(n => new BundleInput("native", n.GetString()!, Content: $"{content} {n.GetString()}")).ToList();
        var source = new JsonObject
        {
            ["harness"] = "claude", ["chatId"] = "abc", ["title"] = "key sk-" + "ant-TEST" + new string('A', 30),
            ["cwd"] = new JsonObject { ["absolute"] = @"C:\proj", ["root"] = null, ["relative"] = null },
        };

        var made = HarnessBundle.Create(At(@"out\a.zip"), source, files);
        ParityAssert.Golden("Bundle", "bundle", new
        {
            names = files.Select(f => f.Path), content, chatKey = made.ChatKey, title = made.Source["title"]!.ToString(),
            files = made.Files, contentSha256 = made.Lineage.ContentSha256,
        });
        Assert.StartsWith("key sk-ant", source["title"]!.ToString());   // the caller's object is not changed

        var read = HarnessBundle.Read(At(@"out\a.zip"), At("extract"));
        Assert.Equal(made.BundleId, read.BundleId);
        Assert.Equal(made.Files, read.Files);
        Assert.Equal($"{content} native/ab.json", File.ReadAllText(At(@"extract\native\ab.json")));
        Assert.False(Directory.Exists(At("extract.part")));
        Assert.StartsWith("Extract target exists", Assert.Throws<BundleException>(() => HarnessBundle.Read(At(@"out\a.zip"), At("extract"))).Message);
        Directory.CreateDirectory(At("empty"));
        HarnessBundle.Read(At(@"out\a.zip"), At("empty"));
        Assert.True(File.Exists(At(@"empty\transcript.md")));
    }

    [Fact]
    public void A_failed_or_oversized_bundle_writes_nothing()
    {
        var source = new JsonObject { ["harness"] = "claude", ["chatId"] = "z" };
        Assert.ThrowsAny<IOException>(() => HarnessBundle.Create(At("a.zip"), source,
            [new("transcript", "transcript.md", Content: "ok"), new("native", "native/x.bin", At("no-such-file"))]));
        Assert.Contains("bundle-too-large", Assert.Throws<BundleException>(() =>
            HarnessBundle.Create(At("b.zip"), source, [new("transcript", "t.md", Content: new string('z', 2000))], maxBytes: 1000)).Message);
        Assert.Contains("Unsafe bundle entry name", Assert.Throws<BundleException>(() =>
            HarnessBundle.Create(At("c.zip"), source, [new("native", @"native\..\x", Content: "x")])).Message);
        Assert.Empty(Directory.GetFiles(tmp.Path));
    }

    private const string Head = """{"format":"harness-bundle","version":1,"bundleId":"b","chatKey":"claude:a","source":{},"files":[FILES],"lineage":{},"redaction":null,"encryption":null}""";
    private const string ShaOfA = "ca978112ca1bbdcafac231b39a23dc4da786eff8147c4e72b9807785afee48bb";

    private static string Listing(params (string Path, long Size)[] files) =>
        Head.Replace("FILES", string.Join(',', files.Select(f => $$"""{"role":"native","path":"{{f.Path}}","size":{{f.Size}},"sha256":"{{ShaOfA}}"}""")));

    private string Forge(params (string Name, string Text)[] entries)
    {
        var path = At($"{Guid.NewGuid():N}.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open());
            writer.Write(text);
        }
        return path;
    }

    private void Refused(string reason, string zip, BundleLimits? limits = null)
    {
        var to = At($"x{Guid.NewGuid():N}");
        Assert.Contains(reason, Assert.Throws<BundleException>(() => HarnessBundle.Read(zip, to, limits)).Message);
        Assert.False(Directory.Exists(to) || Directory.Exists(to + ".part"));
    }

    [Fact]
    public void A_hostile_bundle_is_refused_and_leaves_nothing()
    {
        var none = Listing();
        var one = Listing(("native/a.txt", 1));
        Refused("Unknown bundle format", Forge(("manifest.json", none.Replace("harness-bundle", "other"))));
        Refused("Unsupported bundle version", Forge(("manifest.json", none.Replace("\"version\":1", "\"version\":2"))));
        Refused("Bad manifest.json", Forge(("manifest.json", "{")));
        Refused("Unsafe entry", Forge(("manifest.json", none), ("../evil.txt", "x")));
        Refused("Unsafe entry", Forge(("manifest.json", none), ("C:/evil.txt", "x")));
        Refused("not listed", Forge(("manifest.json", none), ("native/extra.txt", "x")));
        Refused("no manifest.json", Forge(("native/a.txt", "x")));
        Refused("Duplicate entry", Forge(("manifest.json", none), ("manifest.json", none)));
        Refused("missing from bundle", Forge(("manifest.json", one)));
        Refused("Size mismatch", Forge(("manifest.json", Listing(("native/a.txt", 9))), ("native/a.txt", "a")));
        Refused("larger than allowed", Forge(("manifest.json", one), ("native/a.txt", new string('a', 5000))));
        // a bad second entry must not leave the first behind
        Refused("sha256 mismatch", Forge(("manifest.json", Listing(("native/a.txt", 1), ("native/b.txt", 1))), ("native/a.txt", "a"), ("native/b.txt", "b")));
        Refused("compresses suspiciously", Forge(("manifest.json", Listing(("native/z.bin", 4 << 20))), ("native/z.bin", new string('\0', 4 << 20))));
        Refused("more than 2 entries", Forge(("manifest.json", none), ("native/1", "x"), ("native/2", "x")), new BundleLimits(MaxEntries: 2));
        Refused("larger than allowed", Forge(("manifest.json", none)), new BundleLimits(MaxManifestBytes: 10));
        Refused("larger than allowed", Forge(("manifest.json", one), ("native/a.txt", "a")), new BundleLimits(MaxTotalBytes: 0));
        Assert.False(File.Exists(At("evil.txt")));
    }
}
