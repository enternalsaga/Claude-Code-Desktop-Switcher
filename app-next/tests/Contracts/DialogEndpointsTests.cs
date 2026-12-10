using System.Text.Json;
using Switcher.Core;
using Switcher.Tests.Core;
using Xunit;

namespace Switcher.Tests.Contracts;

public class DialogEndpointsTests
{
    [Fact]
    public async Task The_picked_folder_is_returned_and_only_an_existing_folder_is_the_start()
    {
        using var temp = new TempFolder();
        var asked = new List<(string Title, string? Initial)>();
        string? answer = temp.Path;
        // a write gate that refuses: picking a folder is not a write
        var calls = new Dispatcher(new WriteGate(() => true), _ => { });
        DialogEndpoints.Register(calls, (title, initial) =>
        {
            asked.Add((title, initial));
            return Task.FromResult<string?>(answer);
        });
        async Task<JsonElement> Pick(string? initial) => JsonDocument.Parse((await calls.DispatchAsync(JsonSerializer.Serialize(
            new { id = 1, method = "dialog.pickFolder", @params = new { title = "Archive folder", initial } })))!).RootElement;

        Assert.Equal(temp.Path, (await Pick(temp.Path)).GetProperty("result").GetProperty("path").GetString());
        answer = null;
        var cancelled = await Pick(Path.Combine(temp.Path, "gone"));

        Assert.True(cancelled.GetProperty("ok").GetBoolean(), cancelled.ToString());
        Assert.False(cancelled.GetProperty("result").TryGetProperty("path", out var path) && path.ValueKind != JsonValueKind.Null);
        Assert.Equal([("Archive folder", temp.Path), ("Archive folder", null)], asked);
    }
}
