using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-51C: Orca's Workspace Cleanup, read from its CLI only.</summary>
public sealed class OrcaCleanupViewTests : IDisposable
{
    private readonly OrcaFixture orca = new();

    public void Dispose() => orca.Dispose();

    private OrcaCleanupReport Report() => orca.Cleaner().Ask().Report;

    private static string Run(string id, long finished, string trigger = "hourly", int removed = 0, long freed = 0, string rows = "", string chat = "") =>
        $$$"""{"id":"{{{id}}}","trigger":"{{{trigger}}}","startedAt":1,"finishedAt":{{{finished}}},"counts":{"removed":{{{removed}}},"archived":0,"kept":1,"failed":0},"freedBytes":{{{freed}}},{{{chat}}}"rows":[{{{rows}}}]}""";

    private static OrcaReply Ok(string result) => new(0, $$$"""{"id":"x","ok":true,"result":{{{result}}},"_meta":{}}""");

    [Fact]
    public void TheReportTellsTheNewestRunAndTheNextOne()
    {
        orca.Report = Ok($$$"""{"runs":[{{{Run("b", 2000, "startup", 2, 500)}}},{{{Run("a", 1000)}}}],"running":false,"nextRunAt":3000}""");

        var report = Report();

        Assert.Equal("", report.Reason);
        Assert.Equal((2000L, "startup", 2, 500L, 3000L), (report.LastRunAt!.Value, report.Trigger, report.Removed, report.FreedBytes, report.NextRunAt!.Value));
        Assert.Equal((0, 0L), (report.ChatsDeleted, report.ChatsFreedBytes));
    }

    [Fact]
    public void WithoutARuleThereIsNoNextRunAndWithoutRunsNoLastOne()
    {
        orca.Report = Ok("""{"runs":[],"running":false,"nextRunAt":null}""");

        var report = Report();

        Assert.Equal("", report.Reason);
        Assert.Null(report.NextRunAt);
        Assert.Null(report.LastRunAt);
    }

    [Fact]
    public void ChatsOrcaDeletedAreCountedOverAllRuns()
    {
        var chat = """
            "chatHistory":{"deleted":2,"failed":0,"freedBytes":100},
            """;
        orca.Report = Ok($$$"""{"runs":[{{{Run("b", 2, chat: chat.Trim())}}},{{{Run("a", 1, chat: chat.Trim())}}}],"nextRunAt":null}""");

        var report = Report();

        Assert.Equal((4, 200L), (report.ChatsDeleted, report.ChatsFreedBytes));
    }

    [Fact]
    public void EachRowOfTheNewestRunGivesItsVerdictAndUnknownValuesAreShownAsTheyAre()
    {
        const string rows = """
            {"path":"C:/w/kept","outcome":"kept","keepCause":"no-rule-matched"},
            {"path":"C:/w/new/","outcome":"kept","keepCause":"a-cause-of-tomorrow"},
            {"path":"C:/w/gone","outcome":"removed"}
            """;
        const string older = """{"path":"C:/w/old","outcome":"kept","keepCause":"pinned"}""";
        orca.Report = Ok($$$"""{"runs":[{{{Run("b", 2, rows: rows)}}},{{{Run("a", 1, rows: older)}}}],"nextRunAt":null}""");

        Assert.Equal([new(@"C:\w\kept", "no-rule-matched"), new(@"C:\w\new", "a-cause-of-tomorrow"), new OrcaVerdict(@"C:\w\gone", "removed")],
            Report().Rows);
    }

    [Theory]
    [InlineData(0, """{"ok":false,"error":{"code":"x"}}""")]
    [InlineData(1, """{"ok":true,"result":{"runs":[]}}""")]
    [InlineData(0, """{"ok":true,"result":{}}""")]
    [InlineData(0, "not json")]
    public void AReportThatCannotBeReadGivesAReason(int exit, string output)
    {
        orca.Report = new(exit, output);

        Assert.Equal("Orca's cleanup report could not be read.", Report().Reason);
    }

    [Fact]
    public void WithoutTheRuntimeNeitherReportNorPreviewIsAsked()
    {
        orca.Reachable = false;

        Assert.Equal("Orca not running", Report().Reason);
        Assert.Equal("Orca not running", orca.Cleaner().Preview().Reason);
        Assert.Equal(["status --json", "status --json"], orca.Calls);
    }

    [Fact]
    public void ThePreviewCountsWhatOrcaWouldRemoveAndMeasuresItOnDisk()
    {
        var there = Directory.CreateDirectory(Path.Combine(orca.Temp.Path, "would", "sub")).Parent!.FullName;
        orca.Temp.Write(@"would\a.txt", "12345");
        orca.Temp.Write(@"would\sub\b.txt", "123");
        var kept = Path.GetDirectoryName(orca.Temp.Write(@"kept\big.txt", "1234567890"))!;
        string Row(string path, string evaluation) => $$$"""{"path":"{{{path.Replace('\\', '/')}}}","evaluation":{{{evaluation}}}}""";
        orca.Preview = Ok($$$"""
            {"evaluatedAt":1,"rows":[
            {{{Row(there, """{"action":"delete"}""")}}},
            {{{Row(Path.Combine(orca.Temp.Path, "missing"), """{"action":"archive"}""")}}},
            {{{Row(kept, """{"action":"keep","cause":"open-pr"}""")}}},
            {{{Row(@"C:\w\new", """{"action":"vaporise"}""")}}},
            {{{Row(@"C:\w\odd", """{"action":"keep","cause":"a-cause-of-tomorrow"}""")}}}
            ]}
            """);

        var preview = orca.Cleaner().Preview();

        Assert.Equal("", preview.Reason);
        Assert.Equal((2, 8L), (preview.Count, preview.Bytes));
        Assert.Equal(["would remove", "would remove", "open-pr", "vaporise", "a-cause-of-tomorrow"], preview.Rows.Select(r => r.Verdict));
        Assert.Equal(there, preview.Rows[0].Path);
    }

    [Theory]
    [InlineData(0, """{"ok":false}""")]
    [InlineData(0, """{"ok":true,"result":{}}""")]
    public void APreviewThatCannotBeReadGivesAReason(int exit, string output)
    {
        orca.Preview = new(exit, output);

        Assert.Equal("Orca's cleanup preview could not be read.", orca.Cleaner().Preview().Reason);
    }

    [Fact]
    public void OnlyTheTwoReadOnlyCleanupVerbsAreEverUsed()
    {
        _ = Report();
        _ = orca.Cleaner().Preview();

        Assert.Equal(["status --json", "workspace cleanup report --json", "status --json", "workspace cleanup preview --json"], orca.Calls);
    }
}
