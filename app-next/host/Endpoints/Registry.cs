using System.Diagnostics;
using Switcher.Core;

namespace Switcher;

/// <summary>What the endpoints need from the window. Nothing here is touched while registering, so tests need no window.</summary>
public sealed record HostContext(Stopwatch Started, Func<nint> WindowHandle, Func<string, string?, Task<string?>>? PickFolder = null);

/// <summary>Every handler is registered here, one line per endpoint file.</summary>
public static class Registry
{
    public static RunQueue Register(Dispatcher calls, HostContext host)
    {
        calls.Handle<JobCancelRequest, JobCancelResult>(r => Task.FromResult(new JobCancelResult(calls.Jobs.Cancel(r.JobId))));
        AppEndpoints.Register(calls, host);
        MissingEndpoints.Register(calls);
        ChatsEndpoints.Register(calls);
        AllChatsEndpoints.Register(calls);
        ChatOpsEndpoints.Register(calls);
        QuotaEndpoints.Register(calls);
        SyncEndpoints.Register(calls);
        SettingsEndpoints.Register(calls);
        ProfileWriteEndpoints.Register(calls);
        ProfileEndpoints.Register(calls);
        StorageEndpoints.Register(calls);
        CodexEndpoints.Register(calls);
        CodexArchiveEndpoints.Register(calls);
        CodexRelocateEndpoints.Register(calls);
        AntigravityEndpoints.Register(calls);
        McpEndpoints.Register(calls);
        StorageWriteEndpoints.Register(calls);
        CutoverEndpoints.Register(calls);
        DialogEndpoints.Register(calls, host.PickFolder ?? ((_, _) => Task.FromResult<string?>(null)));
        MirrorEndpoints.Register(calls);
        ChatFileEndpoints.Register(calls);
        return QueueEndpoints.Register(calls);
    }
}
