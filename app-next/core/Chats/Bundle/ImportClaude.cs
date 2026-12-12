using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// Status: copied, updated, renamed or exists (as <see cref="ChatCopy"/>), needs-root (Root names the folder root to set up
/// first), skipped or failed with a Reason. CwdMissing: the chat's working folder is not on this computer.
/// </summary>
public sealed record ImportResult(string Status, string Reason = "", string? Cwd = null, bool CwdMissing = false, string? Root = null);

/// <summary>
/// A Claude bundle into a Claude profile (Import-ClaudeNative): the record through <see cref="ChatCopy"/>, the transcript and its
/// folder only where missing, all one transaction. A bundle of another machine gets its working folder mapped through the named
/// roots. <paramref name="machineId"/> is this computer's sync id, null when sync is not set up.
/// </summary>
public sealed class ClaudeImport(SafeWriter writer, IProfileState state, string claudeHome, string? machineId,
    IReadOnlyDictionary<string, string> roots)
{
    private static readonly string[] CwdKeys = ["cwd", "originCwd", "workingDirectory"];
    private const string Guid_ = @"\A[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z";

    public ImportResult Import(string bundlePath, ChatProfile target, CancellationToken ct = default)
    {
        if (target.Store is not { } store) return new ImportResult("skipped", "no-chat-folder");
        var idle = state.Check(target.Path);
        if (!idle.Idle) return new ImportResult("skipped", idle.Reason == "running" ? "profile-running" : idle.Reason);
        var work = Path.Combine(Path.GetTempPath(), "claude-import-" + System.Guid.NewGuid().ToString("N"));
        try { return Run(bundlePath, store, work, ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return new ImportResult("failed", ex.Message); }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private ImportResult Run(string bundlePath, string store, string work, CancellationToken ct)
    {
        var extracted = Path.Combine(work, "bundle");
        var manifest = HarnessBundle.Read(bundlePath, extracted, ct: ct);
        var source = manifest.Source;
        if (Text(source["harness"]) != "claude") return new ImportResult("failed", $"Not a Claude bundle: {Text(source["harness"])}");
        var local = manifest.Files.FirstOrDefault(f => Regex.IsMatch(f.Path, @"^native/local_[^/]+\.json$", RegexOptions.IgnoreCase));
        if (local is null) return new ImportResult("failed", "Bundle has no Claude chat file");

        var claude = source["claude"] as JsonObject;
        var cli = Text(claude?["cliSessionId"]);
        var from = Text(source["machineId"]);
        var cross = from.Length > 0 && !string.IsNullOrEmpty(machineId) && !from.Equals(machineId, StringComparison.OrdinalIgnoreCase);

        // ChatCopy reads the source's account and organisation from the two folders above the record
        var account = FolderName(Text(claude?["account"]));
        var org = FolderName(Text(claude?["org"]));
        var record = Path.Combine(work, "record", account, org, Path.GetFileName(local.Path));
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        File.Copy(Path.Combine(extracted, local.Path.Replace('/', '\\')), record);

        if (cross)
        {
            // another machine's bundle is untrusted: the ids are checked before anything is written
            if (cli.Length > 0 && !Regex.IsMatch(cli, Guid_)) return new ImportResult("failed", "Claude session id in bundle is not a UUID");
            if (!Regex.IsMatch(local.Path, @"\Anative/local_[A-Za-z0-9_-]+\.json\z")) return new ImportResult("failed", "Chat file name in bundle is not valid");
            var cwdRef = source["cwd"] as JsonObject;
            var named = new CwdRef(Text(cwdRef?["absolute"]), Text(cwdRef?["root"]), Text(cwdRef?["relative"]));
            var folder = ScratchFolder(named, store);
            if (folder is null && (named.Root!.Length > 0 || named.Absolute!.Length > 0))
            {
                folder = CwdRefs.Resolve(named, roots);
                if (folder is null && named.Root.Length > 0 && !roots.Keys.Contains(named.Root, StringComparer.OrdinalIgnoreCase))
                    return new ImportResult("needs-root", Root: named.Root);
                if (folder is null || !Regex.IsMatch(folder, @"^(?:[A-Za-z]:\\|\\\\)"))
                    return new ImportResult("failed", "The working folder in the bundle is not valid on this machine");
            }
            if (folder is not null) Rewrite(record, folder);
        }

        // the record's own time decides what is newer; a record without one takes the bundle's
        var activity = long.TryParse(Text(source["lastActivityAt"]), out var ms) && ms > 0 && ms < 253402300799999 ? ms : (long?)null;
        if (activity is { } at) File.SetLastWriteTimeUtc(record, DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime);
        var cwd = ChatHead.Read(record)?.FirstValue(CwdKeys);
        var existing = Path.Combine(store, Path.GetFileName(record));
        var replace = cross && activity is not null && File.Exists(existing) &&
            activity > ChatHead.Activity(ChatHead.Read(existing), File.GetLastWriteTimeUtc(existing));

        // the transcript, its folder and the record are one unit; the record goes last
        var txn = writer.Begin("claude-import");
        string status;
        try
        {
            if (!string.IsNullOrEmpty(cwd))
            {
                var project = ProjectFolder(claudeHome, cwd, cli);
                foreach (var file in manifest.Files.Where(f => f.Path != local.Path && f.Role == "native"))
                {
                    var name = file.Path.StartsWith("native/", StringComparison.Ordinal) ? file.Path["native/".Length..] : file.Path;
                    var dest = Path.Combine(project, name.Replace('/', '\\'));
                    if (File.Exists(dest) && !(replace && file.Path == $"native/{cli}.jsonl")) continue;
                    writer.CopyFrom(dest, Path.Combine(extracted, file.Path.Replace('/', '\\')), txn);
                }
            }
            status = ChatCopy.Copy(record, store, writer, txn);
            writer.Complete(txn);
        }
        catch (Exception ex)
        {
            var stuck = writer.Undo(txn);
            if (stuck.Count == 0) throw;
            throw new IOException($"{ex.Message} (could not take back: {string.Join(", ", stuck)})", ex);
        }
        return new ImportResult(status, Cwd: cross ? cwd : null, CwdMissing: cross && !string.IsNullOrEmpty(cwd) && !Directory.Exists(cwd));
    }

    // a chat with no folder works in Claude's own scratch folder, next to claude-code-sessions; from another machine it becomes
    // the same scratch folder under the store the chat goes into
    private static string? ScratchFolder(CwdRef cwd, string store)
    {
        if (cwd.Root!.Length > 0) return null;
        var m = Regex.Match(cwd.Absolute!, @"\\scratch-workspaces\\[^\\]+\\[^\\]+\\(scratch-[A-Za-z0-9-]+)\\?\z", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var org = new DirectoryInfo(store);
        var data = org.Parent!.Parent!.Parent!.FullName;
        return Directory.CreateDirectory(Path.Combine(data, "scratch-workspaces", org.Parent.Name, org.Name, m.Groups[1].Value)).FullName;
    }

    // the old folder is also in gitAnchorsFolderRealpath, realPath and nested cwd fields: every JSON string that is exactly the
    // old folder becomes the new one
    private static void Rewrite(string record, string folder)
    {
        var text = File.ReadAllText(record);
        var old = ChatHead.Read(record)?.FirstValue(CwdKeys);
        text = ReplaceFolder(text, old, folder);
        foreach (var key in CwdKeys) text = JsonText.SetTopLevelString(text, key, folder) ?? text;
        File.WriteAllText(record, text, new UTF8Encoding(false));
    }

    /// <summary>Every JSON string of the record that is exactly the old folder becomes the new one; nothing else changes.</summary>
    internal static string ReplaceFolder(string text, string? old, string folder) =>
        string.IsNullOrEmpty(old) ? text
            : text.Replace("\"" + old.Replace("\\", "\\\\") + "\"", "\"" + folder.Replace("\\", "\\\\") + "\"", StringComparison.OrdinalIgnoreCase);

    internal static string? FolderOf(ChatHead? head) => head?.FirstValue(CwdKeys);

    // the project folder of the working folder, else wherever this session's transcript already is
    internal static string ProjectFolder(string claudeHome, string cwd, string cli)
    {
        var projects = Path.Combine(claudeHome, "projects");
        var byCwd = Path.Combine(projects, Regex.Replace(cwd, "[^A-Za-z0-9]", "-"));
        if (cli.Length == 0 || cli.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || File.Exists(Path.Combine(byCwd, cli + ".jsonl")))
            return byCwd;
        return SafeScan.SubFolders(new DirectoryInfo(projects)).FirstOrDefault(d => File.Exists(Path.Combine(d.FullName, cli + ".jsonl")))?.FullName ?? byCwd;
    }

    // a name from the manifest that is not a plain folder name is replaced by one no record contains
    private static string FolderName(string name) =>
        Regex.IsMatch(name, @"\A[A-Za-z0-9_-]{1,64}\z") ? name : "none-" + System.Guid.NewGuid().ToString("N");

    private static string Text(JsonNode? node) => node?.ToString() ?? "";
}
