using Switcher.Core;

namespace Switcher;

/// <summary>UI-47: Codex chats whose folder is gone, pointed at an existing one through Codex's own app-server.</summary>
[Bridge("codexChats.relocate", Write = true)] public sealed record CodexChatsRelocateRequest(IReadOnlyList<CodexThreadRef> Items, string Folder) : IRequest<CodexRelocateResult>;

public sealed record CodexRelocateResult(IReadOnlyList<CodexRelocateRow> Rows);

public static class CodexRelocateEndpoints
{
    public static void Register(Dispatcher calls, Func<CodexServices>? services = null)
    {
        var get = services ?? CodexServices.Windows;
        calls.Handle<CodexChatsRelocateRequest, CodexRelocateResult>(r => Task.Run(() =>
        {
            var s = get();
            return new CodexRelocateResult(new CodexRelocate(() => s.Profiles.Known(), s.Guard,
                s.Server ?? throw new BridgeException(BridgeError.Internal, "codex app-server cannot be started."),
                m => Console.WriteLine($"codex: {m}")).Apply(r.Items, r.Folder));
        }));
    }
}
