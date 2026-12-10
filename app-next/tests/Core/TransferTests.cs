using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>
/// The transfer orchestrator (src\Ui.Harness.ps1) with made-up harnesses: nothing here reads or writes an app's data. The
/// real adapters have their own tests in TransferAdapterTests.
/// </summary>
public sealed class TransferTests : IDisposable
{
    private readonly TempFolder tmp = new();
    private readonly Fake claude = new("claude"), codex = new("codex") { Claude = true }, agy = new("antigravity");
    private readonly TransferService transfer;

    public TransferTests() => transfer = new TransferService([claude, codex, agy], Handoffs);

    private string Handoffs => Path.Combine(tmp.Path, "handoffs");

    public void Dispose() => tmp.Dispose();

    private sealed class Fake(string name) : ITransferHarness
    {
        public string Name => name;
        public bool Claude, Open, Missing, Broken;
        public NativeImport Native = new("copied");
        public ExternalImport External = new("imported", "thread-1");
        public CopyResult? InPlace;
        public readonly List<string> Calls = [];

        public bool ImportsClaude => Claude;
        public bool Installed() => Broken ? throw new IOException("detect failed") : !Missing;
        public IReadOnlyList<TransferProfile> Profiles() => [new(name, "Default", name + " Default")];
        public bool NeedsClose(string profileId) => Open;

        public void Export(string profileId, string chatId, string bundlePath)
        {
            Calls.Add($"export {profileId} {chatId}");
            if (chatId == "gone") throw new IOException("no such chat");
            var source = new JsonObject { ["harness"] = name, ["chatId"] = chatId, ["title"] = "Fake chat" };
            HarnessBundle.Create(bundlePath, source,
                [new BundleInput("transcript", "transcript.md", Content: "# Fake chat\n"), new BundleInput("transcript", "transcript.jsonl", Content: "\n")],
                new BundleRedaction(true, 0, true), null);
        }

        public NativeImport ImportNative(string bundlePath, string profileId, CancellationToken ct)
        {
            Calls.Add("native " + profileId);
            return Native;
        }

        public ExternalImport ImportExternalClaude(string bundlePath, string profileId)
        {
            Calls.Add("external " + profileId);
            return External;
        }

        public HandoffImport ImportHandoff(string bundlePath, string profileId)
        {
            Calls.Add("handoff " + profileId);
            return new("transcript.md", "Continue the work", "app://new");
        }

        public CopyResult? CopyInPlace(string sourceProfileId, string chatId, string targetProfileId) => InPlace;
    }

    private static TransferProfile To(string harness) => new(harness, "Default", harness);

    private TransferResult Move(string from, string? to) => transfer.Transfer(from, "Default", "chat-1", to is null ? null : To(to));

    [Fact]
    public void Mode_is_the_table_PowerShell_has()
    {
        var names = new[] { "antigravity", "claude", "codex" };
        ParityAssert.Golden("Transfer", "modes", names.SelectMany(from => names.Select(to => new { from, to, mode = transfer.Mode(from, to) })).ToArray());
        Assert.Equal("files", transfer.Mode("claude", null));
        Assert.Throws<ArgumentException>(() => transfer.Mode("claude", "cursor"));
        Assert.Equal("handoff", new TransferService([claude, new Fake("codex")], Handoffs).Mode("claude", "codex"));
    }

    [Fact]
    public void A_native_move_exports_a_bundle_and_passes_on_what_the_import_said()
    {
        agy.Native = new("updated");
        var result = Move("antigravity", "antigravity");
        Assert.Equal(("native", "updated"), (result.Mode, result.Status));
        Assert.StartsWith(Path.Combine(Handoffs, "bundles", "chat-1-"), result.Bundle);
        Assert.Equal(["export Default chat-1", "native Default"], agy.Calls);

        claude.Native = new("needs-root", Root: "code", CwdMissing: true);
        var rooted = Move("claude", "claude");
        Assert.Equal(("needs-root", "code", true), (rooted.Status, rooted.Root, rooted.CwdMissing));
    }

    [Fact]
    public void A_provider_the_target_does_not_have_becomes_a_handoff_and_says_so()
    {
        codex.Native = new("provider-mismatch");
        var result = Move("codex", "codex");
        Assert.Equal(("handoff", "provider-mismatch", "Continue the work", "app://new"), (result.Mode, result.Status, result.Prompt, result.Url));
        Assert.Equal(["export Default chat-1", "native Default", "handoff Default"], codex.Calls);
    }

    [Theory]
    [InlineData("imported", "codex-import", "imported", false)]
    [InlineData("exists", "codex-import", "exists", false)]
    [InlineData("not-detected", "handoff", "not-detected", true)]
    [InlineData("skipped", "handoff", "handoff", true)]
    public void Claude_into_Codex_goes_through_Codexs_importer(string answer, string mode, string status, bool handoff)
    {
        codex.External = new(answer, "thread-1");
        var result = Move("claude", "codex");
        Assert.Equal((mode, status), (result.Mode, result.Status));
        Assert.Equal(handoff, codex.Calls.Contains("handoff Default"));
        if (!handoff) Assert.Equal("thread-1", result.ThreadId);
    }

    [Theory]
    [InlineData("claude", "codex")]
    [InlineData("antigravity", "antigravity")]
    public void An_open_target_is_closed_first_and_nothing_is_exported(string from, string to)
    {
        codex.Open = agy.Open = true;
        var result = Move(from, to);
        Assert.Equal(("close-first", (string?)null), (result.Status, result.Bundle));
        Assert.Empty(claude.Calls.Concat(codex.Calls).Concat(agy.Calls));
    }

    [Fact]
    public void A_handoff_does_not_ask_for_the_target_to_be_closed()
    {
        agy.Open = true;
        var result = Move("claude", "antigravity");
        Assert.Equal(("handoff", "handoff", "transcript.md"), (result.Mode, result.Status, result.Path));
    }

    [Fact]
    public void Claude_to_Claude_copies_the_record_without_a_bundle()
    {
        claude.InPlace = new("renamed", TargetNewer: true);
        var result = Move("claude", "claude");
        Assert.Equal(("native", "renamed", true, (string?)null), (result.Mode, result.Status, result.TargetNewer, result.Bundle));
        Assert.Empty(claude.Calls);
    }

    [Fact]
    public void Without_a_target_only_the_handoff_file_is_written()
    {
        var result = Move("codex", null);
        Assert.Equal(("files", "files"), (result.Mode, result.Status));
        Assert.True(File.Exists(result.Path));
        Assert.Contains(result.Path!, result.Prompt);
        Assert.Equal(["export Default chat-1"], codex.Calls);
    }

    [Fact]
    public void Only_installed_apps_are_offered()
    {
        agy.Broken = true;
        claude.Missing = true;
        Assert.Equal(["codex"], transfer.Targets().Select(p => p.Harness));
        Assert.Equal(["codex"], transfer.Sources());
        agy.Broken = claude.Missing = false;
        Assert.Equal(["antigravity", "claude", "codex"], transfer.Targets().Select(p => p.Harness));
        Assert.Equal(["claude", "codex"], transfer.Sources());
    }

    [Fact]
    public void A_chat_id_cannot_leave_the_bundle_folder()
    {
        Assert.Throws<ArgumentException>(() => transfer.Transfer("claude", "Default", @"..\..\x", To("antigravity")));
        Assert.Empty(claude.Calls);
    }

    // ---- the transfer step of the staged pipeline --------------------------------------------------------------------------

    private static ChatStep Step(string to, params string[] chats) =>
        new("s1", "transfer", chats, ProfileId: "A", TargetProfileId: "Default", SourceHarness: "claude", TargetHarness: to);

    [Fact]
    public async Task A_transfer_step_plans_its_kind_and_writes_nothing()
    {
        using var f = new ChatPipelineFixture();
        var pipeline = f.Make(null, transfer: transfer);
        var chat = f.Chat("A", "one", 1000);

        var plan = await pipeline.BatchPlanAsync([Step("codex", chat), Step("antigravity", chat) with { StepId = "s2" }, Step("codex", "local_none") with { StepId = "s3" }]);

        Assert.Equal([("would-do", "codex-import"), ("would-do", "handoff"), ("skipped", null)], plan.Rows.Select(r => (r.Status, r.Result)));
        Assert.Equal("row-gone", plan.Rows[2].Reason);
        Assert.Empty(plan.WillRestart);
        Assert.Empty(codex.Calls);

        codex.Open = true;
        var blocked = Assert.Single((await pipeline.BatchPlanAsync([Step("codex", chat)])).Rows);
        Assert.Equal(("skipped", "close-first"), (blocked.Status, blocked.Reason));
    }

    [Fact]
    public async Task Applying_a_transfer_step_gives_each_chat_its_own_answer()
    {
        using var f = new ChatPipelineFixture();
        var pipeline = f.Make(null, transfer: transfer);
        var (one, two) = (f.Chat("A", "one", 1000), f.Chat("A", "two", 1000));
        var plan = await pipeline.BatchPlanAsync([Step("codex", one, two)]);
        codex.External = new("exists", "thread-9");

        var done = await pipeline.BatchApplyAsync(plan);

        Assert.All(done.Rows, r => Assert.Equal(("done", "exists", "thread-9"), (r.Status, r.Result, r.Transfer!.ThreadId)));
        Assert.Equal(2, done.Rows.Count);
        Assert.Empty(f.Events);
    }

    [Fact]
    public async Task A_transfer_that_fails_does_not_stop_the_others()
    {
        using var f = new ChatPipelineFixture();
        var pipeline = f.Make(null, transfer: transfer);
        f.Chat("A", "one", 1000);
        var gone = new ChatStep("s1", "transfer", ["gone", "chat-2"], ProfileId: "Default", TargetProfileId: "Default",
            SourceHarness: "codex", TargetHarness: "antigravity");
        var plan = await pipeline.BatchPlanAsync([gone]);

        var done = await pipeline.BatchApplyAsync(plan);

        Assert.Equal([("failed", "no such chat"), ("done", "")], done.Rows.Select(r => (r.Status, r.Reason)));
    }
}
