using System.IO.Compression;
using System.Text.Json.Nodes;
using Switcher.Core;
using ZstdSharp;

namespace Switcher.Tests.Core;

/// <summary>The transcript, export, native import and handoff cases of tests\HarnessCodexChats.Tests.ps1.</summary>
public sealed class CodexTransferTests : IDisposable
{
    private const string ThreadId = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string Name = "rollout-2026-11-11T10-00-00-" + ThreadId + ".jsonl";
    private const string FakeKey = "sk-ant-api03-abcdefghijklmnopqrstuvwxyz0123456789ABCD";

    private readonly CodexFixture fx = new();
    private readonly List<string> registered = [];
    private bool registers = true;

    public void Dispose() => fx.Dispose();

    private static JsonNode Golden =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "Codex", "rollout.json")))!;

    private static string Said(string text) =>
        new JsonObject
        {
            ["type"] = "response_item",
            ["payload"] = new JsonObject { ["type"] = "message", ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["text"] = text }) },
        }.ToJsonString() + "\n";

    private CodexProfile Home(string name) => new(name, name, false, Directory.CreateDirectory(fx.At(name)).FullName, fx.At(name + @"\electron"), null);

    private CodexImport Importer() => new(new SafeWriter(fx.At("switcher")), new ProfileGuard(fx.Map), (_, id) =>
    {
        registered.Add(id);
        return registers;
    });

    private static string Landed(CodexProfile p, string name = Name) => Path.Combine(p.CodexHome, @"sessions\2026\11\11", name);

    private string Bundle(string name = Name, string text = "", long activity = 1700000000000)
    {
        var source = Home("source");
        var rollout = Landed(source, name);
        Directory.CreateDirectory(Path.GetDirectoryName(rollout)!);
        var body = text.Length > 0 ? text : Said($"Fix it, the key is {FakeKey}");
        if (name.EndsWith(".zst")) File.WriteAllBytes(rollout, new Compressor().Wrap(System.Text.Encoding.UTF8.GetBytes(body)).ToArray());
        else File.WriteAllText(rollout, body);
        var chat = new CodexChat(ThreadId, "A chat", fx.Temp.Path, activity, null, "vscode", "openai", rollout, true, source);
        var path = fx.At($"{Guid.NewGuid():N}.hbundle.zip");
        CodexExport.Export(chat, path, new ExportOptions("Source", "m1", "PC", new Dictionary<string, string>()));
        return path;
    }

    private static string Extracted(string bundle, string to)
    {
        ZipFile.ExtractToDirectory(bundle, to);
        return to;
    }

    [Fact]
    public void A_rollout_reads_as_PowerShell_reads_it()
    {
        var lines = Golden["lines"]!.AsArray().Select(l => l!.ToString()).ToArray();
        var text = string.Join("\r\n", lines);
        var plain = fx.Temp.Write("a.jsonl", text);
        var packed = fx.At("a.jsonl.zst");
        File.WriteAllBytes(packed, new Compressor().Wrap(System.Text.Encoding.UTF8.GetBytes(text)).ToArray());

        var markdown = HandoffMarkdown.Create(CodexRollout.Entries(plain), "codex", "T", @"C:\p");

        ParityAssert.Golden("Codex", "rollout", new { lines, markdown, link = CodexImport.DeepLink("do \"this\" & that #1", @"C:\a b") });
        Assert.Equal(markdown, HandoffMarkdown.Create(CodexRollout.Entries(packed), "codex", "T", @"C:\p"));
        Assert.Throws<InvalidDataException>(() => CodexRollout.ReadText(fx.Temp.Write("bad.jsonl.zst", "not zstd at all")));
    }

    [Theory]
    [InlineData(Name)]
    [InlineData(Name + ".zst")]
    public void An_export_keeps_the_rollout_and_redacts_the_transcript(string name)
    {
        var bundle = Bundle(name);
        var folder = Extracted(bundle, fx.At("x"));
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")))!;

        Assert.Equal(File.ReadAllBytes(Landed(Home("source"), name)), File.ReadAllBytes(Path.Combine(folder, "native", name)));
        Assert.Equal($"sessions/2026/11/11/{name}", (string)manifest["source"]!["codex"]!["rolloutRelPath"]!);
        Assert.Equal(1, (int)manifest["redaction"]!["findings"]!);
        Assert.Contains("Fix it", File.ReadAllText(Path.Combine(folder, "transcript.md")));
        Assert.DoesNotContain(FakeKey, File.ReadAllText(Path.Combine(folder, "transcript.md")));
        Assert.DoesNotContain(FakeKey, File.ReadAllText(Path.Combine(folder, "transcript.jsonl")));
    }

    [Fact]
    public void An_import_copies_registers_and_says_what_is_already_there()
    {
        var bundle = Bundle();
        var target = Home("target");
        registers = false;
        Assert.Equal("copied-unregistered", Importer().Native(bundle, target).Status);
        Assert.Equal("copied-unregistered", Importer().Native(bundle, target).Status);
        registers = true;
        Assert.Equal("registered", Importer().Native(bundle, target).Status);
        Assert.Equal(3, registered.Count);

        CodexFixture.Execute(Path.Combine(target.CodexHome, "state_5.sqlite"),
            $"create table threads (id text primary key); insert into threads values('{ThreadId}')");
        Assert.Equal("exists", Importer().Native(bundle, target).Status);
    }

    [Fact]
    public void An_older_rollout_of_either_suffix_is_replaced()
    {
        var target = Home("target");
        Directory.CreateDirectory(Path.GetDirectoryName(Landed(target))!);
        var old = Landed(target, Name + ".zst");
        File.WriteAllText(old, "OLD");
        File.SetLastWriteTimeUtc(old, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal("copied", Importer().Native(Bundle(), target).Status);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(Landed(target)));
    }

    [Fact]
    public void Nothing_is_written_for_a_provider_the_home_lacks_or_while_it_is_open()
    {
        var bundle = Bundle();
        var target = Home("target");
        var exe = @"C:\x\OpenAI.Codex_1\app\ChatGPT.exe";
        fx.Processes.Add(new ProcessInfo(5, 1, $"\"{exe}\" --user-data-dir={target.UserDataDir}", exe));
        Assert.Equal("close-first", Importer().Native(bundle, target).Status);
        fx.Processes.Clear();

        var zip = ZipFile.Open(bundle, ZipArchiveMode.Update);
        var entry = zip.GetEntry("manifest.json")!;
        string json;
        using (var reader = new StreamReader(entry.Open())) json = reader.ReadToEnd();
        var manifest = JsonNode.Parse(json)!;
        manifest["source"]!["codex"]!["modelProvider"] = "local";
        entry.Delete();
        using (var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open())) writer.Write(manifest.ToJsonString());
        zip.Dispose();

        Assert.Equal("provider-mismatch", Importer().Native(bundle, target).Status);
        Assert.False(Directory.Exists(Path.Combine(target.CodexHome, "sessions")));
        Assert.Empty(registered);
    }

    [Theory]
    [InlineData("chatId", "not-a-uuid")]
    [InlineData("chatId", ThreadId + "\n")]
    [InlineData("rolloutRelPath", "sessions/2026/11/11/../../../evil.jsonl")]
    [InlineData("rolloutRelPath", "config.toml")]
    public void A_bundle_cannot_choose_where_it_lands(string field, string value)
    {
        var source = new JsonObject
        {
            ["harness"] = "codex", ["chatId"] = ThreadId,
            ["codex"] = new JsonObject { ["rolloutRelPath"] = $"sessions/2026/11/11/{Name}", ["modelProvider"] = "openai" },
        };
        if (field == "chatId") source["chatId"] = value;
        else source["codex"]![field] = value;
        var bundle = fx.At("evil.zip");
        HarnessBundle.Create(bundle, source, [new BundleInput("native", "native/" + Name, Content: "x")]);
        var target = Home("target");

        Assert.Equal("failed", Importer().Native(bundle, target).Status);
        Assert.Empty(Directory.EnumerateFileSystemEntries(target.CodexHome));
    }

    [Fact]
    public void A_handoff_opens_by_link_in_Default_and_by_clipboard_elsewhere()
    {
        var bundle = Bundle();
        var folder = fx.At("handoff");
        var none = new Dictionary<string, string>();
        var byDefault = CodexImport.Handoff(bundle, fx.Profiles.Get()[0], folder, none);

        Assert.Equal("deeplink", byDefault.Mode);
        Assert.StartsWith("codex://threads/new?prompt=", byDefault.Url);
        Assert.Contains("&path=" + Uri.EscapeDataString(fx.Temp.Path), byDefault.Url);
        Assert.Contains("A chat (from PC)", CodexImport.Handoff(bundle, Home("other"), folder, none, " (from PC)").Prompt);
        Assert.Equal("clipboard", CodexImport.Handoff(bundle, Home("other"), folder, none).Mode);
        Assert.True(File.Exists(byDefault.Path));
        Assert.Equal(3, File.ReadAllLines(Path.Combine(folder, "handoff-log.jsonl")).Length);
    }
}
