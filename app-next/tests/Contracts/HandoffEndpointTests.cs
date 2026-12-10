using System.Text.Json;
using Switcher;
using Switcher.Core;

namespace Switcher.Tests.Contracts;

/// <summary>harness.handoff with doubles: no clipboard, no app and no link is touched.</summary>
public sealed class HandoffEndpointTests
{
    private readonly List<string> done = [];
    private bool oldRunning;

    private async Task<JsonElement> Send(string harness, string? url = null, string launch = "started")
    {
        var calls = new Dispatcher(new WriteGate(() => oldRunning), _ => { });
        ChatOpsEndpoints.RegisterHandoff(calls, () => new HandoffServices(
            text => done.Add("copy " + text),
            link => done.Add("open " + link),
            (app, id) =>
            {
                done.Add($"launch {app} {id}");
                return Task.FromResult(new ProfileRunResult(launch));
            }));
        var request = JsonSerializer.Serialize(new { id = 1, method = "harness.handoff", @params = new { harness, profileId = "work", prompt = "Continue", url } });
        return JsonDocument.Parse((await calls.DispatchAsync(request))!).RootElement.Clone();
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    [InlineData("antigravity")]
    public async Task The_prompt_is_copied_and_the_target_opened(string harness)
    {
        var answer = await Send(harness);

        Assert.Equal("started", answer.GetProperty("result").GetProperty("status").GetString());
        Assert.Equal(["copy Continue", $"launch {harness} work"], done);
    }

    [Fact]
    public async Task A_Codex_link_opens_the_new_chat_instead_of_a_launch()
    {
        await Send("codex", "codex://threads/new?prompt=Continue");
        Assert.Equal(["copy Continue", "open codex://threads/new?prompt=Continue"], done);
    }

    [Theory]
    [InlineData("codex", "https://example.com/")]
    [InlineData("codex", @"C:\Windows\System32\cmd.exe")]
    [InlineData("claude", "codex://threads/new?prompt=x")]
    public async Task No_other_link_is_opened(string harness, string url)
    {
        var answer = await Send(harness, url);

        Assert.True(answer.TryGetProperty("error", out _));
        Assert.Empty(done);
    }

    // the dispatcher is called on the window's thread: the clipboard, the process list and a window search must not hold it
    [Fact]
    public async Task It_runs_off_the_caller()
    {
        var used = new List<int>();
        var calls = new Dispatcher(new WriteGate(() => false), _ => { });
        ChatOpsEndpoints.RegisterHandoff(calls, () => new HandoffServices(
            _ => used.Add(Environment.CurrentManagedThreadId),
            _ => { },
            (_, _) =>
            {
                used.Add(Environment.CurrentManagedThreadId);
                return Task.FromResult(new ProfileRunResult("started"));
            }));

        // a thread of its own stands for the window's: the pool can never give it work
        Task<string?>? answer = null;
        var window = new Thread(() => answer = calls.DispatchAsync("""{"id":1,"method":"harness.handoff","params":{"harness":"claude","profileId":"work","prompt":"Continue","url":null}}"""));
        var caller = window.ManagedThreadId;
        window.Start();
        window.Join();
        await answer!;

        Assert.Equal(2, used.Count);
        Assert.DoesNotContain(caller, used);
    }

    [Fact]
    public async Task It_is_refused_while_the_old_switcher_runs()
    {
        oldRunning = true;
        Assert.True((await Send("claude")).TryGetProperty("error", out _));
        Assert.Empty(done);
    }
}
