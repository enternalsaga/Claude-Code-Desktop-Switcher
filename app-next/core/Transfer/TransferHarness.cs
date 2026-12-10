namespace Switcher.Core;

/// <summary>A profile a chat can come from or go to. Harness: claude, codex or antigravity.</summary>
public sealed record TransferProfile(string Harness, string Id, string Name);

/// <summary>What a harness's own import answered: its status word, and the folder root to ask for when it needs one.</summary>
public sealed record NativeImport(string Status, string Reason = "", string? Root = null, bool CwdMissing = false);

/// <summary>Codex's importer: imported, exists, not-detected or skipped.</summary>
public sealed record ExternalImport(string Status, string? ThreadId = null);

/// <summary>The files of a handoff. Url opens a new chat with the prompt filled in; without one the host uses the clipboard.</summary>
public sealed record HandoffImport(string Path, string Prompt, string? Url = null);

public sealed record CopyResult(string Status, bool TargetNewer);

/// <summary>
/// Mode: files, native, codex-import or handoff. Status as PowerShell's Invoke-HarnessImport: files, handoff, copied, updated,
/// exists, imported, close-first, needs-root (Root), provider-mismatch or not-detected (both already made a handoff), or what
/// else the target's import answered, with its Reason.
/// </summary>
public sealed record TransferResult(string Mode, string Status, string Reason = "", string? Bundle = null, string? ThreadId = null,
    string? Path = null, string? Prompt = null, string? Url = null, string? Root = null, bool CwdMissing = false, bool TargetNewer = false);

/// <summary>One app as a transfer sees it. Nothing here launches an app or touches the clipboard: the host does that.</summary>
public interface ITransferHarness
{
    string Name { get; }
    bool Installed();
    IReadOnlyList<TransferProfile> Profiles();

    /// <summary>The app of that profile has to be closed before a chat is written into it.</summary>
    bool NeedsClose(string profileId);

    void Export(string profileId, string chatId, string bundlePath);
    NativeImport ImportNative(string bundlePath, string profileId, CancellationToken ct);
    HandoffImport ImportHandoff(string bundlePath, string profileId);

    /// <summary>The app brings a Claude chat in with an importer of its own.</summary>
    bool ImportsClaude => false;

    ExternalImport ImportExternalClaude(string bundlePath, string profileId) => new("skipped");

    /// <summary>A copy between two profiles that needs no bundle; null when the chat has to be exported.</summary>
    CopyResult? CopyInPlace(string sourceProfileId, string chatId, string targetProfileId) => null;
}
