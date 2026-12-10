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
        var options = HostOptions.Parse(args);
        if (options.Launch is { } value)
        {
            Environment.ExitCode = Launch(value);
            return;
        }
        // a dev run (dev.ps1, any worktree) may run beside others and beside a built copy
        using var instance = options.DevUrl is null ? SingleInstance.TryStart(showRunning: !options.Tray) : null;
        if (options.DevUrl is null && instance is null) return;
        var form = new MainForm(options, started);
        instance?.Listen(() => { if (form.IsHandleCreated) form.BeginInvoke(() => TrayHost.Show(form)); });
        var launches = CommandLaunch.Windows();
        instance?.Serve(forwarded => launches.RunAsync(forwarded, stay: false));
        Application.Run(form);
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
        MessageBox.Show($"{failure}\r\n\r\nDetails written to:\r\n{log}", "Session Manager", MessageBoxButtons.OK, MessageBoxIcon.Error);
        return 1;
    }
}

/// <summary>
/// Command line: -Launch &lt;profile | codex:id | antigravity:id&gt; (start that app, no window), -Tray (start in the notification
/// area); for development --dev-url URL (load the Vite server), --cdp-port N (remote debugging, for measurements), --no-devtools.
/// </summary>
public sealed record HostOptions(string? DevUrl, int CdpPort, bool DevTools, string? Launch = null, bool Tray = false)
{
    public static HostOptions Parse(string[] args)
    {
        string? devUrl = null, launch = null;
        var port = 0;
        var devTools = true;
        var tray = false;
        bool Is(int i, string name) => args[i].Equals(name, StringComparison.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dev-url" && i + 1 < args.Length) devUrl = args[++i];
            else if (args[i] == "--cdp-port" && i + 1 < args.Length) _ = int.TryParse(args[++i], out port);
            else if (args[i] == "--no-devtools") devTools = false;
            else if (Is(i, "-Launch") && i + 1 < args.Length) launch = args[++i];
            else if (Is(i, "-Tray")) tray = true;
        }
        return new HostOptions(devUrl, port, devTools && devUrl is not null, launch, tray);
    }
}
