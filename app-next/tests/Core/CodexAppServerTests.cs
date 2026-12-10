using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>
/// The app-server cases of tests\HarnessCodexChats.Tests.ps1 and the Codex cases of ChatRebuild, against a fake server: a
/// PowerShell script that speaks the same lines. No codex is run.
/// </summary>
public sealed class CodexAppServerTests : IDisposable
{
    private const string Cli = "11111111-1111-1111-1111-111111111111";
    private const string Fake = """
        while ($true) {
            $line = [Console]::In.ReadLine()
            if ($null -eq $line) { break }
            if (-not $line.Trim()) { continue }
            $m = $line | ConvertFrom-Json
            $say = { param($t) [Console]::Out.WriteLine($t); [Console]::Out.Flush() }
            switch ($m.method) {
                'initialize' { & $say ('{"id":' + $m.id + ',"result":{"codexHome":"' + ($env:CODEX_HOME -replace '\\', '/') + '"}}') }
                'echo' {
                    & $say '{"method":"noise/first","params":{}}'
                    & $say '{"id":999,"result":"someone else"}'
                    & $say ('{"id":' + $m.id + ',"result":{"said":"' + $m.params.text + '"}}')
                }
                'boom' { & $say ('{"id":' + $m.id + ',"error":{"code":-32000,"message":"nope"}}') }
                'thread/read' { & $say ('{"id":' + $m.id + ',"result":{}}') }
                'externalAgentConfig/detect' {
                    $path = (Get-Content -LiteralPath (Join-Path $env:CODEX_HOME 'detect.txt')) -replace '\\', '/'
                    & $say ('{"id":' + $m.id + ',"result":{"items":[{"itemType":"SESSIONS","details":{"sessions":[{"path":"' + $path + '","title":"T"}]}}]}}')
                }
                'externalAgentConfig/import' {
                    & $say ('{"id":' + $m.id + ',"result":{}}')
                    & $say '{"method":"externalAgentConfig/import/completed","params":{"itemTypeResults":[{"successes":[{"target":"new-thread"}],"failures":[]}]}}'
                }
                'silent' { }
            }
        }
        """;
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(60);

    private readonly CodexFixture fx = new();
    private readonly string script;

    public CodexAppServerTests() => script = fx.Temp.Write("fake-app-server.ps1", Fake);

    public void Dispose() => fx.Dispose();

    private CodexAppServer Start(string home) =>
        CodexAppServer.Start("powershell.exe", home, $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"");

    private CodexProfile Home(string name) => new(name, name, false, Directory.CreateDirectory(fx.At(name)).FullName, fx.At(name + @"\electron"), null);

    [Fact]
    public void Requests_are_matched_by_id_and_a_silent_server_is_killed()
    {
        using var server = Start(fx.Temp.Path);
        var hello = server.Call("initialize", null, Long)!;
        Assert.Equal(fx.Temp.Path.Replace('\\', '/'), (string)hello["codexHome"]!);
        Assert.Equal("hi", (string)server.Call("echo", new JsonObject { ["text"] = "hi" }, Long)!["said"]!);
        Assert.NotNull(server.Wait("noise/first", Long));
        Assert.Contains("nope", Assert.Throws<CodexException>(() => server.Call("boom", null, Long)).Message);
        Assert.Null(server.Wait("never/comes", TimeSpan.FromMilliseconds(500)));
        Assert.Contains("timed out", Assert.Throws<CodexException>(() => server.Call("silent", null, TimeSpan.FromSeconds(1))).Message);
        Assert.True(server.HasExited);
    }

    [Fact]
    public void Registering_waits_for_the_thread_row()
    {
        var home = Home("h");
        // the short window below is the wait for the row: starting PowerShell must not count against it on a busy machine
        CodexAppServer Warm(string codexHome)
        {
            var server = Start(codexHome);
            server.Call("initialize", null, Long);
            server.Call("thread/read", null, Long);
            return server;
        }
        Assert.False(CodexThreads.Register(home, Cli, Warm, TimeSpan.FromSeconds(2)));
        CodexFixture.Execute(Path.Combine(home.CodexHome, "state_5.sqlite"), $"create table threads (id text primary key); insert into threads values('{Cli}')");
        Assert.True(CodexThreads.Register(home, Cli, Start, Long));
    }

    [Fact]
    public async Task A_Claude_session_is_imported_once_through_Codex()
    {
        var home = Home("h");
        var claude = fx.At(".claude");
        var jsonl = fx.Temp.Write($@".claude\projects\C--work\{Cli}.jsonl", "{}\n");
        var import = new CodexExternalImport(Start, claude, Long);

        File.WriteAllText(Path.Combine(home.CodexHome, "detect.txt"), @"C:\other.jsonl");
        Assert.Equal("not-detected", import.FromSource(jsonl, home).Status);
        File.WriteAllText(Path.Combine(home.CodexHome, "detect.txt"), jsonl.ToUpperInvariant());
        Assert.Equal(new CodexExternalImportResult("imported", "new-thread"), import.FromSource(jsonl, home));

        var sync = MirrorCodexSync.Through(import, () => [home]);
        Assert.Equal("imported", await sync(jsonl, "h", CancellationToken.None));
        await Assert.ThrowsAsync<CodexException>(() => sync(jsonl, "gone", CancellationToken.None));

        var bundle = fx.At("claude.zip");
        HarnessBundle.Create(bundle, new JsonObject
        {
            ["harness"] = "claude", ["chatId"] = "local_1", ["cwd"] = new JsonObject { ["absolute"] = @"C:\work" },
            ["claude"] = new JsonObject { ["cliSessionId"] = Cli },
        }, [new BundleInput("transcript", "transcript.md", Content: "x")]);
        Assert.Equal("imported", import.FromBundle(bundle, home, new Dictionary<string, string>()).Status);

        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(jsonl)));
        File.WriteAllText(Path.Combine(home.CodexHome, "external_agent_session_imports.json"), new JsonObject
        {
            ["records"] = new JsonArray(new JsonObject { ["content_sha256"] = sha, ["source_path"] = @"\\?\" + jsonl, ["imported_thread_id"] = "old" }),
        }.ToJsonString());
        Assert.Equal(new CodexExternalImportResult("exists", "old"), import.FromSource(jsonl, home));
    }

    private static string Rollout(string id, string source = "\"cli\"") =>
        $$$"""{"type":"session_meta","payload":{"id":"{{{id}}}","model_provider":"openai","source":{{{source}}}}}""" + "\n" +
        """{"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"Fix the bug. Please."}]}}""" + "\n";

    [Fact]
    public void A_junction_that_leads_nowhere_does_not_hide_the_other_rollouts()
    {
        var home = Home("h");
        fx.Temp.Write($@"h\sessions\2026\11\11\rollout-2026-11-11T10-00-00-{Cli}.jsonl", Rollout(Cli));
        var target = Directory.CreateDirectory(fx.At("gone")).FullName;
        Junction.Create(Path.Combine(home.CodexHome, "sessions", "dead"), target);
        Directory.Delete(target);
        var repair = new CodexRepair(() => [home], new SafeWriter(fx.At("switcher")), new ProfileGuard(fx.Map), (_, _) => true);

        Assert.Equal(Cli, Assert.Single(repair.Find(home)).Id);
    }

    [Fact]
    public void Missing_chats_are_found_and_repaired_without_touching_old_bytes()
    {
        const string NoRow = "aaaaaaaa-0000-0000-0000-000000000001", NoLine = "aaaaaaaa-0000-0000-0000-000000000002",
            Sub = "aaaaaaaa-0000-0000-0000-000000000003", Packed = "aaaaaaaa-0000-0000-0000-000000000004";
        var home = Home("h");
        foreach (var (id, body) in new[] { (NoRow, Rollout(NoRow)), (NoLine, Rollout(NoLine)), (Sub, Rollout(Sub, "{\"subagent\":{}}")) })
            fx.Temp.Write($@"h\sessions\2026\11\11\rollout-2026-11-11T10-00-00-{id}.jsonl", body);
        fx.Temp.Write($@"h\sessions\2026\11\11\rollout-2026-11-11T10-00-00-{Packed}.jsonl.zst", "x");
        CodexFixture.Execute(Path.Combine(home.CodexHome, "state_5.sqlite"),
            "create table threads (id text primary key, archived integer, model_provider text, title text); " +
            $"insert into threads values('{NoLine}', 0, 'openai', 'Stored title')");
        var index = fx.Temp.Write(@"h\session_index.jsonl", "{\"id\":\"old\"}\r\n{\"id\":\"half\"}");
        var asked = new List<string>();
        var repair = new CodexRepair(() => [home], new SafeWriter(fx.At("switcher")), new ProfileGuard(fx.Map), (_, id) => { asked.Add(id); return true; });

        // a missing index line alone is normal in current Codex
        Assert.Equal([(NoRow, "no-thread-row"), (Packed, "compressed-rollout")],
            repair.Find(home).Select(i => (i.Id, i.Reason)).OrderBy(i => i.Id));
        var items = repair.Find(home, includeIndexOnly: true);
        Assert.Equal([(NoRow, "no-thread-row"), (NoLine, "not-in-session-index"), (Packed, "compressed-rollout")],
            items.Select(i => (i.Id, i.Reason)).OrderBy(i => i.Id));
        Assert.Equal("Fix the bug", items.Single(i => i.Id == NoRow).Title);

        var plan = repair.Plan("h", items);
        Assert.Empty(asked);
        Assert.Equal("{\"id\":\"old\"}\r\n{\"id\":\"half\"}", File.ReadAllText(index));
        var result = repair.Apply(plan);

        Assert.Equal([NoRow], asked);
        Assert.Equal(["done", "done", "skipped"], items.Select(i => result.Rows.Single(r => r.Id == i.Id)).OrderBy(r => r.Id).Select(r => r.Status));
        var text = File.ReadAllText(index);
        Assert.StartsWith("{\"id\":\"old\"}\r\n{\"id\":\"half\"}\n", text);
        Assert.Contains("\"thread_name\":\"Stored title\"", text);
        Assert.Contains("\"thread_name\":\"Fix the bug\"", text);
        Assert.Equal(4, CodexRepair.IndexedIds(home.CodexHome).Count);

        var exe = @"C:\x\OpenAI.Codex_1\app\ChatGPT.exe";
        fx.Processes.Add(new ProcessInfo(5, 1, $"\"{exe}\" --user-data-dir={home.UserDataDir}", exe));
        Assert.Equal("profile-running", repair.Apply(plan).Refused);
    }
}
