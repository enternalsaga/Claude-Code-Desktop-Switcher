using System.Globalization;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>One thread of a Codex profile. HasRollout says whether the file at RolloutPath is on disk.</summary>
public sealed record CodexChat(string ChatId, string Title, string Cwd, double Activity, string? Parent, string? Source,
    string? ModelProvider, string RolloutPath, bool HasRollout, CodexProfile Profile);

/// <summary>Codex chats, read from a snapshot copy of state_5.sqlite (src\Harness.Codex.Chats.ps1).</summary>
public static class CodexChats
{
    private const string Database = "state_5.sqlite";

    /// <summary>
    /// A thread's source as a list names it, in title case: "CLI" is spelled as Claude's. No source, or one that is a JSON
    /// object, is "Other".
    /// </summary>
    public static string SourceName(string? source) => source switch
    {
        null or "" or ['{', ..] => "Other",
        "cli" => "CLI",
        "vscode" => "VS Code",
        _ => char.ToUpperInvariant(source[0]) + source[1..],
    };

    /// <summary>Codex stores some paths with the \\?\ extended prefix.</summary>
    public static string FromCodexPath(string? path) =>
        path is null ? "" : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;

    /// <summary>
    /// The file behind threads.rollout_path, which Codex does not update when it compresses a rollout to .jsonl.zst; or null.
    /// </summary>
    public static string? ResolveRollout(string? path)
    {
        var plain = FromCodexPath(path);
        if (plain.Length == 0) return null;
        return File.Exists(plain) ? plain : File.Exists(plain + ".zst") ? plain + ".zst" : null;
    }

    /// <summary>
    /// Newest first. Every source is listed, exec included; subagent threads and archived chats are not. A profile without a
    /// database has none.
    /// </summary>
    public static List<CodexChat> List(CodexProfile profile, Action<string>? log = null) => Read(profile, log, reader =>
    {
        var edges = reader.Query("select name from sqlite_master where name='thread_spawn_edges'").Count > 0;
        var parent = edges ? "(select e.parent_thread_id from thread_spawn_edges e where e.child_thread_id = t.id)" : "NULL";
        var rows = reader.Query(
            $"select t.id, t.rollout_path, t.source, t.model_provider, t.cwd, t.title, t.name, t.updated_at, t.updated_at_ms, {parent} as parent " +
            "from threads t where t.archived = 0 and (t.thread_source is null or t.thread_source <> 'subagent') and t.source not like '{\"subagent\"%' " +
            "order by coalesce(t.updated_at_ms, t.updated_at * 1000) desc");
        return rows.Select(r =>
        {
            var id = Text(r, "id") ?? "";
            var activity = r["updated_at_ms"] is { } ms ? Number(ms) : Number(r["updated_at"]) * 1000;
            var rollout = ResolveRollout(Text(r, "rollout_path"));
            var title = Text(r, "name") is { Length: > 0 } name ? name : Text(r, "title") is { Length: > 0 } first ? first : id;
            return new CodexChat(id, title, FromCodexPath(Text(r, "cwd")), activity, Text(r, "parent"), Text(r, "source"),
                Text(r, "model_provider"), rollout ?? FromCodexPath(Text(r, "rollout_path")), rollout is not null, profile);
        }).ToList();
    }) ?? [];

    /// <summary>The whole threads row of one chat, or null.</summary>
    public static Dictionary<string, object?>? ThreadRow(CodexProfile profile, string chatId, Action<string>? log = null) =>
        Read(profile, log, reader => reader.Query($"select * from threads where id = '{chatId.Replace("'", "''")}'").FirstOrDefault());

    private static T? Read<T>(CodexProfile profile, Action<string>? log, Func<SqliteReader, T?> query) where T : class
    {
        var database = Path.Combine(profile.CodexHome, Database);
        if (!File.Exists(database)) return null;
        var snapshot = SqliteReader.Snapshot(database, log);
        try
        {
            using var reader = new SqliteReader(snapshot);
            return query(reader);
        }
        finally { SqliteReader.Remove(snapshot); }
    }

    internal static string? Text(IReadOnlyDictionary<string, object?> row, string name) =>
        row.GetValueOrDefault(name) is { } v ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

    private static double Number(object? value) => value is null ? 0 : Convert.ToDouble(value, CultureInfo.InvariantCulture);

    // ---- config.toml: lines are matched, TOML is not parsed -----------------------------------------------------------------

    /// <summary>The top-level model_provider of a Codex home, openai when there is none.</summary>
    public static string ConfigProvider(string codexHome)
    {
        foreach (var line in ConfigLines(codexHome))
        {
            if (Regex.IsMatch(line, @"^\s*\[")) break;
            var m = Regex.Match(line, "^\\s*model_provider\\s*=\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
        }
        return "openai";
    }

    /// <summary>
    /// Whether this home can resume a rollout written under that provider: the built-in openai, its top-level model_provider,
    /// or a [model_providers.&lt;name&gt;] table.
    /// </summary>
    public static bool ProviderSupported(string codexHome, string? provider)
    {
        if (string.IsNullOrEmpty(provider) || provider.Equals("openai", StringComparison.OrdinalIgnoreCase)) return true;
        if (ConfigProvider(codexHome).Equals(provider, StringComparison.OrdinalIgnoreCase)) return true;
        var table = $"^\\s*\\[\\s*model_providers\\s*\\.\\s*(\"?){Regex.Escape(provider)}\\1\\s*\\]";
        return ConfigLines(codexHome).Any(l => Regex.IsMatch(l, table, RegexOptions.IgnoreCase));
    }

    private static string[] ConfigLines(string codexHome)
    {
        var config = Path.Combine(codexHome, "config.toml");
        return File.Exists(config) ? File.ReadAllLines(config) : [];
    }
}
