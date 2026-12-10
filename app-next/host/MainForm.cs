using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Switcher;

/// <summary>A window with one WebView2 control. Everything visible is the web UI.</summary>
public sealed class MainForm : Form
{
    private const string DistHost = "app.switcher.local";
    private readonly WebView2 web = new() { Dock = DockStyle.Fill };
    private readonly HostOptions options;
    private readonly Stopwatch started;

    public MainForm(HostOptions options, Stopwatch started)
    {
        this.options = options;
        this.started = started;
        Text = "Claude Switcher (spike)";
        ClientSize = new Size(1000, 720);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(web);
        Load += async (_, _) => await StartAsync();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.SetWindowAppId(Handle, Program.AppUserModelId);
    }

    private async Task StartAsync()
    {
        try
        {
            var root = AppPaths.AppRoot();
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(root, ".webview2"),
                new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = options.CdpPort > 0 ? $"--remote-debugging-port={options.CdpPort}" : "" });
            await web.EnsureCoreWebView2Async(env);
            var core = web.CoreWebView2;

            string url;
            if (options.DevUrl is not null) url = options.DevUrl;
            else
            {
                var dist = Path.Combine(root, "ui", "dist");
                if (!File.Exists(Path.Combine(dist, "index.html"))) throw new FileNotFoundException("ui\\dist is missing: run `npm run build` in app-next\\ui, or start dev.ps1.");
                core.SetVirtualHostNameToFolderMapping(DistHost, dist, CoreWebView2HostResourceAccessKind.DenyCors);
                url = $"https://{DistHost}/index.html";
            }

            var bridge = new Bridge(core, new Uri(url), this);
            new Api(bridge, started, this).Register();
            core.Settings.AreDevToolsEnabled = options.DevUrl is not null;
            core.Navigate(url);
            if (options.DevTools) core.OpenDevToolsWindow();
            Console.WriteLine($"host: webview ready after {started.ElapsedMilliseconds} ms, loading {url}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"host: start failed: {ex}");
            MessageBox.Show(this, ex.Message, Text);
            Close();
        }
    }
}

public static class AppPaths
{
    /// <summary>app-next, found upwards from the build output folder.</summary>
    public static string AppRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "app-next.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("app-next.slnx was not found above the build output.");
    }
}
