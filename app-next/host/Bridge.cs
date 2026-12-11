using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Web.WebView2.Core;
using Switcher.Core;

namespace Switcher;

/// <summary>The JSON of the bridge: camelCase, enums as camelCase strings, times as UTC yyyy-MM-ddTHH:mm:ssZ.</summary>
public static class BridgeJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase), new UtcSeconds() },
    };

    // params only: a missing or null value for a non-nullable one is the caller's mistake
    public static readonly JsonSerializerOptions Params = new(Options) { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    private sealed class UtcSeconds : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            DateTime.Parse(reader.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

        // a time without a kind is already UTC: Core hands out nothing else
        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
            writer.WriteStringValue((value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }
}

/// <summary>
/// UI to C#: {id, method, params}; answer {id, ok, result} or {id, ok, error: {code, message}}. C# to UI: {event, data}. Handlers
/// start on the calling (UI) thread and await their own background work; long work goes to <see cref="Jobs"/>.
/// </summary>
public sealed class Dispatcher
{
    // Prepare reads the params, so that a bad request is refused before any job starts
    private readonly record struct Method(bool Write, bool Locks, bool Job,
        Func<JsonElement, Func<IProgress<CoreProgress>, CancellationToken, Task<object?>>> Prepare);

    private const string WaitingForQueue = "Waiting for a queued action";

    private sealed class Silent : IProgress<CoreProgress>
    {
        public void Report(CoreProgress value) { }
    }

    private readonly Dictionary<string, Method> methods = new();
    private readonly Dictionary<Type, Func<object, IProgress<CoreProgress>, CancellationToken, Task<object?>>> calls = new();
    private readonly WriteGate gate;
    private readonly Action<string> post;

    public Dispatcher(WriteGate gate, Action<string> post)
    {
        this.gate = gate;
        this.post = post;
        Jobs = new Jobs(Emit);
    }

    public Jobs Jobs { get; }

    /// <summary>The page's writes share it; a queued run (UI-43) holds it alone.</summary>
    public WriteLock Writes { get; } = new();

    public bool WritesBlocked => gate.Blocked;

    public IReadOnlyCollection<string> Methods => methods.Keys;

    public void Handle<TRequest, TResult>(Func<TRequest, Task<TResult>> handler) where TRequest : IRequest<TResult>
    {
        calls[typeof(TRequest)] = async (request, _, _) => await handler((TRequest)request);
        Add<TRequest>(false);
    }

    public void HandleJob<TRequest, TResult>(Func<TRequest, IProgress<CoreProgress>, CancellationToken, Task<TResult>> handler) where TRequest : IJobRequest<TResult>
    {
        calls[typeof(TRequest)] = async (request, progress, cancel) => await handler((TRequest)request, progress, cancel);
        Add<TRequest>(true);
    }

    /// <summary>
    /// A call made by the host itself while it holds <see cref="Writes"/>: the write gate decides it as for the page, a job
    /// runs here and ends with its result, and the lock is not taken again.
    /// </summary>
    public async Task<object> InvokeAsync<TRequest>(TRequest request, CancellationToken cancel) where TRequest : notnull
    {
        var bridge = typeof(TRequest).GetCustomAttribute<BridgeAttribute>()!;
        if (bridge.Write) gate.Check();
        return (await calls[typeof(TRequest)](request, new Silent(), cancel))!;
    }

    /// <summary>Pushes an event, a record with <see cref="BridgeEventAttribute"/>. Safe to call from a background thread.</summary>
    public void Emit(object data)
    {
        var name = data.GetType().GetCustomAttribute<BridgeEventAttribute>()?.Name
            ?? throw new ArgumentException($"{data.GetType().Name} has no [BridgeEvent] name");
        post(JsonSerializer.Serialize(new { @event = name, data }, BridgeJson.Options));
    }

    /// <summary>The answer to a request, or null when the message is not one.</summary>
    public async Task<string?> DispatchAsync(string message)
    {
        if (!TryRead(message, out var id, out var name, out var parameters)) return null;
        try
        {
            if (!methods.TryGetValue(name, out var method)) throw new BridgeException(BridgeError.Invalid, $"unknown method '{name}'");
            if (method.Write) gate.Check();
            var work = method.Prepare(parameters);
            object? result;
            if (method.Job)
                result = new JobStarted(Jobs.Start(name, async (progress, cancel) =>
                {
                    using var held = method.Locks
                        ? await Writes.SharedAsync(cancel, () => progress.Report(new CoreProgress(0, 0, WaitingForQueue))) : null;
                    return await work(progress, cancel);
                }));
            else
            {
                using var held = method.Locks ? await Writes.SharedAsync(CancellationToken.None) : null;
                result = await work(new Silent(), CancellationToken.None);
            }
            return JsonSerializer.Serialize(new { id, ok = true, result }, BridgeJson.Options);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { id, ok = false, error = BridgeError.From(ex, name) }, BridgeJson.Options);
        }
    }

    private void Add<TRequest>(bool job)
    {
        var bridge = typeof(TRequest).GetCustomAttribute<BridgeAttribute>()
            ?? throw new ArgumentException($"{typeof(TRequest).Name} has no [Bridge] name");
        var handler = calls[typeof(TRequest)];
        methods.Add(bridge.Method, new Method(bridge.Write, bridge.Write && !bridge.Unlocked, job, parameters =>
        {
            object request = Parse<TRequest>(parameters)!;
            return (progress, cancel) => handler(request, progress, cancel);
        }));
    }

    private static TRequest Parse<TRequest>(JsonElement parameters)
    {
        try { return parameters.Deserialize<TRequest>(BridgeJson.Params) ?? throw new BridgeException(BridgeError.Invalid, "params are missing"); }
        catch (JsonException ex) { throw new BridgeException(BridgeError.Invalid, ex.Message); }
    }

    private static bool TryRead(string message, out int id, out string method, out JsonElement parameters)
    {
        (id, method, parameters) = (0, "", default);
        try
        {
            using var doc = JsonDocument.Parse(message);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("id", out var i) || i.ValueKind != JsonValueKind.Number || !i.TryGetInt32(out id)
                || !root.TryGetProperty("method", out var m) || m.ValueKind != JsonValueKind.String) return false;
            method = m.GetString()!;
            parameters = root.TryGetProperty("params", out var p) ? p.Clone() : JsonSerializer.SerializeToElement(new { });
            return true;
        }
        catch (JsonException) { return false; }
    }
}

/// <summary>The WebView2 side of <see cref="Dispatcher"/>. Messages from any origin but the app's own page are ignored.</summary>
public sealed class Bridge
{
    private readonly CoreWebView2 core;
    private readonly string origin;
    private readonly Control ui;

    public Bridge(CoreWebView2 core, Uri page, Control ui)
    {
        this.core = core;
        this.ui = ui;
        origin = page.GetLeftPart(UriPartial.Authority) + "/";
        Calls = new Dispatcher(new WriteGate(), Post);
        core.WebMessageReceived += OnMessage;
    }

    public Dispatcher Calls { get; }

    private void Post(string json)
    {
        // a job can still report while the window closes
        if (ui.IsDisposed) return;
        if (ui.InvokeRequired) ui.BeginInvoke(() => Post(json));
        else core.PostWebMessageAsJson(json);
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(origin, StringComparison.OrdinalIgnoreCase)) return;
        // a job's first event is posted through BeginInvoke, so it cannot overtake this answer
        if (await Calls.DispatchAsync(e.WebMessageAsJson) is { } reply) Post(reply);
    }
}
