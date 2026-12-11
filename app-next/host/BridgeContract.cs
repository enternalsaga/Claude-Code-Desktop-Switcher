namespace Switcher;

// What the UI and the host say to each other. The request records live in Endpoints\<Area>Endpoints.cs; ui\src\generated\contracts.ts
// is written from them and from their result records by tests\Contracts.

/// <summary>A method the UI can call, named area.verb. <see cref="Write"/> methods are refused while the old switcher runs.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class BridgeAttribute(string method) : Attribute
{
    public string Method { get; } = method;
    public bool Write { get; init; }
    /// <summary>A write that does not take the write lock: it only changes the queue (UI-43).</summary>
    public bool Unlocked { get; init; }
}

/// <summary>An event the host pushes to the UI.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class BridgeEventAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>A request answered with its result.</summary>
public interface IRequest<TResult>;

/// <summary>Long work: answered with <see cref="JobStarted"/> at once; the result arrives in job.done.</summary>
public interface IJobRequest<TResult>;

public sealed record JobStarted(string JobId);

[BridgeEvent("job.progress")] public sealed record JobProgressEvent(string JobId, int Done, int Total, string Text);
[BridgeEvent("job.done")] public sealed record JobDoneEvent(string JobId, bool Ok, object? Result, BridgeError? Error);

/// <summary>
/// Only for old-switcher-running, cancelled, invalid and internal. An expected outcome (refused, skipped, would-do) is not an error:
/// it is a status inside the result.
/// </summary>
public sealed record BridgeError(string Code, string Message)
{
    public const string OldSwitcherRunning = "old-switcher-running";
    public const string Cancelled = "cancelled";
    public const string Invalid = "invalid";
    public const string Internal = "internal";

    /// <summary>The error of an exception. Anything unexpected is a bug: it is logged with the method name.</summary>
    public static BridgeError From(Exception ex, string method)
    {
        if (ex is BridgeException known) return new(known.Code, known.Message);
        if (ex is OperationCanceledException) return new(Cancelled, "Cancelled.");
        Console.WriteLine($"bridge: {method}: {ex}");
        return new(Internal, ex.Message);
    }
}

public sealed class BridgeException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
