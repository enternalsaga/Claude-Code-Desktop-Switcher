using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Switcher.Core;

namespace Switcher;

/// <summary>A window with one WebView2 control. Everything visible is the web UI.</summary>
public sealed class MainForm : Form
{
    private const string DistHost = "app.switcher.local";
    private readonly WebView2 web = new() { Dock = DockStyle.Fill };
    private readonly SplashCard splash = new() { Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
    private readonly HostOptions options;
    private readonly Stopwatch started;
    private Dispatcher? calls;
    private bool startHidden, starting, pageShown, addAccount;
    private readonly TrayHost tray;
    private readonly SettingsStore settings = new(Path.Combine(InstallFolders.Current().LocalAppData, "ClaudeProfiles", "settings.json"));
    private bool dark;

    public MainForm(HostOptions options, Stopwatch started)
    {
        this.options = options;
        startHidden = options.Tray;
        this.started = started;
        SuspendLayout();
        Text = "SessionJanus";
        // sizes here are for 96 DPI: WinForms scales them to the DPI of the monitor, and again when the window moves
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1100, 720);
        MinimumSize = new Size(720, 480);
        StartPosition = FormStartPosition.CenterScreen;
        // the card lies over the web view; it is not docked, because two docked controls would share the space
        splash.Bounds = new Rectangle(Point.Empty, ClientSize);
        Controls.Add(splash);
        // a click or a key closes the card; before the page has loaded it is remembered (closing then would show an empty window)
        splash.Dismissed += (_, _) => { splashClicked = true; HoldSplash(); };
        holdTimer.Tick += (_, _) => HoldSplash();
        Disposed += (_, _) => holdTimer.Dispose();
        Controls.Add(web);
        ActiveControl = web; // otherwise the form tabs into the page on show, which rings its first button
        ResumeLayout(false);
        ApplyTheme();
        HostTheme.Changed += ThemeWritten;
        Disposed += (_, _) => HostTheme.Changed -= ThemeWritten;
        tray = TrayHost.Attach(this, () => calls);
        Load += (_, _) => FitToScreen();
        Shown += async (_, _) =>
        {
            splash.Refresh(); // paint the card before WebView2 starts to work on this thread
            Console.WriteLine($"host: window shown after {started.ElapsedMilliseconds} ms, {DeviceDpi} DPI, client {ClientSize.Width}x{ClientSize.Height}");
            await StartAsync();
        };
    }

    // the settings are written off the UI thread
    private void ThemeWritten()
    {
        if (IsHandleCreated) BeginInvoke(ApplyTheme);
    }

    /// <summary>The title bar, what shows before the page paints, and the color scheme the page's "system" follows.</summary>
    private void ApplyTheme()
    {
        var choice = HostTheme.Choice(settings);
        dark = HostTheme.IsDark(choice, HostTheme.WindowsDark);
        BackColor = web.DefaultBackgroundColor = dark ? HostTheme.DarkBack : HostTheme.LightBack;
        splash.Dark = dark;
        if (IsHandleCreated) HostTheme.TitleBar(Handle, dark);
        if (web.CoreWebView2 is { } core)
            core.Profile.PreferredColorScheme = choice == "system" ? CoreWebView2PreferredColorScheme.Auto
                : dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
    }

    /// <summary>Adds a Claude account as the tray does, once the page's bridge is there.</summary>
    public void AddAccount()
    {
        if (calls is null) addAccount = true;
        else tray.AddAccount();
    }

    private string? openStorage;

    /// <summary>Shows the Storage page with a filter ("-Open storage", UI-50D), as soon as the page is there to hear it.</summary>
    public void OpenStorage(string filter)
    {
        if (pageShown) calls?.Emit(new OpenStorageEvent(filter));
        else openStorage = filter;
    }

    /// <summary>
    /// With -Tray the first show is refused, so the window stays in the notification area; the page is still loaded, because
    /// the tray menu works through its bridge. Load and Shown come when the window is first opened.
    /// </summary>
    protected override void SetVisibleCore(bool value)
    {
        if (value && startHidden)
        {
            startHidden = false;
            _ = Handle;
            BeginInvoke(async () => await StartAsync());
            value = false;
        }
        base.SetVisibleCore(value);
    }

    /// <summary>At 150 % and more the default size can be larger than the monitor: keep the whole window on it.</summary>
    private void FitToScreen()
    {
        var area = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
        Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.SetWindowAppId(Handle, Program.AppUserModelId);
        HostTheme.TitleBar(Handle, dark);
    }

    /// <summary>
    /// Alt or F10 on its own. The page uses Alt while dragging; the window menu would take the keyboard away from it.
    /// Alt+Space (the key is in LParam) still opens the menu.
    /// </summary>
    public static bool IsBareMenuKey(Message m) =>
        m.Msg == 0x0112 && (m.WParam.ToInt64() & 0xFFF0) == 0xF100 && m.LParam == 0; // WM_SYSCOMMAND, SC_KEYMENU

    protected override void WndProc(ref Message m)
    {
        if (!IsBareMenuKey(m)) base.WndProc(ref m);
        // WM_SETTINGCHANGE: Windows switched between its light and dark app mode
        if (m.Msg == 0x001A && System.Runtime.InteropServices.Marshal.PtrToStringUni(m.LParam) == "ImmersiveColorSet") ApplyTheme();
    }

    private readonly SplashHold hold = new();
    private readonly Stopwatch pageClock = new();
    private readonly System.Windows.Forms.Timer holdTimer = new();
    private BuildCheck check = BuildCheck.Current;
    private bool splashClicked;

    /// <summary>
    /// The page has loaded or the check has answered: close the card by SplashHold's rules, or ask again when it says. The card
    /// takes the keyboard while it is held, without activating or raising the window.
    /// </summary>
    private void HoldSplash()
    {
        if (hold.Closed) return;
        holdTimer.Stop();
        var answer = hold.Decide(pageShown, Visible && WindowState != FormWindowState.Minimized, splashClicked, check,
            pageClock.Elapsed, splash.SincePainted);
        if (answer.Close)
        {
            splash.Visible = false;
            ActiveControl = web;
            if (ContainsFocus) web.Focus();
            return;
        }
        if (pageShown && ActiveControl != splash) ActiveControl = splash;
        if (answer.AskAgainMs is { } ms)
        {
            holdTimer.Interval = Math.Max(1, ms);
            holdTimer.Start();
        }
    }

    private async Task StartAsync()
    {
        if (starting) return;
        starting = true;
        try
        {
            var root = AppPaths.AppRoot();
            // not with the dev server, and a build without a stamp says nothing; it never holds up the window or the page
            if (options.DevUrl is null)
            {
                check = BuildCheck.Running;
                // an error or a fault counts as current
                _ = Task.Run(() => BuildFreshness.IsStale(root, BuildFreshness.StampPath(AppContext.BaseDirectory)))
                    .ContinueWith(stale =>
                    {
                        if (IsDisposed) return;
                        var unbuilt = stale.IsCompletedSuccessfully && stale.Result;
                        BeginInvoke(() =>
                        {
                            check = unbuilt ? BuildCheck.Unbuilt : BuildCheck.Current;
                            if (!hold.Closed && unbuilt) splash.Unbuilt = true;
                            HoldSplash();
                        });
                    });
            }
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(root, ".webview2"),
                new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = options.CdpPort > 0 ? $"--remote-debugging-port={options.CdpPort}" : "" });
            await web.EnsureCoreWebView2Async(env);
            var core = web.CoreWebView2;
            ApplyTheme();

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
            calls = bridge.Calls;
            tray.Watch(Registry.Register(bridge.Calls, new HostContext(started, () => Handle, DialogEndpoints.FolderPicker(this))));
            if (addAccount)
            {
                addAccount = false;
                tray.AddAccount();
            }
            core.Settings.AreDevToolsEnabled = options.DevUrl is not null;
            core.NavigationCompleted += (_, _) =>
            {
                if (pageShown) return; // also after a failed load, so that the browser's error page can be read
                pageShown = true;
                pageClock.Restart();
                HoldSplash();
                if (openStorage is { } filter) calls.Emit(new OpenStorageEvent(filter)); // the page's script has run by now
                openStorage = null;
                Console.WriteLine($"host: page shown after {started.ElapsedMilliseconds} ms");
            };
            core.Navigate(url);
            if (options.DevTools) core.OpenDevToolsWindow();
            Console.WriteLine($"host: webview ready after {started.ElapsedMilliseconds} ms, loading {url}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"host: start failed: {ex}");
            MessageBox.Show(this, ex.Message, Text);
            Application.Exit(); // Close() would only hide the window in the tray
        }
    }
}

/// <summary>Show the Storage page; Filter is '', chat, archive or compact.</summary>
[BridgeEvent("storage.open")] public sealed record OpenStorageEvent(string Filter);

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
