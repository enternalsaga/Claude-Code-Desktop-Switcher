using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Switcher.Core;

namespace Switcher;

[Bridge("mirror.status")] public sealed record MirrorStatusRequest : IRequest<MirrorStatusResult>;
[Bridge("mirror.chat")] public sealed record MirrorChatRequest(string Harness, string ProfileId, string ChatId) : IRequest<MirrorChatState>;
[Bridge("mirror.pin", Write = true)] public sealed record MirrorPinRequest(string Harness, string ProfileId, string ChatId) : IRequest<MirrorResult>;
[Bridge("mirror.unpin", Write = true)] public sealed record MirrorUnpinRequest(string Harness, string ChatId) : IRequest<MirrorResult>;
/// <summary>A null <paramref name="CodexProfileId"/> turns the sync off.</summary>
[Bridge("mirror.codexSync", Write = true)] public sealed record MirrorCodexSyncRequest(string ChatId, string? CodexProfileId) : IRequest<MirrorResult>;
[Bridge("mirror.reflect", Write = true)]
public sealed record MirrorReflectRequest(string Harness, string ChatId, string TargetHarness, string TargetProfileId) : IRequest<MirrorReflectResult>;
// a read: it only opens the file, so it works while the old switcher runs
[Bridge("mirror.open")] public sealed record MirrorOpenRequest(string Harness, string ChatId) : IRequest<MirrorResult>;

/// <summary>One pinned chat as the Mirror column shows it. <paramref name="Harness"/> is the page's name of it.</summary>
public sealed record MirrorPinned(string Harness, string ChatId, string Text);
public sealed record MirrorStatusResult(IReadOnlyList<MirrorPinned> Pins);
/// <summary>What the menu of one chat offers.</summary>
public sealed record MirrorChatState(bool Pinned, bool CanPin, bool CodexSync, bool CanOpen);
public sealed record MirrorResult(string Status, string? Reason = null);
/// <summary>"deeplink": Codex is already open with the prompt. "clipboard": the page copies the prompt and starts the target.</summary>
public sealed record MirrorReflectResult(string Status, string? Reason = null, string? Mode = null, string? Prompt = null);

/// <summary>What the mirror methods work with. Tests give temp folders and fakes, so no real transcript or app is touched.</summary>
/// <param name="Find">The chat behind a row, with the page's harness name; null when it is not there.</param>
/// <param name="Tick">How often the live mirror runs; null never starts the timer.</param>
public sealed record MirrorServices(
    string Folder, WriteGate Gate, Func<string, string, string, MirrorChat?> Find, Func<MirrorService> Create,
    Func<string, bool> IsDefaultCodex, Action<string> Open, TimeSpan? Tick)
{
    public static MirrorServices Windows()
    {
        var root = Path.Combine(InstallFolders.Current().LocalAppData, "ClaudeProfiles");
        var folder = Path.Combine(root, ".switcher", "live-mirror");
        var claudeHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        var import = new CodexExternalImport(home =>
            CodexAppServer.Start(CodexServices.Windows().App.Find().CodexExe ?? throw new CodexException("codex.exe was not found."), home), claudeHome);
        return new MirrorServices(folder, new WriteGate(), (harness, profileId, chatId) => FindChat(claudeHome, harness, profileId, chatId),
            () => new MirrorService(folder, MirrorReaders.Default(),
                MirrorCodexSync.Through(import, () => CodexServices.Windows().Profiles.Known()),
                () => CodexServices.Windows().Profiles.Known().Select(p => new MirrorCodexProfile(p.Id, p.IsDefault)).ToList()),
            id => CodexServices.Windows().Profiles.Known().Any(p => p.IsDefault && p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)),
            target => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(),
            TimeSpan.FromMilliseconds(500));
    }

    /// <summary>One thread by its id: the menu of a row asks this, so the whole list is not read for it.</summary>
    public static MirrorChat? CodexChat(CodexProfile profile, string chatId)
    {
        if (CodexChats.ThreadRow(profile, chatId) is not { } row) return null;
        string Text(string column) => row.GetValueOrDefault(column)?.ToString() ?? "";
        var title = Text("name") is { Length: > 0 } name ? name : Text("title") is { Length: > 0 } first ? first : chatId;
        var rollout = CodexChats.ResolveRollout(Text("rollout_path")) ?? CodexChats.FromCodexPath(Text("rollout_path"));
        return new MirrorChat("codex", chatId, title, CodexChats.FromCodexPath(Text("cwd")), profile.Id, RolloutPath: rollout);
    }

    private static MirrorChat? FindChat(string claudeHome, string harness, string profileId, string chatId)
    {
        bool Same(string id) => id.Equals(chatId, StringComparison.OrdinalIgnoreCase);
        switch (harness)
        {
            case "claude":
                // the id is the record's file name: only that file is read, not the whole profile
                if (chatId.Length == 0 || chatId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
                var (all, profile) = AppEndpoints.Find(profileId);
                var sessions = new DirectoryInfo(all.SessionRoot(profile));
                if (!sessions.Exists) return null;
                var record = sessions.EnumerateFiles(chatId + ".json", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                    .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (record is null || ChatHead.Read(record.FullName) is not { } head) return null;
                return new MirrorChat("claude", chatId, head.FirstValue("title", "name", "summary", "customTitle", "displayName") ?? "",
                    head.FirstValue("cwd", "originCwd", "workingDirectory") ?? "", profile.Id, head.FirstValue("cliSessionId") ?? "", claudeHome);
            case "codex":
                var codex = CodexServices.Windows().Profiles.Known().FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
                return codex is null ? null : CodexChat(codex, chatId);
            case "agy":
                var app = AgyServices.Windows().Profiles.Get().FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
                if (app is null || AgyChats.List(app).FirstOrDefault(c => Same(c.ChatId)) is not { } talk) return null;
                return new MirrorChat("antigravity", talk.ChatId, talk.Title, talk.Cwd ?? "", app.Id, DataDir: app.DataDir);
            default: return null;
        }
    }
}

/// <summary>
/// The one live mirror of the process. It runs only while the old switcher is closed (D3): that app mirrors the same pins.json,
/// so while it is open nothing here writes and the column shows what it last saved.
/// </summary>
public sealed class MirrorHost(MirrorServices services) : IDisposable
{
    private readonly object sync = new();
    private MirrorService? service;
    private System.Threading.Timer? timer;
    private string failure = "";

    public MirrorServices Services => services;

    /// <summary>One call on the service, which is made and started on the first one.</summary>
    public T With<T>(Func<MirrorService, T> act)
    {
        lock (sync) return act(Running());
    }

    private MirrorService Running()
    {
        if (service is null)
        {
            var made = services.Create();
            made.Start();
            service = made;
            if (services.Tick is { } every) timer ??= new System.Threading.Timer(_ => Tick(), null, every, every);
        }
        return service;
    }

    private bool HasPins => File.Exists(Path.Combine(services.Folder, "pins.json"));

    public void Tick()
    {
        // a long export is not queued up behind itself
        if (!Monitor.TryEnter(sync)) return;
        try
        {
            if (services.Gate.Blocked) Stop();
            else if (HasPins) Running().Tick();
            failure = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // once, not twice a second
            if (failure != ex.Message) Console.WriteLine($"mirror: {failure = ex.Message}");
        }
        finally { Monitor.Exit(sync); }
    }

    public IReadOnlyList<(MirrorPin Pin, string Text)> Status()
    {
        lock (sync)
        {
            if (services.Gate.Blocked)
            {
                Stop();
                return MirrorPins.Read(services.Folder).Select(p => (p, Saved(p))).ToList();
            }
            if (!HasPins) return [];
            var running = Running();
            return running.Pins.Select(p => (p, running.StatusText(p.Harness, p.Id))).ToList();
        }
    }

    private static string Saved(MirrorPin p) => MirrorStatus.Text(p.State, "", p.CodexSync, p.CodexSyncStatus,
        DateTimeOffset.TryParse(p.CodexSyncAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null, p.CodexSyncError);

    private void Stop()
    {
        service?.Dispose();
        service = null;
    }

    public void Dispose()
    {
        timer?.Dispose();
        lock (sync) Stop();
    }
}

/// <summary>Pin and unpin, Reflect to, Sync to Codex, Open mirror file and the Mirror column (Ui.Mirror.ps1).</summary>
public static class MirrorEndpoints
{
    public static void Register(Dispatcher calls, Func<MirrorServices>? services = null)
    {
        // made on the first call: registering touches nothing
        var host = new Lazy<MirrorHost>(() => new MirrorHost((services ?? MirrorServices.Windows)()));
        calls.Handle<MirrorStatusRequest, MirrorStatusResult>(_ => Task.Run(() => new MirrorStatusResult(
            host.Value.Status().Select(s => new MirrorPinned(PageName(s.Pin.Harness), s.Pin.Id, s.Text)).ToList())));
        calls.Handle<MirrorChatRequest, MirrorChatState>(r => Task.Run(() => State(host.Value, r)));
        calls.Handle<MirrorPinRequest, MirrorResult>(r => Task.Run(() => Pin(host.Value, r)));
        calls.Handle<MirrorUnpinRequest, MirrorResult>(r => Task.Run(() => host.Value.With(s =>
        {
            s.Unpin(CoreName(r.Harness), r.ChatId);
            return new MirrorResult("done");
        })));
        calls.Handle<MirrorCodexSyncRequest, MirrorResult>(r => Task.Run(() => host.Value.With(s =>
        {
            if (Find(s, "claude", r.ChatId) is null) return new MirrorResult("failed", NotPinned);
            s.SetCodexSync("claude", r.ChatId, r.CodexProfileId);
            return new MirrorResult("done");
        })));
        calls.Handle<MirrorReflectRequest, MirrorReflectResult>(r => Task.Run(() => Reflect(host.Value, r)));
        calls.Handle<MirrorOpenRequest, MirrorResult>(r => Task.Run(() => OpenFile(host.Value, r)));
    }

    private const string NotPinned = "This chat is not pinned.";

    private static string CoreName(string harness) => harness == "agy" ? "antigravity" : harness;

    private static string PageName(string harness) => harness == "antigravity" ? "agy" : harness;

    private static MirrorPin? Find(MirrorService s, string harness, string chatId) =>
        s.Pins.FirstOrDefault(p => p.Key == MirrorPins.Key(CoreName(harness), chatId));

    private static MirrorChatState State(MirrorHost host, MirrorChatRequest r)
    {
        var folder = host.Services.Folder;
        // read from the file, so opening a menu starts nothing
        var pin = MirrorPins.Read(folder).FirstOrDefault(p => p.Key == MirrorPins.Key(CoreName(r.Harness), r.ChatId));
        if (pin is not null) return new(true, true, pin.CodexSync, File.Exists(pin.MirrorPath));
        var chat = host.Services.Find(r.Harness, r.ProfileId, r.ChatId);
        return new(false, chat is not null && MirrorPins.Source(chat) is not null, false, false);
    }

    private static MirrorResult Pin(MirrorHost host, MirrorPinRequest r)
    {
        try
        {
            var chat = host.Services.Find(r.Harness, r.ProfileId, r.ChatId) ?? throw new InvalidOperationException("no-source");
            host.With(s => s.Pin(chat));
            return new("done");
        }
        catch (InvalidOperationException ex)
        {
            return new("failed", ex.Message switch
            {
                "already-pinned" => "This chat is already pinned.",
                "pin-limit" => $"{MirrorPins.Limit} chats are already pinned. Unpin one first.",
                "no-source" => "This chat has no transcript to mirror.",
                var other => other,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new("failed", ex.Message); }
    }

    private static MirrorReflectResult Reflect(MirrorHost host, MirrorReflectRequest r)
    {
        try
        {
            var prompt = host.With(s =>
            {
                if (Find(s, r.Harness, r.ChatId) is not { } pin) return null;
                // the target reads the file now, not after the next change of the source
                if (MirrorExport.Export(pin, MirrorReaders.Default(), DateTimeOffset.UtcNow) != "unchanged")
                    MirrorPins.Write(host.Services.Folder, s.Pins);
                return (Text: MirrorPins.HandoffPrompt(pin), pin.Cwd) as (string Text, string Cwd)?;
            });
            if (prompt is not var (text, cwd)) return new("failed", NotPinned);
            if (r.TargetHarness == "codex" && host.Services.IsDefaultCodex(r.TargetProfileId))
            {
                // deep links always reach the Default app; a long one is cut off by Windows, so it takes the clipboard
                var url = "codex://threads/new?prompt=" + Uri.EscapeDataString(text)
                    + (cwd.Length > 0 && Directory.Exists(cwd) ? "&path=" + Uri.EscapeDataString(cwd) : "");
                if (url.Length <= 2000)
                {
                    host.Services.Open(url);
                    return new("done", Mode: "deeplink", Prompt: text);
                }
            }
            if (r.TargetHarness == "agy" && r.TargetProfileId == "ide" && LocalFolder(cwd))
                text += $" The work was done in the folder {cwd}; open that folder first.";
            return new("done", Mode: "clipboard", Prompt: text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or System.ComponentModel.Win32Exception)
        {
            return new("failed", ex.Message);
        }
    }

    private static bool LocalFolder(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(path, @"\A(?:[A-Za-z]:\\|\\\\[^\\])") && !path.Any(char.IsControl);

    private static MirrorResult OpenFile(MirrorHost host, MirrorOpenRequest r)
    {
        var path = MirrorPins.Read(host.Services.Folder).FirstOrDefault(p => p.Key == MirrorPins.Key(CoreName(r.Harness), r.ChatId))?.MirrorPath;
        if (path is null || !File.Exists(path)) return new("failed", "The mirror file is not there.");
        try
        {
            host.Services.Open(path);
            return new("done");
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return new("failed", ex.Message); }
    }
}
