using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher;

/// <summary>
/// The tray icon of the window: its menu, close-to-tray and Exit. Whatever writes or launches goes through the bridge
/// dispatcher, so the write gate decides it exactly as it does for the page. Asking Windows for the open accounts, finding
/// Claude and reading its icon happen off the UI thread: the menu is filled from what the last pass found.
/// </summary>
public sealed class TrayHost : IDisposable
{
    private readonly Form form;
    private readonly Func<Dispatcher?> calls;
    private readonly NotifyIcon notify;
    private readonly TrayActions actions;
    private readonly SettingsStore settings;
    private readonly ProfileIcons? icons;
    private readonly Dictionary<string, Image?> images = new(); // only the one running pass touches it
    private readonly int uiThread = Environment.CurrentManagedThreadId;
    private volatile Menu menu = new([], false, false, new Dictionary<string, Image?>(), []);
    private int reading;
    private long readAt;
    private bool logged;
    private bool exiting;
    private bool hinted;
    private RunQueue? queue;
    private readonly HashSet<string> told = [];

    private TrayHost(Form form, Func<Dispatcher?> calls)
    {
        this.form = form;
        this.calls = calls;
        var folders = InstallFolders.Current();
        var root = Path.Combine(folders.LocalAppData, "ClaudeProfiles");
        settings = new SettingsStore(Path.Combine(root, "settings.json"));
        var detection = new InstallDetection(new WindowsClaudeSystem(), folders);
        icons = new ProfileIcons(Path.Combine(root, ".switcher", "icons"), () => detection.Resolve(settings, allowCache: true)?.Exe ?? "", Colour);

        actions = new TrayActions(Send,
            text => MessageBox.Show(text, "SessionJanus", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes,
            (text, warn) => notify!.ShowBalloonTip(5000, "SessionJanus", text, warn ? ToolTipIcon.Warning : ToolTipIcon.Info),
            AskName);
        // the stock icon until Claude's own is read: that would delay the window
        notify = new NotifyIcon { Icon = SystemIcons.Application, Text = "SessionJanus", ContextMenuStrip = new ContextMenuStrip(), Visible = true };
        notify.ContextMenuStrip.Opening += (_, e) =>
        {
            Fill();
            e.Cancel = false; // an empty strip starts out cancelled
        };
        notify.ContextMenuStrip.Closed += (_, _) => Refresh();
        // both come before Opening, so the menu is usually current by the time it shows
        notify.MouseMove += (_, _) => Refresh();
        notify.MouseDown += (_, _) => Refresh();
        notify.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Show(); };
        form.Shown += (_, _) => Refresh(withAppIcon: true);
        form.FormClosing += OnClosing;
        form.Disposed += (_, _) => Dispose();
    }

    public static TrayHost Attach(Form form, Func<Dispatcher?> calls) => new(form, calls);

    /// <summary>UI-43: tells what a waiting action came to, and asks before leaving drops the ones still waiting.</summary>
    public void Watch(RunQueue watched)
    {
        queue = watched;
        Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
        watched.Changed += () =>
        {
            var ended = watched.Items.Where(i => i.State is "done" or "failed").ToList();
            lock (told) ended = ended.Where(i => told.Add(i.Id)).ToList();
            if (ended.Count == 0) return;
            try
            {
                form.BeginInvoke(() =>
                {
                    foreach (var item in ended)
                        notify.ShowBalloonTip(5000, "SessionJanus", $"{item.Title}: {item.Text}",
                            item.State == "done" ? ToolTipIcon.Info : ToolTipIcon.Warning);
                });
            }
            catch (InvalidOperationException) { } // the window closed meanwhile
        };
    }

    // UI-44: the queue is kept in a file, so leaving only says that the next start asks about what waits
    private bool StayForQueue()
    {
        if (queue is null || queue.Waiting + queue.Pending.Count is not (> 0 and var n)) return false;
        var what = n == 1 ? "1 action waiting for a profile to close is kept" : $"{n} actions waiting for profiles to close are kept";
        return MessageBox.Show(form, what + " and will be offered again the next time SessionJanus starts. Nothing runs while it is closed. Exit?",
            "SessionJanus", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes;
    }

    // Windows is ending the session: the apps it closes must not set the queue off. The file keeps what waits.
    private void OnSessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e) => queue?.Pause();

    /// <summary>Brings the window back from the tray or the taskbar.</summary>
    public static void Show(Form form)
    {
        form.Show();
        if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
        SetForegroundWindow(form.Handle);
        form.Activate();
    }

    private void Show() => Show(form);

    /// <summary>The "Add account" row of the menu.</summary>
    public async void AddAccount() => await actions.AddAccountAsync();

    public void Dispose()
    {
        Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
        notify.Visible = false;
        notify.Dispose();
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        // Windows shutting down is not asked about
        if (e.CloseReason != CloseReason.UserClosing)
        {
            if (e.CloseReason == CloseReason.WindowsShutDown) queue?.Pause();
            return;
        }
        if (exiting || !Switched("KeepInTray", whenMissing: true))
        {
            if (!StayForQueue()) return;
            exiting = false;
            e.Cancel = true;
            return;
        }
        e.Cancel = true;
        form.Hide();
        // once a run: remembering it in the settings would be a write
        if (hinted || Switched("TrayHintShown", whenMissing: false)) return;
        hinted = true;
        notify.ShowBalloonTip(4000, "Still here", "SessionJanus is in the notification area. Right-click it to switch accounts or exit.", ToolTipIcon.Info);
    }

    private bool Switched(string name, bool whenMissing) =>
        settings.Get(name) is JsonValue v && v.TryGetValue<bool>(out var on) ? on : whenMissing;

    private sealed record Menu(IReadOnlyList<ProfileListItem> Profiles, bool StartWithWindows, bool SignInRouting,
        IReadOnlyDictionary<string, Image?> Pictures, IReadOnlyList<TrayHarness> Harnesses);

    private void Fill()
    {
        var now = menu;
        TrayMenu.Fill(notify.ContextMenuStrip!.Items, TrayMenu.Items(now.Profiles, now.StartWithWindows, now.SignInRouting, now.Harnesses),
            p => now.Pictures.GetValueOrDefault(p.Id), Run);
        TrayTheme.Apply(notify.ContextMenuStrip, HostTheme.IsDark(HostTheme.Choice(settings), HostTheme.WindowsDark));
    }

    // one pass at a time, and a moving mouse asks many times a second
    private void Refresh(bool withAppIcon = false)
    {
        if (!withAppIcon && Environment.TickCount64 - Interlocked.Read(ref readAt) < 2000) return;
        if (Interlocked.CompareExchange(ref reading, 1, 0) != 0) return;
        Task.Run(() =>
        {
            try
            {
                Debug.Assert(Environment.CurrentManagedThreadId != uiThread, "the tray read runs off the UI thread");
                if (withAppIcon) SetIcon(AppIcon());
                Read();
            }
            catch (Exception ex) { Console.WriteLine($"host: tray: no profiles: {ex.Message}"); }
            finally
            {
                Interlocked.Exchange(ref readAt, Environment.TickCount64);
                Interlocked.Exchange(ref reading, 0);
            }
        });
    }

    private void Read()
    {
        var list = ProfilesList.Local();
        var state = SettingsView.Switches(settings);
        // the first time, the names go up before Windows is asked which are open
        if (menu.Profiles.Count == 0) menu = new(list.Get(skipStatus: true), state.StartWithWindows, state.SignInRouting, menu.Pictures, menu.Harnesses);
        var profiles = list.Get();
        var pictures = profiles.ToDictionary(p => p.Id, Picture);
        menu = new(profiles, state.StartWithWindows, state.SignInRouting, pictures, menu.Harnesses);
        // after the Claude rows are up, so a slow harness does not hold them back
        if (actions.ReadHarnessesAsync().GetAwaiter().GetResult() is { } harnesses) menu = menu with { Harnesses = harnesses };
        if (logged) return;
        logged = true;
        Console.WriteLine($"host: tray menu read on thread {Environment.CurrentManagedThreadId} (UI thread {uiThread})");
    }

    private void SetIcon(Icon icon)
    {
        try
        {
            form.BeginInvoke(() =>
            {
                form.Icon = icon;
                notify.Icon = icon;
            });
        }
        catch (InvalidOperationException) { } // the window closed meanwhile
    }

    private async void Run(TrayItem item)
    {
        if (item.Command == TrayCommand.Open) Show();
        else if (item.Command == TrayCommand.Exit)
        {
            exiting = true;
            form.Close();
        }
        else if (item.Command == TrayCommand.Launch) await Launch(item.Profile!);
        else
        {
            if (item.Command == TrayCommand.AddAccount) await actions.AddAccountAsync();
            else if (item.Command == TrayCommand.HarnessLaunch) await actions.LaunchHarnessAsync(item.Harness!, item.Account!);
            else if (item.Command == TrayCommand.HarnessAddAccount) await actions.AddHarnessAccountAsync(item.Harness!);
            else if (item.Command == TrayCommand.HarnessShortcut) await actions.HarnessShortcutAsync(item.Harness!, item.Account!);
            else if (item.Command == TrayCommand.StartWithWindows) await actions.StartWithWindowsAsync(!item.Checked);
            else if (item.Command == TrayCommand.SignIns) await actions.SignInsAsync(!item.Checked);
            // what was just changed shows the next time the menu opens
            Interlocked.Exchange(ref readAt, 0);
            Refresh();
        }
    }

    private static string? AskName(string question)
    {
        using var dialog = new Form
        {
            Text = "Add account", ClientSize = new Size(360, 112), FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen, MinimizeBox = false, MaximizeBox = false, TopMost = true,
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
        };
        var name = new TextBox { Left = 12, Top = 36, Width = 336, MaxLength = 40 };
        var ok = new Button { Text = "Next", Left = 192, Top = 74, Width = 75, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 273, Top = 74, Width = 75, DialogResult = DialogResult.Cancel };
        dialog.Controls.AddRange([new Label { Text = question, Left = 12, Top = 12, AutoSize = true }, name, ok, cancel]);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        return dialog.ShowDialog() == DialogResult.OK ? name.Text : null;
    }

    private async Task<string?> Send(string method, object parameters) => calls() is { } dispatcher
        ? await dispatcher.DispatchAsync(JsonSerializer.Serialize(new { id = 0, method, @params = parameters }))
        : null;

    private async Task Launch(ProfileListItem profile)
    {
        var reply = await Send("profile.launch", new { profileId = profile.Id });
        if (Failure(reply) is { } message) notify.ShowBalloonTip(5000, profile.Name, message, ToolTipIcon.Warning);
    }

    /// <summary>The message of a refused or failed answer of the dispatcher, or null.</summary>
    public static string? Failure(string? reply)
    {
        if (reply is null) return null;
        var node = JsonNode.Parse(reply)!;
        return node["ok"]!.GetValue<bool>() ? null : node["error"]!["message"]!.GetValue<string>();
    }

    // an assigned colour only: assigning one writes the settings
    private Color Colour(string id) =>
        settings.Get("Colors") is JsonObject assigned && assigned.Any(p => p.Key.Equals(id, StringComparison.OrdinalIgnoreCase))
            ? TaskbarIdentity.BadgeColor(settings, id, [])
            : Color.Gray;

    private Image? Picture(ProfileListItem profile)
    {
        var key = $"{profile.Id}|{profile.Name}";
        if (images.TryGetValue(key, out var known)) return known;
        try
        {
            using var icon = Icon.FromHandle(icons!.Handle(profile));
            using var large = icon.ToBitmap();
            return images[key] = new Bitmap(large, SystemInformation.SmallIconSize);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return images[key] = null;
        }
    }

    // The app's own icon: the one apxn Companion hands over (APXN_APP_ICON), else app.ico beside the exe;
    // Claude's icon with no badge when neither loads; the stock one while Claude is not installed
    private Icon AppIcon()
    {
        var own = AppIdentity.IconFile(Environment.GetEnvironmentVariable("APXN_APP_ICON"))
            ?? AppIdentity.IconFile(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        if (own is not null)
        {
            try
            {
                return own.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                    ? Icon.FromHandle(new Bitmap(own).GetHicon())
                    : new Icon(own);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException)
            {
                Console.WriteLine($"host: tray: app icon {own} did not load: {ex.Message}");
            }
        }

        try { return Icon.FromHandle(icons!.Handle(new ProfileListItem("session-manager", "", "", true, null, null))); }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            Console.WriteLine($"host: tray: no Claude icon: {ex.Message}");
            return SystemIcons.Application;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
}
