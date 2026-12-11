using Switcher.Core;

namespace Switcher;

[Bridge("codexChats.archive", Write = true)] public sealed record CodexChatsArchiveRequest(IReadOnlyList<CodexThreadRef> Items) : IRequest<CodexArchiveResult>;
/// <summary><paramref name="Keys"/>: rows of the last storage.scan.</summary>
[Bridge("codexStorage.unarchive", Write = true)] public sealed record CodexStorageUnarchiveRequest(IReadOnlyList<string> Keys) : IRequest<StorageApplyView>;

public sealed record CodexArchiveResult(IReadOnlyList<CodexArchiveRow> Rows);

/// <summary>
/// The Codex list's Archive and the Storage page's Unarchive. Both only ask Codex's app-server; the held Storage scan is
/// told, so that its next action does not refuse the chat as changed.
/// </summary>
public static class CodexArchiveEndpoints
{
    public const string Unarchived = "Unarchived; Codex now lists it as recently updated";

    public static void Register(Dispatcher calls, Func<CodexServices>? services = null, HeldScan? held = null)
    {
        var get = services ?? CodexServices.Windows;
        var scan = held ?? HeldScan.Shared;
        calls.Handle<CodexChatsArchiveRequest, CodexArchiveResult>(r => Task.Run(() => new CodexArchiveResult(Apply(get(), scan, r.Items, archive: true))));
        calls.Handle<CodexStorageUnarchiveRequest, StorageApplyView>(r => Task.Run(() => Unarchive(get(), scan, r.Keys)));
    }

    private static IReadOnlyList<CodexArchiveRow> Apply(CodexServices s, HeldScan held, IReadOnlyList<CodexThreadRef> items, bool archive)
    {
        var rows = new CodexArchive(() => s.Profiles.Known(), s.Guard,
            s.Server ?? throw new BridgeException(BridgeError.Internal, "codex app-server cannot be started."),
            m => Console.WriteLine($"codex: {m}")).Apply(items, archive);
        foreach (var row in rows.Where(r => r.Status == "done"))
            held.Change(scan => StorageInventory.CodexArchived(scan, row.ProfileId, row.ChatId, archive, row.Rollout));
        return rows;
    }

    private static StorageApplyView Unarchive(CodexServices s, HeldScan held, IReadOnlyList<string> keys)
    {
        var scan = held.Last ?? throw new BridgeException(BridgeError.Invalid, "Scan first.");
        var sessions = keys.Select(k => (Key: k, Session: scan.Sessions.FirstOrDefault(x => x.Key == k && x.Harness == "codex" && x.Profiles.Count > 0))).ToList();
        var found = sessions.Where(x => x.Session is not null).Select(x => x.Session!).ToList();
        var done = Apply(s, held, found.Select(x => new CodexThreadRef(x.Profiles[0].Id, x.Id)).ToList(), archive: false);
        var results = found.Zip(done, (session, row) => new StorageResultItem(session.Key, session.Title, row.Status,
            row.Status == "done" ? Unarchived : Words(row.Reason))).ToList();
        results.AddRange(sessions.Where(x => x.Session is null).Select(x => new StorageResultItem(x.Key, x.Key, "skipped", StorageInventory.NoLongerThere)));
        return new(results, false);
    }

    private static string Words(string reason) => reason switch
    {
        "no-profile" => "That profile is not there any more",
        "profile-running" => "The profile is running",
        "row-gone" => "The chat is not there any more",
        "not-archived" => "It is not archived",
        "file-in-use" => "Another program has its file open",
        _ => reason,
    };
}
