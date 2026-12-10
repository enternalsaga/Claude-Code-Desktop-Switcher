using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The three real adapters, on temp homes: no app is started and no real profile is read.</summary>
public sealed class TransferAdapterTests : IDisposable
{
    private const string ThreadId = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string Rollout = "rollout-2026-11-11T10-00-00-" + ThreadId + ".jsonl";

    private readonly ChatPipelineFixture claude = new();
    private readonly CodexFixture codex = new();
    private readonly AntigravityFixture agy = new();

    public void Dispose()
    {
        claude.Dispose();
        codex.Dispose();
        agy.Dispose();
    }

    private string Handoffs => Path.Combine(claude.Temp.Path, "handoffs");

    private static ExportOptions Options(string label) => new(label, "m1", "PC", new Dictionary<string, string>());

    private ClaudeTransfer Claude(Func<IReadOnlyList<ChatProfile>>? profiles = null) => new(() => true,
        profiles ?? (() => new[] { "A", "B" }.Select(id => new ChatProfile(id, id, Path.Combine(claude.Temp.Path, id), claude.Root(id), claude.Store(id))).ToList()),
        claude.Home, new SafeWriter(Path.Combine(claude.Temp.Path, "switcher")), claude, Options, Handoffs);

    private CodexTransfer Codex() => new(() => true, codex.Profiles, new ProfileGuard(codex.Map), new SafeWriter(codex.At("switcher")),
        (_, _) => true, _ => throw new CodexException("no app-server in a test"), claude.Home, Options, Handoffs);

    private AgyTransferHarness Agy() => new(agy.Profiles, agy.Guard, agy.Writer, Options, Handoffs);

    private TransferService Service() => new([Claude(), Codex(), Agy()], Handoffs);

    private static TransferProfile To(string harness, string id) => new(harness, id, id);

    [Fact]
    public void A_Claude_chat_is_copied_into_the_other_profile_and_a_newer_copy_is_kept()
    {
        var chat = claude.Chat("A", "one", 2000);

        var first = Service().Transfer("claude", "A", chat, To("claude", "B"));
        Assert.Equal(("native", "copied", false), (first.Mode, first.Status, first.TargetNewer));
        Assert.True(File.Exists(claude.Record("B", chat)));
        Assert.False(Directory.Exists(Handoffs));

        claude.Chat("B", "one", 9000);
        var again = Service().Transfer("claude", "A", chat, To("claude", "B"));
        Assert.Equal(("exists", true), (again.Status, again.TargetNewer));
    }

    [Fact]
    public void A_Claude_profile_without_a_chat_folder_is_named()
    {
        var chat = claude.Chat("A", "one", 2000);
        var service = new TransferService([Claude(() =>
        [
            new ChatProfile("A", "A", claude.Temp.Path, claude.Root("A"), claude.Store("A")),
            new ChatProfile("C", "Third", claude.Temp.Path, claude.Root("C"), null),
        ])], Handoffs);

        var error = Assert.Throws<IOException>(() => service.Transfer("claude", "A", chat, To("claude", "C")));
        Assert.Contains("Third", error.Message);
    }

    [Fact]
    public void A_Claude_chat_goes_to_another_app_as_a_handoff_file()
    {
        var chat = claude.Chat("A", "one", 2000);
        Directory.CreateDirectory(agy.At(@"Programs\Antigravity"));
        File.WriteAllText(agy.AppExe, "");

        var result = Service().Transfer("claude", "A", chat, To("antigravity", "app"));

        Assert.Equal(("handoff", "handoff"), (result.Mode, result.Status));
        Assert.True(File.Exists(result.Path));
        Assert.Contains(result.Path!, result.Prompt);
    }

    // the golden chat database as the Default profile, and an empty second profile
    private CodexProfile CodexHomes()
    {
        var home = codex.ChatHome().CodexHome;
        var at = codex.At(".codex");
        Directory.Move(home, at);
        CodexFixture.Execute(Path.Combine(at, "state_5.sqlite"),
            $"update threads set rollout_path = '{at}\\{Rollout}' where id = '{ThreadId}'");
        File.Move(Path.Combine(at, @"sessions\rollout-a.jsonl"), Path.Combine(at, Rollout));
        Directory.CreateDirectory(codex.At(@".codex-profiles\two"));
        return codex.Profiles.Get()[0];
    }

    [Fact]
    public void A_Codex_chat_goes_into_another_Codex_profile()
    {
        var source = CodexHomes();
        var chat = CodexChats.List(source).First(c => c.ChatId == ThreadId);

        var result = Service().Transfer("codex", "Default", chat.ChatId, To("codex", "two"));

        Assert.True(result.Status == "copied", $"{result.Status} {result.Reason}");
        Assert.Equal("native", result.Mode);
        Assert.Single(Directory.GetFiles(codex.At(@".codex-profiles\two\sessions"), "*.jsonl*", SearchOption.AllDirectories));
        Assert.Throws<IOException>(() => Service().Transfer("codex", "nobody", chat.ChatId, To("codex", "two")));
        Assert.Throws<IOException>(() => Service().Transfer("codex", "Default", "no-such-chat", To("codex", "two")));
    }
    [Fact]
    public void Antigravity_offers_the_apps_that_are_installed_and_wants_a_running_one_closed()
    {
        var side = Agy();
        Assert.False(side.Installed());

        Directory.CreateDirectory(agy.At(@"Programs\Antigravity"));
        File.WriteAllText(agy.AppExe, "");

        Assert.True(side.Installed());
        Assert.Equal([new TransferProfile("antigravity", "app", "Antigravity")], side.Profiles());
        Assert.False(side.NeedsClose("app"));
        agy.Processes.Add(new ProcessInfo(1, 0, $"\"{agy.AppExe}\"", agy.AppExe));
        Assert.True(side.NeedsClose("app"));
    }
}
