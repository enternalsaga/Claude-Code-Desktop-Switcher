using System.Diagnostics;
using System.Text.Json;
using Switcher.Core;

namespace Switcher;

[Bridge("chatFile.info")] public sealed record ChatFileInfoRequest(string Harness, string ProfileId, string ChatId) : IRequest<ChatFileInfo>;
// they only open Explorer
[Bridge("chatFile.openFolder")] public sealed record ChatOpenFolderRequest(string Harness, string ProfileId, string ChatId) : IRequest<ChatFileResult>;
[Bridge("chatFile.reveal")] public sealed record ChatRevealRequest(string Harness, string ProfileId, string ChatId) : IRequest<ChatFileResult>;
// reads the chats; it writes new files into the folder the user picked and nothing else
[Bridge("chatFile.export")] public sealed record ChatExportRequest(string Harness, IReadOnlyList<ChatExportItem> Chats, string Folder) : IJobRequest<ChatExportResult>;

public sealed record ChatExportItem(string ProfileId, string ChatId);
/// <summary>A null reason means the action can be used.</summary>
public sealed record ChatFileInfo(string SessionId, string? FolderWhy, string? FileWhy);
public sealed record ChatFileResult(string Status, string? Reason = null);
public sealed record ChatExportRow(string ChatId, string Title, string Status, string? File = null, string? Reason = null);
public sealed record ChatExportResult(IReadOnlyList<ChatExportRow> Rows);

/// <summary>A chat of a list read before, with its file. <paramref name="Read"/> is null when no reader takes the file.</summary>
public sealed record ChatFile(string SessionId, string Title, string? Cwd, double? LastActive, string Harness, string Profile,
    string? Path, Func<List<TranscriptEntry>>? Read);

/// <summary>What the chat file actions work with. Tests give temp folders and a fake Explorer.</summary>
/// <param name="Find">The chat behind a row; null when its list does not hold it.</param>
/// <param name="Start">A program and its argument line.</param>
public sealed record ChatFileServices(Func<string, string, string, ChatFile?> Find, Action<string, string> Start)
{
    public static ChatFileServices Windows()
    {
        var projects = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
        return new ChatFileServices(
            (harness, profileId, chatId) => ChatFileEndpoints.Find(harness, profileId, chatId, projects),
            (program, arguments) => Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false })?.Dispose());
    }
}

/// <summary>Open folder, Reveal file, Copy id and Export Markdown of a chat row. The chats are only read.</summary>
public static class ChatFileEndpoints
{
    private const string Gone = "The chat is not in the list any more. Refresh it.";
    private const string NoFolder = "This chat has no folder.", FolderGone = "The folder no longer exists.";
    private const string NoFile = "No transcript file was found.";

    public static void Register(Dispatcher calls, Func<ChatFileServices>? services = null)
    {
        // made on the first call: registering touches nothing
        var s = new Lazy<ChatFileServices>(services ?? ChatFileServices.Windows);
        calls.Handle<ChatFileInfoRequest, ChatFileInfo>(r => Task.Run(() =>
            s.Value.Find(r.Harness, r.ProfileId, r.ChatId) is { } chat
                ? new ChatFileInfo(chat.SessionId, FolderWhy(chat), chat.Path is null ? NoFile : null)
                : new ChatFileInfo("", Gone, Gone)));
        calls.Handle<ChatOpenFolderRequest, ChatFileResult>(r => Task.Run(() => Open(s.Value, s.Value.Find(r.Harness, r.ProfileId, r.ChatId),
            FolderWhy, chat => $"\"{chat.Cwd!.Replace('/', '\\')}\"")));
        calls.Handle<ChatRevealRequest, ChatFileResult>(r => Task.Run(() => Open(s.Value, s.Value.Find(r.Harness, r.ProfileId, r.ChatId),
            chat => chat.Path is null || !File.Exists(chat.Path) ? NoFile : null, chat => $"/select,\"{chat.Path}\"")));
        calls.HandleJob<ChatExportRequest, ChatExportResult>((r, progress, cancel) => Task.FromResult(Export(s.Value, r, progress, cancel)));
    }

    private static string? FolderWhy(ChatFile chat) =>
        string.IsNullOrEmpty(chat.Cwd) ? NoFolder : Directory.Exists(chat.Cwd) ? null : FolderGone;

    private static ChatFileResult Open(ChatFileServices s, ChatFile? chat, Func<ChatFile, string?> why, Func<ChatFile, string> arguments)
    {
        if (chat is null) return new("failed", Gone);
        if (why(chat) is { } reason) return new("failed", reason);
        try
        {
            s.Start("explorer.exe", arguments(chat));
            return new("done");
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return new("failed", ex.Message); }
    }

    private static ChatExportResult Export(ChatFileServices s, ChatExportRequest r, IProgress<CoreProgress> progress, CancellationToken cancel)
    {
        if (!Directory.Exists(r.Folder)) throw new BridgeException(BridgeError.Invalid, "That folder does not exist.");
        var rows = new List<ChatExportRow>();
        foreach (var item in r.Chats)
        {
            cancel.ThrowIfCancellationRequested();
            var title = item.ChatId;
            try
            {
                if (s.Find(r.Harness, item.ProfileId, item.ChatId) is not { } chat) rows.Add(new(item.ChatId, title, "failed", Reason: Gone));
                else if (chat.Path is null || chat.Read is null)
                    rows.Add(new(item.ChatId, chat.Title, "failed", Reason: chat.Path is null ? NoFile : "This chat's file is encrypted and has no transcript."));
                else
                {
                    title = chat.Title;
                    var head = new MarkdownChat(chat.SessionId, chat.Title, chat.Harness, chat.Profile, chat.Cwd, null, chat.LastActive);
                    var file = ExportMarkdown.Write(r.Folder, ExportMarkdown.FileName(chat.Title, chat.SessionId), ExportMarkdown.Create(head, chat.Read()));
                    rows.Add(new(item.ChatId, chat.Title, "done", file));
                }
            }
            // one chat that cannot be read or written does not stop the others
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or BridgeException)
            {
                rows.Add(new(item.ChatId, title, "failed", Reason: ex.Message));
            }
            progress.Report(new CoreProgress(rows.Count, r.Chats.Count, ""));
        }
        return new(rows);
    }

    /// <summary>The row of a list read before, resolved to its transcript, rollout or conversation file.</summary>
    internal static ChatFile? Find(string harness, string profileId, string chatId, string claudeProjects)
    {
        bool Same(string id) => id.Equals(chatId, StringComparison.OrdinalIgnoreCase);
        ListedChat? Listed(ChatSnapshot? snapshot) => snapshot?.Chats.FirstOrDefault(c => Same(c.ChatId));
        switch (harness)
        {
            case "claude":
                // a command line chat has no profile
                if (Listed(profileId.Length == 0 ? AllChatsEndpoints.CommandLine : ChatsEndpoints.Cached(profileId)) is not { } chat) return null;
                var name = profileId.Length == 0 ? "" : ProfilesList.Local().Get(skipStatus: true)
                    .FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase))?.Name ?? profileId;
                return Claude(chat, name, claudeProjects);
            case "codex":
                if (Listed(CodexEndpoints.Cached(profileId)) is not { } thread) return null;
                var codex = CodexServices.Windows().Profiles.Known().FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
                return codex is null ? null : Codex(thread, codex.Name, MirrorServices.CodexChat(codex, thread.ChatId)?.RolloutPath);
            case "agy":
                if (Listed(AntigravityEndpoints.Cached(profileId)) is not { } talk) return null;
                var app = AgyServices.Windows().Profiles.Get().FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
                return app is null ? null : Antigravity(talk, app.Name, app.DataDir);
            default: return null;
        }
    }

    public static ChatFile Claude(ListedChat chat, string profile, string projects)
    {
        var session = chat.Cli is { Length: > 0 } cli ? cli : chat.ChatId;
        // a session continued under another folder has a file in both: the newest
        var path = session.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !Directory.Exists(projects) ? null
            : new DirectoryInfo(projects).GetDirectories().Select(d => new FileInfo(Path.Combine(d.FullName, session + ".jsonl")))
                .Where(f => f.Exists).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
        return new(session, chat.Title, chat.Cwd, chat.Activity, "Claude", profile, path, path is null ? null : () => ClaudeExport.Entries(path));
    }

    public static ChatFile Codex(ListedChat chat, string profile, string? rollout)
    {
        var path = rollout is null ? null : File.Exists(rollout) ? rollout : File.Exists(rollout + ".zst") ? rollout + ".zst" : null;
        return new(chat.ChatId, chat.Title, chat.Cwd, chat.Activity, "Codex", profile, path, path is null ? null : () => CodexRollout.Entries(path));
    }

    /// <summary>The transcript the app writes beside a conversation is read first; else the database. An old .pb is encrypted.</summary>
    public static ChatFile Antigravity(ListedChat chat, string profile, string dataDir)
    {
        var id = chat.ChatId;
        var plain = id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        var path = !plain ? null : new[] { ".db", ".pb" }.Select(e => Path.Combine(dataDir, "conversations", id + e)).FirstOrDefault(File.Exists);
        var transcript = plain ? Path.Combine(dataDir, "brain", id, ".system_generated", "logs", "transcript.jsonl") : "";
        Func<List<TranscriptEntry>>? read = File.Exists(transcript) ? () => AgyTranscript.Read(transcript).Entries
            : path?.EndsWith(".db", StringComparison.OrdinalIgnoreCase) == true ? () => FromDatabase(path) : null;
        return new(id, chat.Title, chat.Cwd, chat.Activity, "Antigravity", profile, path, read);
    }

    // read from a copy: the app may be writing the database
    private static List<TranscriptEntry> FromDatabase(string database)
    {
        var snapshot = SqliteReader.Snapshot(database, null);
        try { return AgyProto.Entries(snapshot); }
        finally { SqliteReader.Remove(snapshot); }
    }
}
