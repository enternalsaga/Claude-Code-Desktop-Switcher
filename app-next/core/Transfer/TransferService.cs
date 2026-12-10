namespace Switcher.Core;

/// <summary>
/// Moves one chat to a profile of any installed app, or only writes its handoff file (Invoke-HarnessTransfer and
/// Invoke-HarnessImport, src\Ui.Harness.ps1): export to a bundle, then import by the way the two apps allow.
/// </summary>
public sealed class TransferService(IReadOnlyList<ITransferHarness> harnesses, string handoffFolder)
{
    private const string Files = "files", Native = "native", CodexImport = "codex-import", Handoff = "handoff";
    private const string CloseFirst = "close-first";
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// files without a target; native in the same app; codex-import for a Claude chat into a Codex that can import it;
    /// handoff (transcript and opening prompt) for everything else.
    /// </summary>
    public string Mode(string source, string? target)
    {
        var from = Find(source);
        if (target is null) return Files;
        var to = Find(target);
        if (from == to) return Native;
        return Same.Equals(from.Name, "claude") && to.ImportsClaude ? CodexImport : Handoff;
    }

    /// <summary>The apps a chat can be moved out of: Claude and Codex, when installed.</summary>
    public List<string> Sources() => harnesses.Where(h => (Same.Equals(h.Name, "claude") || Same.Equals(h.Name, "codex")) && Installed(h))
        .Select(h => h.Name).OrderBy(n => n, Same).ToList();

    /// <summary>One entry per profile of every installed app. An app that is not there is not offered.</summary>
    public List<TransferProfile> Targets() => harnesses.OrderBy(h => h.Name, Same).Where(Installed).SelectMany(h =>
    {
        try { return h.Profiles(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }).ToList();

    /// <summary>True when the target app has to be closed before this kind of move.</summary>
    public bool Blocked(TransferProfile? target, string mode) =>
        target is not null && (mode == Native || mode == CodexImport) && Find(target.Harness).NeedsClose(target.Id);

    public TransferResult Transfer(string source, string sourceProfileId, string chatId, TransferProfile? target,
        CancellationToken ct = default)
    {
        // the id names the bundle file
        if (chatId.Length == 0 || chatId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || chatId.Contains(".."))
            throw new ArgumentException($"Not a chat id: {chatId}");
        var mode = Mode(source, target?.Harness);
        if (Blocked(target, mode)) return new(mode, CloseFirst);
        var from = Find(source);
        // two Claude profiles share the transcript, so only the record is copied
        if (mode == Native && from.CopyInPlace(sourceProfileId, chatId, target!.Id) is { } copy)
            return new(mode, copy.Status, TargetNewer: copy.TargetNewer);

        var folder = Directory.CreateDirectory(Path.Combine(handoffFolder, "bundles")).FullName;
        var bundle = Path.Combine(folder, $"{chatId}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.hbundle.zip");
        from.Export(sourceProfileId, chatId, bundle);
        return Import(bundle, source, target, ct);
    }

    public TransferResult Import(string bundlePath, string source, TransferProfile? target, CancellationToken ct = default)
    {
        var mode = Mode(source, target?.Harness);
        if (target is null)
        {
            var written = HarnessHandoff.Write(bundlePath, handoffFolder, "");
            return new(mode, mode, Bundle: bundlePath, Path: written.Path, Prompt: written.Prompt);
        }
        if (Blocked(target, mode)) return new(mode, CloseFirst, Bundle: bundlePath);

        var to = Find(target.Harness);
        var status = Handoff;
        if (mode == Native)
        {
            var done = to.ImportNative(bundlePath, target.Id, ct);
            if (done.Status != "provider-mismatch")
                return new(mode, done.Status.Length > 0 ? done.Status : "copied", done.Reason, bundlePath, Root: done.Root, CwdMissing: done.CwdMissing);
            status = done.Status;
        }
        else if (mode == CodexImport)
        {
            var done = to.ImportExternalClaude(bundlePath, target.Id);
            if (done.Status is not ("not-detected" or "skipped")) return new(mode, done.Status, Bundle: bundlePath, ThreadId: done.ThreadId);
            if (done.Status == "not-detected") status = done.Status;
        }
        var handed = to.ImportHandoff(bundlePath, target.Id);
        return new(Handoff, status, Bundle: bundlePath, Path: handed.Path, Prompt: handed.Prompt, Url: handed.Url);
    }

    private ITransferHarness Find(string name) =>
        harnesses.FirstOrDefault(h => Same.Equals(h.Name, name)) ?? throw new ArgumentException($"Unknown harness: {name}");

    private static bool Installed(ITransferHarness harness)
    {
        try { return harness.Installed(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }
    }
}
