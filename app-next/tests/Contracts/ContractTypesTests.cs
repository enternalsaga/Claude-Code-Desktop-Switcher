using System.Diagnostics;
using System.Reflection;

namespace Switcher.Tests.Contracts;

public class ContractTypesTests
{
    private static readonly Assembly Host = typeof(Registry).Assembly;

    private static IEnumerable<BridgeAttribute> Requests() =>
        Host.GetTypes().Select(t => t.GetCustomAttribute<BridgeAttribute>()).OfType<BridgeAttribute>();

    [Fact]
    public void ContractsTsIsUpToDate()
    {
        var file = Path.Combine(AppPaths.AppRoot(), "ui", "src", "generated", "contracts.ts");
        var expected = ContractGenerator.Render(Host);
        if (Environment.GetEnvironmentVariable("UPDATE_CONTRACTS") == "1") File.WriteAllText(file, expected);

        var actual = File.Exists(file) ? File.ReadAllText(file).ReplaceLineEndings("\n") : "";

        Assert.True(actual == expected,
            "ui/src/generated/contracts.ts is stale. Run: $env:UPDATE_CONTRACTS='1'; .\\check.ps1 (then clear the variable).");
    }

    [Fact]
    public void EveryRequestHasExactlyOneHandlerInTheRegistry()
    {
        var calls = new Dispatcher(new WriteGate(() => false), _ => { });
        Registry.Register(calls, new HostContext(Stopwatch.StartNew(), () => 0));

        // a second registration of a method throws, so equal sets mean exactly one each
        Assert.Equal(Requests().Select(b => b.Method).Order(), calls.Methods.Order());
    }

    [Fact]
    public void EveryApplyMethodIsMarkedAsAWrite() =>
        Assert.Empty(Requests().Where(b => b.Method.EndsWith(".apply") && !b.Write).Select(b => b.Method));
}
