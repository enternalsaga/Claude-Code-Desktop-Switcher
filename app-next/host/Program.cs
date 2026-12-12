using System.Diagnostics;
using Switcher.Core;

namespace Switcher;

internal static class Program
{
    public const string AppUserModelId = "enternalsaga.SessionManager";

    [STAThread]
    private static void Main(string[] args)
    {
        var started = Stopwatch.StartNew();
        Win32.SetProcessAppId(AppUserModelId);
        ApplicationConfiguration.Initialize();
        // before anything reads the arguments: the link comes from a browser
        if (args.Any(a => a.Equals("-HandleLink", StringComparison.OrdinalIgnoreCase)))
        {
            Environment.ExitCode = HandleLink(args);
            return;
        }
        var options = HostOptions.Parse(args);
        if (options.Launch is { } value)
        {
            Environment.ExitCode = Launch(value);
            return;
        }
        // a dev run (dev.ps1, any worktree) may run beside others and beside a built copy
        using var instance = options.DevUrl is null ? SingleInstance.TryStart(showRunning: !options.Tray && !options.AddAccount) : null;
        if (options.DevUrl is null && instance is null)
        {
            if (options.AddAccount && !SingleInstance.TryForward(AddAccountRequest, out _))
                MessageBox.Show("The running SessionJanus did not answer. Add the account from its tray icon.", "SessionJanus");
            return;
        }
        // with nothing running, -AddAccount starts into the tray and asks there
        var form = new MainForm(options.AddAccount ? options with { Tray = true } : options, started);
        if (options.AddAccount) form.AddAccount();
        instance?.Listen(() => { if (form.IsHandleCreated) form.BeginInvoke(() => TrayHost.Show(form)); });
        var launches = CommandLaunch.Windows();
        instance?.Serve(forwarded =>
        {
            if (forwarded != AddAccountRequest) return launches.RunAsync(forwarded, stay: false);
            form.BeginInvoke(form.AddAccount);
            return Task.CompletedTask;
        });
        // a development run never deletes anything by itself
        if (options.DevUrl is null)
        {
            QuarantineHost.StartPurging();
            _ = Task.Run(StorageWriteEndpoints.RemoveStaleTemps);
        }
        Application.Run(form);
    }

    // no profile has a "?" in its name, so this is never one
    private const string AddAccountRequest = "?add-account";

    /// <summary>
    /// Windows runs "-HandleLink &lt;url&gt;" for every claude:// link while the routing is on. A quote inside a crafted link splits it
    /// into more arguments, so with -HandleLink nothing else may come (Test-HandleLinkAlone).
    /// </summary>
    private static int HandleLink(string[] args)
    {
        var root = Path.Combine(InstallFolders.Current().LocalAppData, "ClaudeProfiles");
        var log = new RouterLog(Path.Combine(root, ".switcher"));
        if (!HostOptions.IsHandleLinkAlone(args))
        {
            log.Write("Refused: -HandleLink arrived together with other parameters.");
            return 0;
        }
        try
        {
            var launcher = ProfileRunServices.Shared.Value.Launcher;
            var settings = new SettingsStore(Path.Combine(root, "settings.json"));
            ProfileMachine.Current(settings).Router(launcher).RouteAsync(args.Length > 1 ? args[1] : "").GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex)
        {
            // never the link: a sign-in link carries a code
            log.Write($"A claude:// link could not be opened: {ex.Message}");
            MessageBox.Show(ex.Message, "SessionJanus", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    // no window: the running Session Manager takes it, else this process starts the app and leaves
    private static int Launch(string value)
    {
        if (!SingleInstance.TryForward(value, out var failure))
        {
            try { CommandLaunch.Windows().RunAsync(value, stay: true).GetAwaiter().GetResult(); }
            catch (Exception ex) { failure = ex.Message; }
        }
        if (failure is null) return 0;
        var log = Path.Combine(InstallFolders.Current().LocalAppData, "ClaudeProfiles", "switcher-error.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            File.AppendAllText(log, $"[{DateTime.Now:yyyy-MM-ddTHH:mm:ss}] -Launch {value}: {failure}\r\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        // a shortcut that fails without a box looks like nothing happening
        MessageBox.Show($"{failure}\r\n\r\nDetails written to:\r\n{log}", "SessionJanus", MessageBoxButtons.OK, MessageBoxIcon.Error);
        return 1;
    }
}

/// <summary>
/// Command line: -Launch &lt;profile | codex:id | antigravity:id&gt; (start that app, no window), -Tray (start in the notification
/// area), -AddAccount (a new Claude account), -HandleLink &lt;url&gt; (alone: a claude:// link from Windows); for development --dev-url URL (load the Vite server), --cdp-port N (remote debugging, for measurements), --no-devtools.
/// </summary>
public sealed record HostOptions(string? DevUrl, int CdpPort, bool DevTools, string? Launch = null, bool Tray = false, bool AddAccount = false)
{
    /// <summary>True for "-HandleLink" with at most the link after it.</summary>
    public static bool IsHandleLinkAlone(string[] args) =>
        args.Length is 1 or 2 && args[0].Equals("-HandleLink", StringComparison.OrdinalIgnoreCase);

    public static HostOptions Parse(string[] args)
    {
        string? devUrl = null, launch = null;
        var port = 0;
        var devTools = true;
        bool tray = false, addAccount = false;
        bool Is(int i, string name) => args[i].Equals(name, StringComparison.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dev-url" && i + 1 < args.Length) devUrl = args[++i];
            else if (args[i] == "--cdp-port" && i + 1 < args.Length) _ = int.TryParse(args[++i], out port);
            else if (args[i] == "--no-devtools") devTools = false;
            else if (Is(i, "-Launch") && i + 1 < args.Length) launch = args[++i];
            else if (Is(i, "-Tray")) tray = true;
            else if (Is(i, "-AddAccount")) addAccount = true;
        }
        return new HostOptions(devUrl, port, devTools && devUrl is not null, launch, tray, addAccount);
    }
}
