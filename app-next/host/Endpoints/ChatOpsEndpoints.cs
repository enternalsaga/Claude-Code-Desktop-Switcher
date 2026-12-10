using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher;

[Bridge("chats.pipeline.plan")] public sealed record ChatsPlanRequest(IReadOnlyList<ChatStep> Steps) : IJobRequest<BatchPlan>;
[Bridge("chats.pipeline.apply", Write = true)] public sealed record ChatsApplyRequest(BatchPlan Plan) : IJobRequest<BatchResult>;

/// <summary>The chat writes: staged steps are planned (reads only), shown, then applied. Core does the work.</summary>
public static class ChatOpsEndpoints
{
    private static readonly Lazy<ProfileRunServices> Run = ProfileRunServices.Shared;

    public static void Register(Dispatcher calls) => Register(calls, () => Machine.Here().Pipeline(Reopen(Run.Value)));

    /// <summary>The record repair of this computer, with the same profiles and running check as the pipeline.</summary>
    public static ChatRepair Repair() => Machine.Here().Repair();

    private static ReopenLauncher Reopen(ProfileRunServices s) => new(s.Launcher, s.List, s.Started);

    /// <summary>The pipeline is asked for on each call, so that a changed install or setting is seen.</summary>
    public static void Register(Dispatcher calls, Func<ChatPipeline> pipeline)
    {
        calls.HandleJob<ChatsPlanRequest, BatchPlan>((r, _, cancel) => pipeline().BatchPlanAsync(r.Steps, cancel));
        calls.HandleJob<ChatsApplyRequest, BatchResult>((r, progress, cancel) => pipeline().BatchApplyAsync(r.Plan, progress, cancel));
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
