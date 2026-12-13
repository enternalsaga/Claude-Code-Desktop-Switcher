using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher;

[Bridge("chats.pipeline.plan")] public sealed record ChatsPlanRequest(IReadOnlyList<ChatStep> Steps) : IJobRequest<BatchPlan>;
[Bridge("chats.pipeline.apply", Write = true)] public sealed record ChatsApplyRequest(BatchPlan Plan) : IJobRequest<BatchResult>;

/// <summary>Writes at once, with no plan: what is refused is told per row.</summary>
[Bridge("chats.rename", Write = true)] public sealed record ChatsRenameRequest(IReadOnlyList<RenameItem> Items) : IRequest<ChatsRenameResult>;

public sealed record ChatsRenameResult(IReadOnlyList<RenameResult> Rows);

/// <summary>UI-43: the profiles a queued rename of these rows waits for.</summary>
[Bridge("chats.rename.profiles")] public sealed record ChatsRenameProfilesRequest(IReadOnlyList<RenameItem> Items) : IRequest<QueueProfiles>;

/// <summary>UI-47, UI-56: Claude chats pointed at another folder that exists. Writes at once; what is refused is told per row.</summary>
[Bridge("chats.relocate", Write = true)] public sealed record ChatsRelocateRequest(IReadOnlyList<RelocateItem> Items, string Folder) : IRequest<ChatsRelocateResult>;

public sealed record ChatsRelocateResult(IReadOnlyList<RelocateResult> Rows);

/// <summary>UI-47: the profiles a relocation of these rows writes to, for its confirmation.</summary>
[Bridge("chats.relocate.profiles")] public sealed record ChatsRelocateProfilesRequest(IReadOnlyList<RelocateItem> Items) : IRequest<QueueProfiles>;

/// <summary>The next step of a handoff: the prompt onto the clipboard and the target profile opened (Start-HarnessHandoff).</summary>
[Bridge("harness.handoff", Write = true)]
public sealed record HarnessHandoffRequest(string Harness, string ProfileId, string Prompt, string? Url) : IRequest<ProfileRunResult>;

/// <summary>What a handoff touches. Tests give doubles, so no test uses the clipboard or starts an app.</summary>
public sealed record HandoffServices(Action<string> Copy, Action<string> Open, Func<string, string, Task<ProfileRunResult>> Launch)
{
    public static HandoffServices Windows(Func<string, Task<LaunchResult>> claude) => new(
        text =>
        {
            // the clipboard needs a thread of its own kind (STA), which a pool thread is not
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try { System.Windows.Forms.Clipboard.SetText(text); }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure is not null) throw new BridgeException(BridgeError.Internal, $"The prompt could not be copied: {failure.Message}");
        },
        link => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link) { UseShellExecute = true })?.Dispose(),
        async (harness, id) =>
        {
            bool Same(string other) => other.Equals(id, StringComparison.OrdinalIgnoreCase);
            if (harness == "claude")
            {
                var result = await claude(id);
                return new ProfileRunResult(result.Status);
            }
            if (harness == "codex")
            {
                var codex = CodexServices.Windows();
                var profile = codex.Profiles.Known().FirstOrDefault(p => Same(p.Id))
                    ?? throw new BridgeException(BridgeError.Invalid, $"no Codex profile '{id}'");
                return new ProfileRunResult(codex.App.Start(profile));
            }
            var agy = AgyServices.Windows();
            var app = agy.Profiles.Get().FirstOrDefault(p => Same(p.Id))
                ?? throw new BridgeException(BridgeError.Invalid, $"no Antigravity app '{id}'");
            // the agy CLI has no window to open: the prompt on the clipboard is the whole step
            return new ProfileRunResult(app.Kind == "cli" ? "copied" : agy.App.Start(app));
        });
}

/// <summary>The chat writes: staged steps are planned (reads only), shown, then applied. Core does the work.</summary>
public static class ChatOpsEndpoints
{
    private static readonly Lazy<ProfileRunServices> Run = ProfileRunServices.Shared;

    public static void Register(Dispatcher calls)
    {
        Register(calls, () => Machine.Here().Pipeline(Reopen(Run.Value)), () => Machine.Here().CliFolders(), ThisOrca);
        RegisterHandoff(calls, () => HandoffServices.Windows(id => Reopen(Run.Value).LaunchAsync(id)));
    }

    public static void RegisterHandoff(Dispatcher calls, Func<HandoffServices> services) =>
        calls.Handle<HarnessHandoffRequest, ProfileRunResult>(r => Task.Run(() => Handoff(services(), r)));

    // the page names the target; the only link it may open is the one Core makes for Codex
    private static async Task<ProfileRunResult> Handoff(HandoffServices s, HarnessHandoffRequest r)
    {
        if (r.Harness is not ("claude" or "codex" or "antigravity")) throw new BridgeException(BridgeError.Invalid, $"unknown harness '{r.Harness}'");
        var link = r.Url is { Length: > 0 } url ? url : null;
        if (link is not null && (r.Harness != "codex" || !link.StartsWith("codex://threads/new?", StringComparison.Ordinal)))
            throw new BridgeException(BridgeError.Invalid, "That link cannot be opened.");
        s.Copy(r.Prompt);
        try
        {
            if (link is null) return await s.Launch(r.Harness, r.ProfileId);
            s.Open(link);
            return new("started");
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return new("failed", ex.Message); }
    }

    /// <summary>The record repair of this computer, with the same profiles and running check as the pipeline.</summary>
    public static ChatRepair Repair() => Machine.Here().Repair();

    private static ReopenLauncher Reopen(ProfileRunServices s) => new(s.Launcher, s.List, s.Started);

    /// <summary>The pipeline is asked for on each call, so that a changed install or setting is seen.</summary>
    public static void Register(Dispatcher calls, Func<ChatPipeline> pipeline, Func<IReadOnlyList<string>> cliFolders,
        Func<OrcaHost?>? orca = null)
    {
        calls.Handle<ChatsRenameRequest, ChatsRenameResult>(r => Task.Run(() => new ChatsRenameResult(pipeline().Rename(r.Items, cliFolders()))));
        calls.Handle<ChatsRenameProfilesRequest, QueueProfiles>(r => Task.Run(() => new QueueProfiles(pipeline().RenameProfiles(r.Items))));
        calls.Handle<ChatsRelocateRequest, ChatsRelocateResult>(r => Task.Run(() => new ChatsRelocateResult(pipeline().Relocate(r.Items, r.Folder, cliFolders(), OrcaRuns(orca?.Invoke())))));
        calls.Handle<ChatsRelocateProfilesRequest, QueueProfiles>(r => Task.Run(() => new QueueProfiles(pipeline().RelocateProfiles(r.Items))));
        calls.HandleJob<ChatsPlanRequest, BatchPlan>((r, _, cancel) => pipeline().BatchPlanAsync(r.Steps, cancel));
        calls.HandleJob<ChatsApplyRequest, BatchResult>((r, progress, cancel) => pipeline().BatchApplyAsync(r.Plan, progress, cancel));
    }

    /// <summary>The Orca of this computer, null without one.</summary>
    public static OrcaHost? ThisOrca() => OrcaHost.ThisComputer() is var orca && Directory.Exists(orca.DataDir) ? orca : null;

    /// <summary>UI-56: why a session cannot be moved because it is Orca's, or "". Data that cannot be read refuses, as Storage does.</summary>
    public static Func<string, string> OrcaRuns(OrcaHost? host)
    {
        // no Orca, or one that never had a worker
        if (host is null || !File.Exists(Path.Combine(host.DataDir, "orchestration.db"))) return _ => "";
        var listing = OrcaWorkers.Read(host.DataDir, host.HandoffDir);
        if (listing.Problem.Length > 0) return _ => $"Orca's data can't be read ({listing.Problem}): can't tell which chats are Orca's.";
        var ids = listing.Workers.Select(w => w.ProviderId).Where(id => id.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return id => ids.Contains(id) ? "Orca runs this chat in its own worktree" : "";
    }

    /// <summary>Storage.ArchiveTarget when it is a folder with a full path. Merged originals cannot go to Drive from here.</summary>
    public static string? ArchiveFolder(JsonNode? setting) =>
        setting is JsonObject target && Text(target["kind"]) == "local" && Text(target["path"]) is { } path && Path.IsPathFullyQualified(path)
            ? path.TrimEnd('\\') : null;

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>This computer's Claude: where the profiles are and how one is closed and opened.</summary>
    private sealed record Machine(InstallFolders Folders, SettingsStore Settings, InstallDetection Detection, InstallInfo Install)
    {
        public static Machine Here()
        {
            var folders = InstallFolders.Current();
            var settings = new SettingsStore(Path.Combine(folders.LocalAppData, "ClaudeProfiles", "settings.json"));
            var detection = new InstallDetection(new WindowsClaudeSystem(), folders);
            var install = detection.Resolve(settings, allowCache: true)
                ?? throw new BridgeException(BridgeError.Invalid, "Could not find the Claude desktop app on this computer.");
            return new(folders, settings, detection, install);
        }

        private string Home => Path.Combine(Folders.LocalAppData, "ClaudeProfiles", ".switcher");

        public ChatPipeline Pipeline(IProfileLauncher launcher)
        {
            var (profiles, claudeHome, writer, state) = Parts();
            return new ChatPipeline(profiles, claudeHome, writer, state, launcher,
                ArchiveFolder(Settings.Get("Storage.ArchiveTarget")), Log, Transfer(profiles, claudeHome, writer, state));
        }

        public IReadOnlyList<string> CliFolders()
        {
            try { return ClaudeCliFolders.Find(new ProcessSnapshot(new WmiProcessSource()), RunningMap.DesktopExePattern(Install.Exe, Install.IsMsix)); }
            // not knowing blocks: '*' stands for a CLI whose folder could not be read
            catch (Exception ex) when (ex is System.Management.ManagementException or InvalidOperationException or System.Runtime.InteropServices.COMException) { return ["*"]; }
        }

        private static void Log(string message) => Console.WriteLine($"chats: {message}");

        /// <summary>Chats between the apps. Bundles and handoff files go where the old switcher keeps them.</summary>
        private TransferService Transfer(Func<IReadOnlyList<ChatProfile>> profiles, string claudeHome, SafeWriter writer, IProfileState state)
        {
            var codex = CodexServices.Windows();
            var agy = AgyServices.Windows();
            var sync = new SyncSettings(Settings, new DriveFsSystem());
            ExportOptions Options(string label)
            {
                var machine = sync.Machine();
                return new(label, machine.Id, machine.Name, sync.PathRoots());
            }
            CodexAppServer Server(string home) =>
                CodexAppServer.Start(codex.App.Find().CodexExe ?? throw new IOException("codex.exe was not found."), home);
            var handoffs = Path.Combine(Home, "handoff");
            return new TransferService(
            [
                // Claude is installed: this pipeline is only made when it was found
                new ClaudeTransfer(() => true, profiles, claudeHome, writer, state, Options, handoffs, Log),
                new CodexTransfer(() => codex.App.Find().Installed, codex.Profiles, codex.Guard, writer, codex.Register, Server,
                    claudeHome, Options, handoffs, Log),
                new AgyTransferHarness(agy.Profiles, codex.Guard, writer, Options, handoffs, Log),
            ], handoffs);
        }

        public ChatRepair Repair()
        {
            var (profiles, claudeHome, writer, state) = Parts();
            return new ChatRepair(profiles, claudeHome, writer, state, message => Console.WriteLine($"chats: {message}"));
        }

        private (Func<IReadOnlyList<ChatProfile>> Profiles, string ClaudeHome, SafeWriter Writer, IProfileState State) Parts()
        {
            var paths = new ProfilePaths(Folders.LocalAppData, Install.DefaultProfilePath, Install.IsMsix);
            var list = new ProfilesList(paths, Settings, () => new Dictionary<string, int>());
            var processes = new WmiProcessSource();
            var state = new ProfileState(new ProfileGuard(new RunningMap(processes)),
                RunningMap.DesktopExePattern(Install.Exe, Install.IsMsix), paths.DefaultProfilePath, new GracefulQuit(processes));
            var claudeHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            return (() => ChatProfile.From(list, paths), claudeHome, new SafeWriter(Home), state);
        }
    }
}

/// <summary>Opens a profile that Apply closed, with the follow-up of the Launch action (the taskbar identity of its window).</summary>
public sealed class ReopenLauncher(
    IProfileLauncher launcher, Func<IReadOnlyList<ProfileListItem>> list, Action<ProfileListItem, LaunchResult> started) : IProfileLauncher
{
    public async Task<LaunchResult> LaunchAsync(string profileId, CancellationToken ct = default)
    {
        var result = await launcher.LaunchAsync(profileId, ct);
        if (result.Status == "started" && list().FirstOrDefault(p => p.Id == profileId) is { } profile) started(profile, result);
        return result;
    }
}
