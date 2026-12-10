using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Switcher;

/// <summary>
/// UI to C#: {id, method, params}; answer {id, ok, result | error}. C# to UI: {event, data}. Messages from any origin but the app's
/// own page are ignored. Handlers run on the UI thread and await their own background work.
/// </summary>
public sealed class Bridge
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly CoreWebView2 core;
    private readonly string origin;
    private readonly Control ui;
    private readonly Dictionary<string, Func<JsonElement, Task<object?>>> handlers = new();

    private sealed record Request(int Id, string Method, JsonElement Params);

    public Bridge(CoreWebView2 core, Uri page, Control ui)
    {
        this.core = core;
        this.ui = ui;
        origin = page.GetLeftPart(UriPartial.Authority) + "/";
        core.WebMessageReceived += OnMessage;
    }

    public void Handle(string method, Func<JsonElement, Task<object?>> handler) => handlers[method] = handler;

    /// <summary>Pushes an event to the UI. Safe to call from a background thread.</summary>
    public void Emit(string name, object? data)
    {
        var text = JsonSerializer.Serialize(new { @event = name, data }, Json);
        if (ui.InvokeRequired) ui.BeginInvoke(() => core.PostWebMessageAsJson(text));
        else core.PostWebMessageAsJson(text);
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(origin, StringComparison.OrdinalIgnoreCase)) return;
        Request? request = null;
        try
        {
            request = JsonSerializer.Deserialize<Request>(e.WebMessageAsJson, Json);
            if (request is null) return;
            if (!handlers.TryGetValue(request.Method, out var handler)) throw new InvalidOperationException($"unknown method '{request.Method}'");
            var result = await handler(request.Params);
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new { id = request.Id, ok = true, result }, Json));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"bridge: {request?.Method}: {ex.Message}");
            if (request is not null && !ui.IsDisposed) core.PostWebMessageAsJson(JsonSerializer.Serialize(new { id = request.Id, ok = false, error = ex.Message }, Json));
        }
    }
}
