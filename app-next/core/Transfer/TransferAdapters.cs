namespace Switcher.Core;

/// <summary>
/// The three apps as <see cref="TransferService"/> sees them. Each one only joins what the app's own export, import and
/// handoff already do. <c>options</c> gives what a bundle says about where it came from, for a profile name.
/// </summary>
public sealed class ClaudeTransfer(Func<bool> installed, Func<IReadOnlyList<ChatProfile>> profiles, string claudeHome, SafeWriter writer,
    IProfileState state, Func<string, ExportOptions> options, string handoffFolder, Action<string>? log = null) : ITransferHarness
{
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    public string Name => "claude";
    public bool Installed() => installed();
    public IReadOnlyList<TransferProfile> Profiles() => profiles().Select(p => new TransferProfile(Name, p.Id, p.Name)).ToList();
    public bool NeedsClose(string profileId) => false;

    private ChatProfile Profile(string id) =>
        profiles().FirstOrDefault(p => Same.Equals(p.Id, id)) ?? throw new IOException($"There is no Claude profile '{id}'.");

    private CodeSession Session(string profileId, string chatId) =>
        CodeSessions.List(Profile(profileId).SessionRoot).FirstOrDefault(s => Same.Equals(s.Id, chatId))
        ?? throw new IOException($"The chat {chatId} is not in that profile.");

    public void Export(string profileId, string chatId, string bundlePath) =>
        ClaudeExport.Export(Session(profileId, chatId), claudeHome, bundlePath, options(Profile(profileId).Name));

    public NativeImport ImportNative(string bundlePath, string profileId, CancellationToken ct)
    {
        var from = options(Profile(profileId).Name);
        var done = new ClaudeImport(writer, state, claudeHome, from.MachineId, from.PathRoots).Import(bundlePath, Profile(profileId), ct);
        return new(done.Status, done.Reason, done.Root, done.CwdMissing);
    }

    public HandoffImport ImportHandoff(string bundlePath, string profileId)
    {
        var written = HarnessHandoff.Write(bundlePath, handoffFolder, Name);
        return new(written.Path, written.Prompt);
    }

    public CopyResult? CopyInPlace(string sourceProfileId, string chatId, string targetProfileId)
    {
        var session = Session(sourceProfileId, chatId);
        var target = Profile(targetProfileId);
        var store = target.Store ?? throw new IOException($"Could not find {target.Name}'s chat folder.");
        var there = Path.Combine(store, Path.GetFileName(session.File));
        var newer = File.Exists(there) && ChatHead.Activity(ChatHead.Read(there), File.GetLastWriteTimeUtc(there)) > session.Activity;
        var txn = writer.Begin("copy-chat");
        try
        {
            var status = ChatCopy.Copy(session.File, store, writer, txn);
            writer.Complete(txn);
            return new(status, newer);
        }
        catch (Exception)
        {
            try { writer.Undo(txn); }
            catch (Exception undo) when (undo is IOException or UnauthorizedAccessException) { log?.Invoke($"Could not undo: {undo.Message}"); }
            throw;
        }
    }
}

public sealed class CodexTransfer(Func<bool> installed, CodexProfiles profiles, ProfileGuard guard, SafeWriter writer,
    Func<CodexProfile, string, bool> register, Func<string, CodexAppServer> start, string claudeHome,
    Func<string, ExportOptions> options, string handoffFolder, Action<string>? log = null) : ITransferHarness
{
    public string Name => "codex";
    public bool Installed() => installed();
    public IReadOnlyList<TransferProfile> Profiles() => profiles.Known().Select(p => new TransferProfile(Name, p.Id, p.Name)).ToList();
    public bool ImportsClaude => true;
    public bool NeedsClose(string profileId) => !guard.TestCodex(Profile(profileId).IsDefault, Profile(profileId).UserDataDir).Idle;

    private CodexProfile Profile(string id) => profiles.Known(includeTest: true).FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new IOException($"There is no Codex profile '{id}'.");

    public void Export(string profileId, string chatId, string bundlePath)
    {
        var profile = Profile(profileId);
        var chat = CodexChats.List(profile, log).FirstOrDefault(c => c.ChatId.Equals(chatId, StringComparison.OrdinalIgnoreCase))
            ?? throw new IOException($"The chat {chatId} is not in that profile.");
        CodexExport.Export(chat, bundlePath, options(profile.Name), log);
    }

    public NativeImport ImportNative(string bundlePath, string profileId, CancellationToken ct)
    {
        var done = new CodexImport(writer, guard, register, log).Native(bundlePath, Profile(profileId), ct);
        return new(done.Status, done.Reason);
    }

    public ExternalImport ImportExternalClaude(string bundlePath, string profileId)
    {
        var profile = Profile(profileId);
        var done = new CodexExternalImport(start, claudeHome).FromBundle(bundlePath, profile, options(profile.Name).PathRoots);
        return new(done.Status, done.ThreadId);
    }

    public HandoffImport ImportHandoff(string bundlePath, string profileId)
    {
        var profile = Profile(profileId);
        var plan = CodexImport.Handoff(bundlePath, profile, handoffFolder, options(profile.Name).PathRoots, "");
        return new(plan.Path, plan.Prompt, plan.Url);
    }
}

public sealed class AgyTransferHarness(AgyProfiles profiles, ProfileGuard guard, SafeWriter writer, Func<string, ExportOptions> options,
    string handoffFolder, Action<string>? log = null) : ITransferHarness
{
    public string Name => "antigravity";
    public bool Installed() => profiles.Get().Count > 0;
    public IReadOnlyList<TransferProfile> Profiles() => profiles.Get().Select(p => new TransferProfile(Name, p.Id, p.Name)).ToList();
    public bool NeedsClose(string profileId) =>
        Profile(profileId) is var profile && !guard.TestAntigravity(profile.Exe, profile.UserDataDir).Idle;

    private AgyProfile Profile(string id) => profiles.Get().FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new IOException($"There is no Antigravity app '{id}'.");

    public void Export(string profileId, string chatId, string bundlePath)
    {
        var profile = Profile(profileId);
        var chat = AgyChats.List(profile, log).FirstOrDefault(c => c.ChatId.Equals(chatId, StringComparison.OrdinalIgnoreCase))
            ?? throw new IOException($"The chat {chatId} is not in that app.");
        AgyTransfer.Export(chat, bundlePath, options(profile.Name));
    }

    public NativeImport ImportNative(string bundlePath, string profileId, CancellationToken ct)
    {
        var done = AgyTransfer.Import(bundlePath, Profile(profileId), writer, guard, ct);
        return new(done.Status, done.Reason);
    }

    public HandoffImport ImportHandoff(string bundlePath, string profileId)
    {
        var written = AgyTransfer.Handoff(bundlePath, Profile(profileId), handoffFolder);
        return new(written.Path, written.Prompt);
    }
}
