using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ZstdSharp;

namespace Switcher.Core;

public sealed partial class StorageClearer
{
    private const string Cleared = "(cleared)";

    // thread_history_1.sqlite of codex 0.174, the cache every thread shares: anything else there could hold history
    private static readonly Dictionary<string, string> HistoryTables = new()
    {
        ["_sqlx_migrations"] = "version description installed_on success checksum execution_time",
        ["thread_history_projection_state"] = "thread_id next_rollout_byte_offset next_rollout_ordinal",
        ["thread_items"] = "thread_id turn_id item_id rollout_ordinal created_at_ms item_json item_type updated_at_ordinal started_at_ms completed_at_ms",
        ["thread_realtime_items"] = "thread_id item_id rollout_ordinal created_at_ms item_type item_json",
        ["thread_turns"] = "thread_id turn_id rollout_ordinal status error_json started_at completed_at duration_ms first_user_item_id " +
            "final_agent_item_id rollout_byte_offset rollout_end_ordinal rollout_end_byte_offset root_turn_id",
    };

    // state_5.sqlite has much more; only what is read or written here is asked for, and its migrations pin the rest
    private static readonly Dictionary<string, string> StateTables = new() { ["threads"] = "id rollout_path title first_user_message history_mode" };

    // the _sqlx_migrations versions of codex 0.174, 1 to this number
    private const int StateMigrations = 64, HistoryMigrations = 9;

    // rows of state_5 that belong to one thread, and the column that names it; a table may be missing. An explicit list is
    // enough: the gates pin the migrations of the schema it was read from
    private static readonly (string Table, string Column)[] ThreadRows =
    [
        ("thread_spawn_edges", "parent_thread_id"), ("thread_spawn_edges", "child_thread_id"), ("thread_read_receipts", "thread_id"),
        ("thread_dynamic_tools", "thread_id"), ("thread_attachments", "thread_id"),
    ];

    private static readonly string[] CachedTables = ["thread_items", "thread_turns", "thread_realtime_items", "thread_history_projection_state"];

    /// <summary>
    /// The chat's rollout becomes its session_meta and one placeholder message, its rows leave the history cache and its title
    /// is replaced. Null when the files are not the ones this was built for: then Codex is asked to revert the chat.
    /// Both databases are shared by every chat and can be gigabytes, so each is edited where it is, in one transaction, and
    /// only the rollout is copied. Only the active rollout is replaced: an older one left by a revert keeps its text. A
    /// compressed twin of a plain rollout goes to the Recycle Bin with it. A thread whose rollout is gone altogether has
    /// only its cache rows and its title to lose.
    /// </summary>
    private StorageResult? ClearCodexFiles(StorageSession session, string home, CancellationToken cancel)
    {
        if (!DirectFiles(session, home, out var rollout, out var mode, out var busy))
            return busy.Length > 0 ? StorageArchiver.Skip(session, busy) : null;
        var state = Path.Combine(home, "state_5.sqlite");
        var history = Path.Combine(home, "thread_history_1.sqlite");
        var cached = File.Exists(history);
        if (rollout.Length == 0) return ForgetCacheOnly(session, state, history);
        if (Emptied(rollout, mode, session.Id) is not var (lines, already)) return null;
        var originals = RolloutFiles(rollout);
        if (already && originals.Count == 1) return StorageArchiver.Skip(session, "already-empty");

        var temp = $"{rollout}.{Guid.NewGuid():N}.clearing";
        var erased = true;
        try
        {
            Write(temp, lines, Packed(rollout));
            cancel.ThrowIfCancellationRequested();
            // until the rollout is replaced Codex can rebuild these rows from it
            if (cached && !Forget(history, session.Id, out erased)) return StorageArchiver.Skip(session, CodexBusy);
            ClearSwap.Run(originals, () =>
            {
                Recycle(session, originals);
                File.Move(temp, rollout);
            });
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }

        // last: if it fails, the chat is already empty and only its old title is left
        List<string> warnings = [];
        erased &= ClearTitle(state, session.Id, warnings);
        var reason = "the preview in Codex's list still shows the first message";
        if (!erased) reason += LaterErase;
        return new StorageResult(session.Key, true, false, reason, warnings);
    }

    /// <summary>
    /// Whether Codex's cache is all there is of this chat: a threads row whose rollout is gone, behind the gates of the direct
    /// edit. Clear empties such a chat and Delete removes it. Throws when the databases are too busy to tell.
    /// </summary>
    public bool CacheOnly(StorageSession session)
    {
        if (session.Harness != "codex" || session.Parts.Any(p => p.Role == "rollout" && File.Exists(p.Path))) return false;
        var direct = DirectFiles(session, CodexHome(session), out var rollout, out _, out var busy);
        if (busy == CodexBusy) throw new SqliteBusyException(busy);
        return direct && rollout.Length == 0;
    }

    /// <summary>
    /// Removes such a chat for good, in place: its cache rows, then its row and what points to it. A state database that is
    /// busy after the cache is done leaves the row, and deleting again finishes it.
    /// </summary>
    internal void DeleteCacheOnly(StorageSession session)
    {
        var home = CodexHome(session);
        var state = Path.Combine(home, "state_5.sqlite");
        var history = Path.Combine(home, "thread_history_1.sqlite");
        try
        {
            List<(string Table, string Column)> rows;
            // asked before anything is changed
            using (var look = new SqliteWriter(state, readOnly: true, BusyTimeoutMs))
            {
                var tables = look.Query("select name from sqlite_master where type = 'table'");
                rows = ThreadRows.Where(r => tables.Contains(r.Table)).ToList();
                if (rows.Any(r => !look.Query($"select name from pragma_table_info('{r.Table}')").Contains(r.Column)))
                    throw new StorageException("remove-refused: this Codex database is not one Delete knows.");
            }
            if (File.Exists(history) && !Forget(history, session.Id, out _)) throw new SqliteBusyException(CodexBusy);
            using var edit = new SqliteWriter(state, busyTimeoutMs: BusyTimeoutMs);
            ZeroWhatIsDeleted(edit);
            edit.Transaction(() =>
            {
                foreach (var (table, column) in rows) edit.Query($"delete from {table} where {column} = ?", session.Id);
                edit.Query("delete from threads where id = ?", session.Id);
            });
            edit.TryCheckpoint();
        }
        catch (SqliteBusyException) { throw new SqliteBusyException(CodexBusy); }
    }

    // nothing on disk but the cache: no rollout to write, and nothing for the Recycle Bin
    private StorageResult ForgetCacheOnly(StorageSession session, string state, string history)
    {
        bool cached;
        try { cached = HasCache(history, session.Id); }
        catch (SqliteBusyException) { return StorageArchiver.Skip(session, CodexBusy); }
        if (!cached) return StorageArchiver.Skip(session, "already-empty");
        if (!Forget(history, session.Id, out var erased)) return StorageArchiver.Skip(session, CodexBusy);
        List<string> warnings = [];
        erased &= ClearTitle(state, session.Id, warnings);
        var reason = "only Codex's cached copy existed; it is removed";
        if (!erased) reason += LaterErase;
        return new StorageResult(session.Key, true, false, reason, warnings) { FreesNoSpace = true };
    }

    private bool HasCache(string history, string thread)
    {
        if (!File.Exists(history)) return false;
        using var look = new SqliteWriter(history, readOnly: true, BusyTimeoutMs);
        return CachedTables.Any(table => look.Query($"select 1 from {table} where thread_id = ? limit 1", thread).Count > 0);
    }

    // false while the old title still waits for a checkpoint
    private bool ClearTitle(string state, string thread, List<string> warnings)
    {
        try
        {
            using var edit = new SqliteWriter(state, busyTimeoutMs: BusyTimeoutMs);
            ZeroWhatIsDeleted(edit);
            edit.Transaction(() => edit.Query("update threads set title = ?, first_user_message = ? where id = ?", Cleared, Cleared, thread));
            return edit.TryCheckpoint();
        }
        catch (IOException ex) { warnings.Add($"The chat is cleared, but its title could not be updated: {ex.Message}"); }
        return true;
    }

    /// <summary>
    /// The read-only gates of the direct edit. True with an empty <paramref name="rollout"/>: the thread has no rollout file. False with no <paramref name="busy"/> reason: these are not files it was built
    /// for, and Codex is asked instead.
    /// </summary>
    private bool DirectFiles(StorageSession session, string home, out string rollout, out string mode, out string busy)
    {
        (rollout, mode, busy) = ("", "", "");
        var state = Path.Combine(home, "state_5.sqlite");
        if (!File.Exists(state)) return false;
        var history = Path.Combine(home, "thread_history_1.sqlite");
        // that Codex holds the databases is no reason to refuse: every chat shares them
        try
        {
            using var look = new SqliteWriter(state, readOnly: true, BusyTimeoutMs);
            if (!ClearSwap.Schema(look, StateTables, exact: false) || !Migrated(look, StateMigrations)) return false;
            if (look.Query("select rollout_path from threads where id = ?", session.Id) is not [var path]) return false;
            mode = look.Query("select history_mode from threads where id = ?", session.Id)[0];
            if (mode is not ("paginated" or "legacy")) return false;
            // Codex compresses an older rollout and leaves rollout_path naming the .jsonl
            rollout = CodexChats.ResolveRollout(path) ?? "";
            var named = rollout.Length > 0 ? rollout : CodexChats.FromCodexPath(path);
            if (!named.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) && !named.EndsWith(".jsonl.zst", StringComparison.OrdinalIgnoreCase)) return false;
            if (!StorageGuard.PathAllowed(named, [Path.Combine(home, "sessions")])) return false;
            // another file of this thread: the cache is not the only copy, and Codex knows what to do with it
            if (rollout.Length == 0 && session.Parts.Any(p => p.Role == "rollout" && File.Exists(p.Path))) return false;
            if (File.Exists(history))
            {
                using var cache = new SqliteWriter(history, readOnly: true, BusyTimeoutMs);
                if (!ClearSwap.Schema(cache, HistoryTables, exact: true) || !Migrated(cache, HistoryMigrations)) return false;
            }
        }
        catch (SqliteBusyException)
        {
            busy = CodexBusy;
            return false;
        }
        if (rollout.Length == 0 || !RolloutFiles(rollout).Any(machine.Locked)) return true;
        busy = CodexOpen;
        return false;
    }

    // Only this thread's rows, in one transaction; no VACUUM, the freed pages are used again. False: another process kept the
    // write lock, and nothing is changed. erased is false while the old pages still wait for a checkpoint.
    private bool Forget(string history, string thread, out bool erased)
    {
        erased = false;
        using var edit = new SqliteWriter(history, busyTimeoutMs: BusyTimeoutMs);
        try
        {
            ZeroWhatIsDeleted(edit);
            edit.Transaction(() =>
            {
                foreach (var table in CachedTables) edit.Query($"delete from {table} where thread_id = ?", thread);
            });
        }
        catch (SqliteBusyException) { return false; }
        // no integrity_check: it reads the whole cache, gigabytes, for every chat, and the transaction is all or nothing
        erased = edit.TryCheckpoint();
        return true;
    }

    // so that deleted text does not stay readable in free space; per connection, and the checkpoint after it empties the -wal
    private static void ZeroWhatIsDeleted(SqliteWriter database) => database.Query("PRAGMA secure_delete = ON");

    private static bool Migrated(SqliteWriter database, int count) =>
        database.Query("select version from _sqlx_migrations order by version").SequenceEqual(Enumerable.Range(1, count).Select(n => n.ToString()));

    // the rollout and, when it is plain, a .zst of it that is still there and still holds the whole chat
    private static List<string> RolloutFiles(string rollout) => File.Exists(rollout + ".zst") ? [rollout, rollout + ".zst"] : [rollout];

    private const string LaterErase = "; deleted text is erased from the file at Codex's next checkpoint";

    private static bool Packed(string rollout) => rollout.EndsWith(".zst", StringComparison.OrdinalIgnoreCase);

    // line by line, so that a large rollout is not held in memory
    private static IEnumerable<string> RolloutLines(string rollout)
    {
        using var file = File.OpenRead(rollout);
        using Stream stream = Packed(rollout) ? new DecompressionStream(file) : file;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line) yield return line;
    }

    // in the format Codex chose for the file
    private static void Write(string path, string lines, bool packed)
    {
        using var file = File.Create(path);
        using Stream stream = packed ? new CompressionStream(file) : file;
        stream.Write(new UTF8Encoding(false).GetBytes(lines));
    }

    /// <summary>
    /// The new rollout: the session_meta line as it is and the first user message reading "(cleared)". Null when the file is
    /// not of that thread, has no such message or cannot be decompressed; <c>Already</c> when there is nothing more than that in it.
    /// </summary>
    private static (string Lines, bool Already)? Emptied(string rollout, string mode, string thread)
    {
        string? meta = null;
        var count = 0;
        JsonObject? message = null;
        var already = false;
        try
        {
            foreach (var line in RolloutLines(rollout))
            {
                if (line.Length == 0) continue;
                count++;
                if (message is not null) return (meta + "\n" + message.ToJsonString() + "\n", false);
                JsonObject? source;
                try { source = JsonNode.Parse(line) as JsonObject; }
                catch (JsonException) { source = null; }
                if (meta is null)
                {
                    if (source is null || Text(source, "type") != "session_meta" || Text(source["payload"] as JsonObject, "id") != thread) return null;
                    meta = line;
                    continue;
                }
                if (source is null || Text(source, "type") != "event_msg" || source["payload"] is not JsonObject payload) continue;
                if (Blank(payload, mode) is not { } wasCleared) continue;
                message = source;
                already = wasCleared && count == 2;
            }
        }
        // damaged or cut short: Codex is asked instead
        catch (Exception ex) when (ex is ZstdException or EndOfStreamException) { return null; }
        return message is null ? null : (meta + "\n" + message.ToJsonString() + "\n", already);
    }

    // replaces the text of a user message in place; null for any other event, true when it already read "(cleared)"
    private static bool? Blank(JsonObject payload, string mode)
    {
        if (mode == "legacy")
        {
            if (Text(payload, "type") != "user_message") return null;
            var before = Text(payload, "message");
            payload["message"] = Cleared;
            foreach (var name in new[] { "images", "local_images", "text_elements" })
                if (payload[name] is JsonArray) payload[name] = new JsonArray();
            return before == Cleared;
        }
        if (Text(payload, "type") != "item_completed" || payload["item"] is not JsonObject item || Text(item, "type") != "UserMessage") return null;
        var was = item["content"] is JsonArray { Count: 1 } content && Text(content[0] as JsonObject, "text") == Cleared;
        item["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = Cleared, ["text_elements"] = new JsonArray() });
        return was;
    }
}
