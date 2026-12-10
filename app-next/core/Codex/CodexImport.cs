using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// Status: copied, exists, registered, copied-unregistered (the file is there, Codex does not list it yet), provider-mismatch,
/// close-first (its app is open) or failed with a Reason.
/// </summary>
public sealed record CodexImportResult(string Status, string Reason = "");

/// <summary>Mode "deeplink" (open Url) or "clipboard" (put Prompt on the clipboard and open the profile). The host does it.</summary>
public sealed record CodexHandoffPlan(string Mode, string Path, string Prompt, string? Url = null);

/// <summary>
/// A bundle into a Codex profile (Import-CodexNative, Start-CodexHandoff). <paramref name="register"/> makes Codex list a
/// thread whose rollout was copied (<see cref="CodexThreads.Register"/>).
/// </summary>
public sealed class CodexImport(SafeWriter writer, ProfileGuard guard, Func<CodexProfile, string, bool> register, Action<string>? log = null)
{
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    internal const string Uuid = @"\A[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z";
    private const int MaxUrl = 2000; // longer ones are cut off by the shell and the app

    public CodexImportResult Native(string bundlePath, CodexProfile profile, CancellationToken ct = default)
    {
        if (!guard.TestCodex(profile.IsDefault, profile.UserDataDir).Idle) return new("close-first");
        var work = Work("codex-import");
        try { return Run(bundlePath, profile, work, ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return new("failed", ex.Message); }
        finally { Delete(work); }
    }

    private CodexImportResult Run(string bundlePath, CodexProfile profile, string work, CancellationToken ct)
    {
        var source = HarnessBundle.Read(bundlePath, work, ct: ct).Source;
        string Text(JsonNode? node) => node?.ToString() ?? "";
        if (Text(source["harness"]) != "codex") return new("failed", $"Not a Codex bundle: {Text(source["harness"])}");
        // the bundle may come from another machine: every value that ends up in a path or an RPC call is checked
        var codex = source["codex"] as JsonObject;
        var relative = Text(codex?["rolloutRelPath"]);
        if (!Regex.IsMatch(relative, @"\Asessions/\d{4}/\d{2}/\d{2}/rollout-[0-9A-Za-z_.-]+\.jsonl(\.zst)?\z") || relative.Contains(".."))
            return new("failed", $"Unsafe rollout path in bundle: {relative}");
        var chatId = Text(source["chatId"]);
        if (!Regex.IsMatch(chatId, Uuid)) return new("failed", $"Chat id in bundle is not a UUID: {chatId}");
        var target = Path.GetFullPath(Path.Combine(profile.CodexHome, relative.Replace('/', '\\')));
        var sessions = Path.GetFullPath(Path.Combine(profile.CodexHome, "sessions")).TrimEnd('\\') + "\\";
        if (!target.StartsWith(sessions, StringComparison.OrdinalIgnoreCase)) return new("failed", $"Rollout path leaves the sessions folder: {relative}");
        if (!CodexChats.ProviderSupported(profile.CodexHome, Text(codex?["modelProvider"]))) return new("provider-mismatch");
        var from = Path.Combine(work, "native", Path.GetFileName(target));
        if (!File.Exists(from)) return new("failed", "Bundle has no rollout file");

        var plain = target.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) ? target[..^4] : target;
        var siblings = new[] { target, plain, plain + ".zst" }.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (siblings.FirstOrDefault(File.Exists) is { } present)
        {
            var same = Sha(present) == Sha(from);
            if (!same)
            {
                var written = new DateTimeOffset(File.GetLastWriteTimeUtc(present)).ToUnixTimeMilliseconds();
                same = !double.TryParse(Text(source["lastActivityAt"]), out var activity) || activity <= written;
            }
            // a copy whose registration failed earlier has no threads row: try again
            if (same)
                return CodexChats.ThreadRow(profile, chatId, log) is not null ? new("exists")
                    : new(Registered(profile, chatId) ? "registered" : "copied-unregistered");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        writer.CopyFrom(target, from, op: "codex-import");
        // one rollout per thread: the older file of the other suffix goes once the new one is in
        foreach (var old in siblings.Where(s => !s.Equals(target, StringComparison.OrdinalIgnoreCase) && File.Exists(s))) File.Delete(old);
        return new(Registered(profile, chatId) ? "copied" : "copied-unregistered");
    }

    private bool Registered(CodexProfile profile, string chatId)
    {
        try { return register(profile, chatId); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            log?.Invoke($"Could not register the thread: {ex.Message}");
            return false;
        }
    }

    /// <summary>codex://threads/new opens a new chat in the Default app with the prompt filled in.</summary>
    public static string DeepLink(string prompt, string path = "") =>
        "codex://threads/new?prompt=" + Uri.EscapeDataString(prompt) + (path.Length > 0 ? "&path=" + Uri.EscapeDataString(path) : "");

    /// <summary>
    /// Writes the transcript to the handoff folder and says how to open it. Deep links always reach the Default app, so an
    /// extra profile, or a prompt too long for a link, takes the clipboard.
    /// </summary>
    public static CodexHandoffPlan Handoff(string bundlePath, CodexProfile profile, string handoffFolder,
        IReadOnlyDictionary<string, string> roots, string titleSuffix = "")
    {
        var work = Work("handoff");
        try
        {
            var manifest = HarnessBundle.Read(bundlePath, work);
            // the id comes from inside the bundle and names a file: only a GUID may do that
            if (!Guid.TryParseExact(manifest.BundleId, "D", out _)) throw new CodexException("bundle-invalid: the bundle id is not a GUID");
            Directory.CreateDirectory(handoffFolder);
            var markdown = Path.Combine(handoffFolder, manifest.BundleId + ".md");
            File.Copy(Path.Combine(work, "transcript.md"), markdown, overwrite: true);
            var harness = manifest.Source["harness"]?.ToString() ?? "";
            var entry = new JsonObject
            {
                ["bundleId"] = manifest.BundleId, ["source"] = harness, ["target"] = "codex", ["at"] = DateTime.UtcNow.ToString("o"),
            };
            File.AppendAllText(Path.Combine(handoffFolder, "handoff-log.jsonl"), entry.ToJsonString(Compact) + "\n", new UTF8Encoding(false));
            var title = manifest.Source["title"] + titleSuffix;
            var prompt = $"Continue the work from the {harness} session \"{title}\". Read the context in {markdown}, then summarize the current state before continuing.";

            var cwd = manifest.Source["cwd"] as JsonObject;
            var folder = CwdRefs.Resolve(new CwdRef(cwd?["absolute"]?.ToString(), cwd?["root"]?.ToString(), cwd?["relative"]?.ToString()), roots);
            var url = DeepLink(prompt, folder is not null && Directory.Exists(folder) ? folder : "");
            return profile.IsDefault && url.Length <= MaxUrl
                ? new CodexHandoffPlan("deeplink", markdown, prompt, url) : new CodexHandoffPlan("clipboard", markdown, prompt);
        }
        finally { Delete(work); }
    }

    private static string Work(string name) => Path.Combine(Path.GetTempPath(), $"{name}-{Guid.NewGuid():N}");

    private static void Delete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string Sha(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
