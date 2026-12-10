using System.Text.Json;

namespace Switcher.Tests.Contracts;

public class DispatcherTests
{
    private enum Shade { LightGreen }
    private sealed record Sample(DateTime At, DateTime? Never, Shade Shade);

    [Bridge("test.read")] private sealed record ReadRequest(string Name) : IRequest<Sample>;
    [Bridge("test.apply", Write = true)] private sealed record ApplyRequest : IRequest<Sample>;
    [Bridge("test.job", Write = true)] private sealed record JobRequest : IJobRequest<Sample>;

    private static readonly Sample Value = new(new DateTime(2026, 12, 10, 8, 30, 5, 987, DateTimeKind.Utc), null, Shade.LightGreen);

    private bool oldRunning;
    private int writes;
    private Func<ReadRequest, Task<Sample>> read = _ => Task.FromResult(Value);
    private readonly List<string> posted = [];

    private Dispatcher Make()
    {
        var calls = new Dispatcher(new WriteGate(() => oldRunning), posted.Add);
        calls.Handle<ReadRequest, Sample>(r => read(r));
        calls.Handle<ApplyRequest, Sample>(_ => { writes++; return Task.FromResult(Value); });
        calls.HandleJob<JobRequest, Sample>((_, _, _) => { writes++; return Task.FromResult(Value); });
        return calls;
    }

    private async Task<JsonElement> Send(string method, string parameters = "{}")
    {
        var reply = await Make().DispatchAsync($$"""{"id":7,"method":"{{method}}","params":{{parameters}}}""");
        return JsonDocument.Parse(reply!).RootElement;
    }

    private static void AssertError(JsonElement reply, string code)
    {
        Assert.False(reply.GetProperty("ok").GetBoolean());
        Assert.Equal(code, reply.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task AnswersWithTheIdAndCamelCaseJsonWithUtcSecondsAndStringEnums()
    {
        var reply = await Send("test.read", """{"name":"x"}""");

        Assert.Equal(
            """{"id":7,"ok":true,"result":{"at":"2026-12-10T08:30:05Z","never":null,"shade":"lightGreen"}}""",
            reply.GetRawText());
    }

    [Theory]
    [InlineData("nope.nothing", "{}")]
    [InlineData("test.read", "{}")]
    [InlineData("test.read", """{"name":null}""")]
    [InlineData("test.read", """{"name":5}""")]
    public async Task RefusesUnknownMethodsAndBadParams(string method, string parameters) =>
        AssertError(await Send(method, parameters), "invalid");

    [Fact]
    public async Task AnExceptionIsAnInternalError()
    {
        read = _ => throw new InvalidOperationException("boom");
        var reply = await Send("test.read", """{"name":"x"}""");

        AssertError(reply, "internal");
        Assert.Equal("boom", reply.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task KeepsTheCodeOfABridgeExceptionAndNamesACancel()
    {
        read = _ => throw new BridgeException("invalid", "no profile 'x'");
        AssertError(await Send("test.read", """{"name":"x"}"""), "invalid");

        read = _ => Task.FromCanceled<Sample>(new CancellationToken(true));
        AssertError(await Send("test.read", """{"name":"x"}"""), "cancelled");
    }

    [Theory]
    [InlineData("test.apply")]
    [InlineData("test.job")]
    public async Task RefusesAWriteWhileTheOldSwitcherRuns(string method)
    {
        oldRunning = true;
        var reply = await Send(method);

        AssertError(reply, "old-switcher-running");
        Assert.Equal("Close the old switcher to make changes.", reply.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(0, writes);
        Assert.Empty(posted);
    }

    [Fact]
    public async Task ReadsStillWorkWhileTheOldSwitcherRunsAndWritesWorkAfterIt()
    {
        oldRunning = true;
        Assert.True((await Send("test.read", """{"name":"x"}""")).GetProperty("ok").GetBoolean());

        oldRunning = false;
        Assert.True((await Send("test.apply")).GetProperty("ok").GetBoolean());
        Assert.Equal(1, writes);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"method":"test.read"}""")]
    [InlineData("[1]")]
    public async Task IgnoresAMessageThatIsNotARequest(string message) => Assert.Null(await Make().DispatchAsync(message));

    [Fact]
    public void RefusesASecondHandlerForAMethod()
    {
        var calls = Make();
        Assert.Throws<ArgumentException>(() => calls.Handle<ReadRequest, Sample>(_ => Task.FromResult(Value)));
    }
}
