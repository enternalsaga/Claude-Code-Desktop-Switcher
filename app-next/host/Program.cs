using System.Diagnostics;

namespace Switcher;

internal static class Program
{
    public const string AppUserModelId = "enternalsaga.ClaudeSwitcher.Next";

    [STAThread]
    private static void Main(string[] args)
    {
        var started = Stopwatch.StartNew();
        Win32.SetProcessAppId(AppUserModelId);
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(HostOptions.Parse(args), started));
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
