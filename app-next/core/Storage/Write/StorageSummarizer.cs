using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Switcher.Core;

/// <summary>What a summary of a session would send: the tool and an estimate of its input (tokens = characters / 4).</summary>
public sealed record SummaryPlanRow(string Key, string? Tool, long InputChars, long EstTokens);

/// <summary>Runs one headless summary: tool, prompt, an empty work folder; the text of the answer.</summary>
public delegate string SummaryRunner(string tool, string prompt, string workDir, CancellationToken cancel);

/// <summary>
/// Summarize (Invoke-StorageSummarize): sends the redacted transcript to a provider and uses tokens, so it never runs without
/// confirmed, and it makes a verified archive first. The answer is &lt;key&gt;.summary.md beside the archives.
/// </summary>
public sealed class StorageSummarizer(StorageMachine machine, string workDir, IReadOnlyList<string> installed, SummaryRunner runner,
    Func<StorageSession, List<TranscriptEntry>>? transcripts = null)
{
    public const int MaxChars = 400_000;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(300);

    // the CLI of the session's own harness first; Antigravity takes claude first
    private string? Tool(string harness) =>
        (harness == "codex" ? new[] { "codex", "claude" } : ["claude", "codex"]).FirstOrDefault(installed.Contains);

    /// <summary>The estimate is the size of the transcript files, so that planning reads nothing.</summary>
    public IReadOnlyList<SummaryPlanRow> Plan(IReadOnlyList<StorageSession> sessions) => sessions.Select(s =>
    {
        var chars = Math.Min(MaxChars, s.Parts.Where(p => p.Kind == "file" && (p.Role is "transcript" or "rollout"
            || p.Role.StartsWith("conversation-", StringComparison.Ordinal))).Sum(p => p.Bytes));
        return new SummaryPlanRow(s.Key, Tool(s.Harness), chars, (chars + 3) / 4);
    }).ToList();

    public IReadOnlyList<StorageResult> Summarize(IReadOnlyList<StorageSession> sessions, IArchiveStore store, string machineId, bool confirmed,
        StorageGuardOptions options, IProgress<CoreProgress>? progress = null, CancellationToken cancel = default)
    {
        if (!confirmed) throw new StorageException("confirmation-required: summarizing sends the redacted transcript to a provider and uses tokens; it needs a confirmation.");
        var archiver = new StorageTrimmer(machine, workDir);
        var results = StorageArchiver.Each(sessions, "Summarizing", progress, cancel, session =>
        {
            var safe = StorageGuard.Check(session, options, machine);
            if (!safe.Safe) return StorageArchiver.Skip(session, safe.Reason);
            if (Tool(session.Harness) is not { } tool) return StorageArchiver.Fail(session, "No summary tool found: install the claude or codex command line tool.");
            var run = Path.Combine(Path.GetTempPath(), "harness-summary-" + Guid.NewGuid().ToString("N"));
            try
            {
                // a store that cannot hold the summary is refused before anything is spent
                _ = StorageTrimmer.LocalOnly(store);
                var stored = archiver.SafetyArchive(session, store, machineId);
                var prompt = Prompt(Input((transcripts ?? StorageTranscripts.Entries)(session), session));
                Directory.CreateDirectory(run);
                var text = runner(tool, prompt, run, cancel).Trim();
                if (text.Length == 0) throw new StorageException("summary-empty: the tool returned no text.");
                var folder = string.IsNullOrEmpty(session.Cwd) ? "" : $"- Working directory: {session.Cwd}\n";
                var path = StorageTrimmer.Sidecar(Path.GetDirectoryName(stored)!, session.Key, ".summary.md");
                LocalArchiveStore.WriteText(path, SecretScan.Protect($"# {session.Title}\n\n- Session: {session.Key}\n{folder}- Summarized with: {tool}\n\n{text}\n"));
                return new StorageResult(session.Key, true, false, "", [], path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or Win32Exception)
            {
                return StorageArchiver.Fail(session, ex.Message);
            }
            finally
            {
                if (Directory.Exists(run)) Directory.Delete(run, true);
            }
        });
        if (Directory.Exists(workDir) && !Directory.EnumerateFileSystemEntries(workDir).Any()) Directory.Delete(workDir);
        return results;
    }

    // redacted entries as a handoff, at most MaxChars: the oldest part is cut
    private static string Input(List<TranscriptEntry> entries, StorageSession session)
    {
        var md = HandoffMarkdown.Create(entries, session.Harness, session.Title, session.Cwd);
        return md.Length <= MaxChars ? md : "[... the earlier part of the conversation was cut ...]\n" + md[^MaxChars..];
    }

    private static string Prompt(string markdown) =>
        "Summarize the coding assistant conversation below for someone who will continue the work in a new chat. Write Markdown with these " +
        "sections: ## Summary, ## Decisions, ## Open work, ## Files touched. Use only the transcript. Do not use tools and do not ask " +
        "questions.\n\n--- TRANSCRIPT ---\n" + markdown;

    /// <summary>The first claude and codex on the PATH, by name.</summary>
    public static IReadOnlyDictionary<string, string> FindTools(string? path = null)
    {
        var found = new Dictionary<string, string>();
        var folders = (path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        foreach (var tool in new[] { "claude", "codex" })
            foreach (var file in folders.SelectMany(f => new[] { ".exe", ".cmd", ".bat" }.Select(x => Path.Combine(f.Trim('"'), tool + x))))
                if (File.Exists(file))
                {
                    found[tool] = file;
                    break;
                }
        return found;
    }

    /// <summary>The real runner (flags from spike S19): the prompt goes to stdin; on timeout or cancel the whole tree is killed.</summary>
    public static SummaryRunner Cli(IReadOnlyDictionary<string, string> tools) => (tool, prompt, folder, cancel) =>
    {
        var answer = Path.Combine(folder, "answer.txt");
        var arguments = tool == "claude"
            ? "-p --tools \"\" --output-format text --no-session-persistence --disable-slash-commands --max-turns 1"
            : $"exec --skip-git-repo-check --ephemeral -s read-only --color never -C \"{folder}\" -o \"{answer}\" -";
        var exe = tools.TryGetValue(tool, out var found) ? found : throw new StorageException($"summarize-failed: the {tool} command line tool was not found.");
        var (code, output, error) = Run(exe, arguments, prompt, folder, Timeout, cancel);
        if (code != 0)
        {
            var why = SecretScan.Protect(error).Trim();
            throw new StorageException($"summarize-failed: {tool} exited with code {code}. {(why.Length > 300 ? why[..300] : why)}");
        }
        return File.Exists(answer) ? File.ReadAllText(answer) : output;
    };

    /// <summary>A program with text on stdin, waited for at most <paramref name="timeout"/>.</summary>
    public static (int Code, string Output, string Error) Run(string file, string arguments, string input, string folder, TimeSpan timeout,
        CancellationToken cancel = default)
    {
        var start = new ProcessStartInfo(file, arguments)
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false),
        };
        using var process = Process.Start(start) ?? throw new StorageException("summarize-failed: the tool did not start.");
        using var stop = cancel.Register(() => Kill(process));
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var writing = Task.Run(() =>
        {
            try
            {
                process.StandardInput.Write(input);
                process.StandardInput.Close();
            }
            catch (IOException) { } // the tool may stop reading early
        }, CancellationToken.None);
        if (!process.WaitForExit(timeout))
        {
            Kill(process);
            throw new StorageException($"summarize-timeout: the tool did not finish within {timeout.TotalSeconds:0} seconds and was stopped.");
        }
        cancel.ThrowIfCancellationRequested();
        Task.WaitAll([writing, output, error], TimeSpan.FromSeconds(10));
        return (process.ExitCode, output.IsCompletedSuccessfully ? output.Result : "", error.IsCompletedSuccessfully ? error.Result : "");
    }

    private static void Kill(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
    }
}
