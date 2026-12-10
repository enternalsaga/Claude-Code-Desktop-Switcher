using System.Diagnostics;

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
        // a dev run (dev.ps1, any worktree) may run beside others and beside a built copy
        using var instance = options.DevUrl is null ? SingleInstance.TryStart() : null;
        if (options.DevUrl is null && instance is null) return;
        var form = new MainForm(options, started);
        instance?.Listen(() => { if (form.IsHandleCreated) form.BeginInvoke(() => TrayHost.Show(form)); });
        Application.Run(form);
    }
}

/// <summary>Command line: --dev-url URL (load the Vite server), --cdp-port N (remote debugging, for measurements), --no-devtools.</summary>
public sealed record HostOptions(string? DevUrl, int CdpPort, bool DevTools)
{
    public static HostOptions Parse(string[] args)
    {
        string? devUrl = null;
        var port = 0;
        var devTools = true;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dev-url" && i + 1 < args.Length) devUrl = args[++i];
            else if (args[i] == "--cdp-port" && i + 1 < args.Length) _ = int.TryParse(args[++i], out port);
            else if (args[i] == "--no-devtools") devTools = false;
        }
        return new HostOptions(devUrl, port, devTools && devUrl is not null);
    }
}
