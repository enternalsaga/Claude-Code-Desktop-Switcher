using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>Action: push or same. RetentionDeletes: this machine's bundle files the push removes afterwards.</summary>
public sealed record SyncPushItem(string ChatId, string ChatKey, string Title, string Action, IReadOnlyList<string> RetentionDeletes);

public sealed record SyncPushPlan(string ProfileId, IReadOnlyList<SyncPushItem> Rows);

/// <summary>Status: pushed, same or failed.</summary>
public sealed record SyncPushRow(string ChatKey, string Status, string Reason = "", string? BundleId = null);

/// <summary>Action: new, update, same or diverged.</summary>
public sealed record SyncPullItem(string ChatKey, string Title, string Action, string BundleId, string MachineId, string MachineName, string PushedAt);

public sealed record SyncPullPlan(string ProfileId, IReadOnlyList<SyncPullItem> Rows);

/// <summary>
/// Status: copied, updated, renamed or exists (imported), same, cancelled, pushed-mine, handoff (Path and Prompt), needs-root
/// (Root: ask for that folder, set it, pull again), row-gone, skipped or failed.
/// </summary>
public sealed record SyncPullRow(string ChatKey, string Status, string Reason = "", string? Root = null, bool CwdMissing = false,
    string? Path = null, string? Prompt = null);

/// <summary>
/// Push and pull from the user's side (src\Ui.Sync.ps1 and Harness.Sync.Plan.ps1), Claude chats only for now. A plan writes
/// nothing; an apply does only what its plan listed. The passphrase is only asked for by setup and never logged.
/// </summary>
public sealed class SyncService(SyncSettings settings, string switcherHome, Func<IReadOnlyList<ChatProfile>> profiles, string claudeHome,
    SafeWriter writer, IProfileState state, Action<string>? log = null, int retryDelayMs = 200)
{
    private const int Keep = 3;
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly SyncOrigins origins = new(switcherHome);

    private string KeyCache => Path.Combine(switcherHome, "sync-key.bin");
    private string HandoffFolder => Path.Combine(switcherHome, "handoff");

    private SyncStore Store(string root) => new(root, settings, switcherHome, log, retryDelayMs);

    // ---- setup and session ----------------------------------------------------------------------------------------------

    /// <summary>What is wrong with what was typed in the setup dialog; empty when fine. Never holds the passphrase.</summary>
    public static IReadOnlyList<string> SetupProblems(string passphrase, string confirmation, bool acknowledged, bool existing)
    {
        var problems = new List<string>();
        if (passphrase.Length == 0) problems.Add("Type the passphrase.");
        if (existing) return problems;
        if (passphrase.Length is > 0 and < 12) problems.Add("The passphrase needs at least 12 characters.");
        if (passphrase != confirmation) problems.Add("The two passphrases are not the same.");
        if (!acknowledged) problems.Add("Tick the box to confirm you understand that a lost passphrase cannot be recovered.");
        return problems;
    }

    /// <summary>
    /// Saves the folder choice (one of the two), creates or joins the sync folder and keeps the key on this machine. When
    /// anything fails the previous settings come back and no key is kept.
    /// </summary>
    public (string Root, bool FirstMachine) Setup(string? driveToken, string? customPath, string passphrase,
        int iterations = SyncCrypto.DefaultIterations, int minIterations = SyncCrypto.DefaultIterations)
    {
        if (string.IsNullOrEmpty(driveToken) == string.IsNullOrEmpty(customPath)) throw new SyncException("Choose either a Drive account or a folder.");
        if (!string.IsNullOrEmpty(customPath) && !(SyncSettings.IsAbsolutePath(customPath) && Directory.Exists(customPath)))
            throw new SyncException($"The sync folder must be an existing full path: {customPath}");
        var (custom, token) = (settings.Get("CustomPath"), settings.Get("DriveAccountToken"));
        var done = false;
        try
        {
            settings.Set("CustomPath", string.IsNullOrEmpty(customPath) ? null : customPath);
            settings.Set("DriveAccountToken", string.IsNullOrEmpty(driveToken) ? null : driveToken);
            var root = settings.Root();
            if (root.Path is null) throw new SyncException($"sync-not-set-up: the sync folder was not found ({root.Reason}).");
            var first = !File.Exists(Path.Combine(root.Path, "sync.json"));
            settings.Machine();
            var kdf = Store(root.Path).Initialize(passphrase, iterations, minIterations);
            SyncKeyCache.Save(SyncCrypto.GetKey(passphrase, kdf), kdf, KeyCache);
            done = true;
            return (root.Path, first);
        }
        finally
        {
            if (!done)
            {
                settings.Set("CustomPath", custom);
                settings.Set("DriveAccountToken", token);
            }
        }
    }

    /// <summary>The sync folder and the key saved on this machine; throws sync-not-set-up or sync-key-missing.</summary>
    public (SyncStore Store, byte[] Key) Session()
    {
        var root = settings.Root();
        if (root.Path is null) throw new SyncException($"sync-not-set-up: the sync folder was not found ({root.Reason}).");
        var store = Store(root.Path);
        var kdf = store.ReadKdf() ?? throw new SyncException("sync-not-set-up: there is no sync.json in the sync folder.");
        var key = SyncKeyCache.Get(kdf, KeyCache) ?? throw new SyncException("sync-key-missing: the key of this sync folder is not saved on this machine.");
        return (store, key);
    }

    public IReadOnlyList<SyncCatalogItem> Catalog()
    {
        var (store, key) = Session();
        return store.Catalog(key);
    }

    private ChatProfile Profile(string id) =>
        profiles().FirstOrDefault(p => Same.Equals(p.Id, id)) ?? throw new SyncException($"There is no claude profile '{id}'.");

    private static Dictionary<string, CodeSession> Chats(ChatProfile profile, CancellationToken ct) =>
        CodeSessions.List(profile.SessionRoot, ct).GroupBy(s => s.Id, Same).ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.Activity).First(), Same);

    // ---- push -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Scope "ticked" plans the given chats. Scope "all-newer" plans the chats of the profile that were synced before and have
    /// moved since; a chat that never went to Drive, or that another machine has pushed since, is not sent by it.
    /// </summary>
    public SyncPushPlan PushPlan(string profileId, string scope, IReadOnlyList<string>? chatIds = null, CancellationToken ct = default)
    {
        var (store, key) = Session();
        var chats = Chats(Profile(profileId), ct);
        var synced = store.State();
        var rows = store.AllRows();
        var machine = settings.Machine().Id;
        // what Drive shows for each chat now: pushing over another machine's newer copy takes a choice, never "all newer"
        var heads = store.Catalog(key).ToDictionary(c => c.Row.ChatKey, c => c.Row.BundleId, Same);
        bool Ahead(string chatKey) => synced.TryGetValue(chatKey, out var entry) &&
            (!heads.TryGetValue(chatKey, out var head) || Same.Equals(head, entry.LastBundleId));

        var wanted = scope switch
        {
            "ticked" => (chatIds ?? []).Distinct(Same).Where(chats.ContainsKey).ToList(),
            "all-newer" => chats.Keys.Where(id => Ahead(ChatStatuses.Key("claude", id))).ToList(),
            _ => throw new ArgumentException($"Unknown push scope: {scope}"),
        };
        var items = wanted.Select(id =>
        {
            var chat = chats[id];
            var chatKey = ChatStatuses.Key("claude", chat.Id);
            var last = synced.GetValueOrDefault(chatKey);
            var unchanged = last is not null && rows.Any(r => Same.Equals(r.BundleId, last.LastBundleId)) &&
                last.LocalActivityAtSync is { } at && chat.Activity <= at;
            IReadOnlyList<string> deletes = [];
            if (!unchanged)
            {
                var next = new SyncRow(new JsonObject
                {
                    ["bundleId"] = "new", ["chatKey"] = chatKey, ["pushedAt"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    ["lastActivityAt"] = long.MaxValue,
                });
                var own = rows.Where(r => Same.Equals(r.ChatKey, chatKey) && Same.Equals(r.MachineId, machine)).Append(next);
                var others = rows.Where(r => Same.Equals(r.ChatKey, chatKey) && !Same.Equals(r.MachineId, machine));
                deletes = SyncRow.Drops(own, others, Keep).Select(r => r.Path).ToList();
            }
            return new SyncPushItem(chat.Id, chatKey, chat.Title, unchanged ? "same" : "push", deletes);
        });
        return new SyncPushPlan(profileId, items.Where(i => scope == "ticked" || i.Action == "push").ToList());
    }

    public IReadOnlyList<SyncPushRow> PushApply(SyncPushPlan plan, CancellationToken ct = default)
    {
        var (store, key) = Session();
        var profile = Profile(plan.ProfileId);
        var chats = Chats(profile, ct);
        return plan.Rows.Select(item =>
        {
            ct.ThrowIfCancellationRequested();
            if (item.Action != "push") return new SyncPushRow(item.ChatKey, "same");
            if (!chats.TryGetValue(item.ChatId, out var chat)) return new SyncPushRow(item.ChatKey, "failed", "The chat is no longer there.");
            try { return new SyncPushRow(item.ChatKey, "pushed", BundleId: Push(store, key, profile, chat, null).BundleId); }
            catch (Exception ex) when (Expected(ex))
            {
                log?.Invoke($"Pushing {item.ChatKey} failed: {ex.Message}");
                return new SyncPushRow(item.ChatKey, "failed", ex.Message);
            }
        }).ToList();
    }

    // the plain bundle never outlives the push
    private SyncRow Push(SyncStore store, byte[] key, ChatProfile profile, CodeSession chat, string? previousBundleId)
    {
        var machine = settings.Machine();
        var folder = Directory.CreateDirectory(Path.Combine(HandoffFolder, "bundles")).FullName;
        var bundle = Path.Combine(folder, $"{chat.Id}-{Guid.NewGuid():N}.hbundle.zip");
        try
        {
            ClaudeExport.Export(chat, claudeHome, bundle, new ExportOptions(profile.Name, machine.Id, machine.Name, settings.PathRoots()));
            var row = store.Push(bundle, key, new SyncPushChat(chat.Id, chat.Title, chat.Activity, profile.Id, chat.SpawnedFrom is { Length: > 0 } by ? by : chat.Parent), previousBundleId);
            store.RemoveOld(Keep);
            return row;
        }
        finally
        {
            if (File.Exists(bundle)) File.Delete(bundle);
        }
    }

    private static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException;

    // ---- pull -------------------------------------------------------------------------------------------------------------

    public SyncPullPlan PullPlan(string profileId, IReadOnlyList<string> chatKeys, CancellationToken ct = default)
    {
        var (store, key) = Session();
        var chats = Chats(Profile(profileId), ct);
        var synced = store.State();
        var wanted = chatKeys.ToHashSet(Same);
        var rows = store.Catalog(key).Where(c => wanted.Contains(c.Row.ChatKey)).Select(c =>
        {
            var local = Local(c.Row, synced, chats);
            return new SyncPullItem(c.Row.ChatKey, c.Title, SyncStore.Divergence(c.Row, local is not null, local?.Activity, synced),
                c.Row.BundleId, c.Row.MachineId, c.MachineName, c.Row.PushedAt);
        }).ToList();
        return new SyncPullPlan(profileId, rows);
    }

    // the chat this row would update in the target profile
    private static CodeSession? Local(SyncRow row, IReadOnlyDictionary<string, SyncStateEntry> synced, Dictionary<string, CodeSession> chats)
    {
        var id = synced.GetValueOrDefault(row.ChatKey)?.LocalChatId;
        if (string.IsNullOrEmpty(id)) id = row.ChatKey[(row.ChatKey.IndexOf(':') + 1)..];
        return chats.GetValueOrDefault(id);
    }

    /// <summary>
    /// <paramref name="diverged"/> holds the choice per chat key for a chat that changed on both machines: handoff (bring
    /// theirs in as a new chat, also without a choice), push (mine becomes the latest) or cancel; anything else cancels.
    /// </summary>
    public IReadOnlyList<SyncPullRow> PullApply(SyncPullPlan plan, IReadOnlyDictionary<string, string>? diverged = null,
        CancellationToken ct = default)
    {
        var (store, key) = Session();
        var profile = Profile(plan.ProfileId);
        var all = store.AllRows();
        return plan.Rows.Select(item =>
        {
            ct.ThrowIfCancellationRequested();
            var choice = diverged?.FirstOrDefault(c => Same.Equals(c.Key, item.ChatKey)).Value;
            try { return Pull(store, key, profile, item, all, choice, ct); }
            catch (Exception ex) when (Expected(ex))
            {
                log?.Invoke($"Pulling {item.ChatKey} failed: {ex.Message}");
                return new SyncPullRow(item.ChatKey, "failed", ex.Message);
            }
        }).ToList();
    }

    private SyncPullRow Pull(SyncStore store, byte[] key, ChatProfile profile, SyncPullItem item, List<SyncRow> all, string? choice,
        CancellationToken ct)
    {
        SyncPullRow Result(string status, string reason = "") => new(item.ChatKey, status, reason);

        var row = all.FirstOrDefault(r => Same.Equals(r.BundleId, item.BundleId) && Same.Equals(r.ChatKey, item.ChatKey));
        if (row is null || !File.Exists(store.BundlePath(row.Path))) return Result("row-gone");
        if (!row.Harness.Equals("claude", StringComparison.OrdinalIgnoreCase)) return Result("skipped", "unsupported-harness");

        var zip = store.Receive(row, key);
        try
        {
            // the row was checked, what is inside the bundle was not: it has to be the bundle the row describes
            var content = Path.Combine(Path.GetDirectoryName(zip)!, "content");
            var manifest = HarnessBundle.Read(zip, content);
            if (!Same.Equals(manifest.BundleId, row.BundleId) || !Same.Equals(manifest.ChatKey, row.ChatKey))
                return Result("failed", "bundle-mismatch");

            var synced = store.State();
            var chats = Chats(profile, ct);
            var local = Local(row, synced, chats);
            var divergence = SyncStore.Divergence(row, local is not null, local?.Activity, synced);
            if (divergence == "same") return Result("same");
            // what the user was shown is not what is there now
            if (divergence == "diverged" && item.Action != "diverged") return Result("skipped", "changed-since-the-plan");
            if (divergence == "diverged")
            {
                if (choice is "push" or "mine")
                {
                    Push(store, key, profile, local!, row.BundleId);
                    return Result("pushed-mine");
                }
                if (choice is not (null or "handoff" or "theirs")) return Result("cancelled");
                return Handoff(item, row, manifest, content);
            }

            var import = new ClaudeImport(writer, state, claudeHome, settings.Machine().Id, settings.PathRoots()).Import(zip, profile, ct);
            if (import.Status is not ("copied" or "updated" or "renamed" or "exists"))
                return new SyncPullRow(item.ChatKey, import.Status, import.Reason, import.Root);
            Remember(store, profile, row, item, manifest.Source, ct);
            return new SyncPullRow(item.ChatKey, import.Status, CwdMissing: import.CwdMissing);
        }
        finally { SyncStore.RemoveReceived(zip); }
    }

    // the app may show a later activity for the imported chat than the bundle's: the state records what it reads as now,
    // or the next pull would call an untouched chat diverged
    private void Remember(SyncStore store, ChatProfile profile, SyncRow row, SyncPullItem item, JsonObject source, CancellationToken ct)
    {
        var chatId = source["chatId"]?.ToString() ?? "";
        var activity = row.LastActivityAt;
        if (Chats(profile, ct).GetValueOrDefault(chatId) is { } after && after.Activity > activity) activity = after.Activity;
        store.SetState(row.ChatKey, new SyncStateEntry(row.BundleId, chatId, "claude", profile.Id, activity));
        try
        {
            var name = source["machineName"]?.ToString();
            origins.Set(row.ChatKey, new SyncOrigin(row.MachineId, string.IsNullOrEmpty(name) ? item.MachineName : name,
                source["profileLabel"]?.ToString() ?? "", row.BundleId, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)));
        }
        catch (Exception ex) when (Expected(ex)) { log?.Invoke($"The origin of {row.ChatKey} was not recorded: {ex.Message}"); }
    }

    // Export-HarnessHandoffFiles: the transcript outside any repo, one log line, and the prompt that opens it
    private SyncPullRow Handoff(SyncPullItem item, SyncRow row, BundleManifest manifest, string content)
    {
        Directory.CreateDirectory(HandoffFolder);
        var markdown = Path.Combine(HandoffFolder, row.BundleId + ".md");
        File.Copy(Path.Combine(content, "transcript.md"), markdown, overwrite: true);
        var harness = manifest.Source["harness"]?.ToString() ?? "claude";
        var entry = new JsonObject
        {
            ["bundleId"] = row.BundleId, ["source"] = harness, ["target"] = "claude", ["at"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
        };
        File.AppendAllText(Path.Combine(HandoffFolder, "handoff-log.jsonl"), entry.ToJsonString(Compact) + "\n", new UTF8Encoding(false));
        var title = $"{manifest.Source["title"]} (from {item.MachineName})";
        var prompt = $"Continue the work from the {harness} session \"{title}\". Read the context in {markdown}, then summarize the current state before continuing.";
        return new SyncPullRow(item.ChatKey, "handoff", Path: markdown, Prompt: prompt);
    }
}
