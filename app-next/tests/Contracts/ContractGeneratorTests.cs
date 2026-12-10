namespace Switcher.Tests.Contracts;

public class ContractGeneratorTests
{
    public enum Colour { Red, DarkBlue }
    public sealed record Leaf(string Name);
    public sealed record Tree(string? Note, int? Count, double Size, bool On, DateTime At, Colour Colour,
        IReadOnlyList<Leaf> Leaves, string?[] Gaps, List<Leaf>? Maybe, Dictionary<string, int> Totals, object Anything);

    [Bridge("tree.get")] public sealed record TreeRequest(string Id, string? Filter = null) : IRequest<Tree>;
    [Bridge("tree.none")] public sealed record NoneRequest : IRequest<IReadOnlyList<Leaf>>;
    [Bridge("tree.scan")] public sealed record ScanRequest : IJobRequest<Leaf>;
    [BridgeEvent("tree.changed")] public sealed record TreeChanged(string Id);

    [Fact]
    public void RendersRecordsMethodsAndEvents()
    {
        var ts = ContractGenerator.Render([typeof(TreeRequest), typeof(NoneRequest), typeof(ScanRequest), typeof(TreeChanged)]);

        Assert.Contains("""
            export interface Tree {
              note: string | null;
              count: number | null;
              size: number;
              on: boolean;
              at: string;
              colour: 'red' | 'darkBlue';
              leaves: Leaf[];
              gaps: (string | null)[];
              maybe: Leaf[] | null;
              totals: Record<string, number>;
              anything: unknown;
            }
            """.ReplaceLineEndings("\n"), ts);
        Assert.Contains("export interface TreeRequest {\n  id: string;\n  filter?: string | null;\n}", ts);
        Assert.Contains("  'tree.get': { params: TreeRequest; result: Tree };\n", ts);
        Assert.Contains("  'tree.none': { params: undefined; result: Leaf[] };\n", ts);
        Assert.Contains("  'tree.scan': { params: undefined; result: JobStarted; job: Leaf };\n", ts);
        Assert.Contains("  'tree.changed': TreeChanged;\n", ts);
        Assert.DoesNotContain("interface NoneRequest", ts);
        Assert.DoesNotContain("\r", ts);
    }
}
