using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>UI-56: which sessions a relocation leaves to Orca, from a temp Orca's data.</summary>
public sealed class OrcaRelocateTests : IDisposable
{
    private const string Id = "99999999-2222-3333-4444-555555555555", Other = "88888888-2222-3333-4444-555555555555";
    private const string Refusal = "Orca runs this chat in its own worktree";
    private readonly OrcaFixture orca = new();

    public void Dispose() => orca.Dispose();

    private OrcaHost Host() => new(orca.Data, orca.Handoffs, orca.Workspaces, orca.Cli, orca.Git);

    [Fact]
    public void AWorkersSessionIsRefusedAndNoOtherAndOrcaIsNotAsked()
    {
        orca.Chat("s1", "claude", Id, "p-work-1");
        orca.Dispatch("ctx_1", "s1", "t");

        var why = ChatOpsEndpoints.OrcaRuns(Host());

        Assert.Equal((Refusal, Refusal, ""), (why(Id), why(Id.ToUpperInvariant()), why(Other)));
        Assert.Empty(orca.Calls);
    }

    [Fact]
    public void DataThatCannotBeReadRefusesEverySession()
    {
        File.WriteAllText(Path.Combine(orca.Data, "orchestration.db"), "not a database");

        Assert.StartsWith("Orca's data can't be read (", ChatOpsEndpoints.OrcaRuns(Host())(Other));
    }

    [Fact]
    public void WithoutOrcaOrAWorkerDatabaseNothingIsRefused()
    {
        File.Delete(Path.Combine(orca.Data, "orchestration.db"));

        Assert.Equal(("", ""), (ChatOpsEndpoints.OrcaRuns(Host())(Id), ChatOpsEndpoints.OrcaRuns(null)(Id)));
    }
}
