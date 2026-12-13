using Switcher.Core;

namespace Switcher;

public enum TrayCommand { None, Launch, Open, Exit, AddAccount, StartWithWindows, SignIns, HarnessLaunch, HarnessAddAccount, HarnessShortcut }

/// <summary>One row of the tray menu. A null <see cref="Text"/> is a separator.</summary>
public sealed record TrayItem(string? Text, TrayCommand Command = TrayCommand.None, ProfileListItem? Profile = null,
    bool Checked = false)
{
    /// <summary>Whose row it is: "codex" or "agy", with the profile of it where the row has one.</summary>
    public string? Harness { get; init; }
    public HarnessProfile? Account { get; init; }
    public bool Enabled { get; init; } = true;
    public IReadOnlyList<TrayItem>? Children { get; init; }
}

/// <summary>An installed harness other than Claude; a null list is one that could not be read.</summary>
public sealed record TrayHarness(string Id, string Label, IReadOnlyList<HarnessProfile>? Profiles);

/// <summary>The rows of the tray menu, in the order of the old switcher's.</summary>
public static class TrayMenu
{
    public static List<TrayItem> Items(IEnumerable<ProfileListItem> profiles, bool startWithWindows, bool signInRouting,
        IEnumerable<TrayHarness>? harnesses = null) =>
    [
        .. profiles.Select(p => new TrayItem(p.Name, TrayCommand.Launch, p)),
        new(null),
        new("Add account...", TrayCommand.AddAccount),
        new("Chats and Drive...", TrayCommand.Open),
        .. (harnesses ?? []).Select(Submenu),
        new("Open SessionJanus", TrayCommand.Open),
        new("Start with Windows", TrayCommand.StartWithWindows, Checked: startWithWindows),
        new("Send sign-ins to the right account", TrayCommand.SignIns, Checked: signInRouting),
        new(null),
        new("Exit", TrayCommand.Exit),
    ];

    // as Add-HarnessTrayItems: Codex, and the Antigravity app where it is installed, can add an account or a shortcut
    private static TrayItem Submenu(TrayHarness h)
    {
        if (h.Profiles is not { } accounts) return new($"{h.Label} (error)") { Enabled = false };
        TrayItem Row(HarnessProfile a, TrayCommand command) => new(a.Name, command) { Harness = h.Id, Account = a };
        var rows = accounts.Where(a => a.Can?.Launch != false).Select(a => Row(a, TrayCommand.HarnessLaunch)).ToList();
        var shortcuts = h.Id == "codex" ? accounts : accounts.Where(a => a.Can?.Shortcuts == true).ToList();
        if (h.Id == "codex" || shortcuts.Count > 0)
        {
            rows.Add(new(null));
            rows.Add(new($"Add {h.Label} account...", TrayCommand.HarnessAddAccount) { Harness = h.Id });
            rows.Add(new("Add shortcut") { Children = shortcuts.Select(a => Row(a, TrayCommand.HarnessShortcut)).ToList() });
        }
        return new(h.Label) { Children = rows };
    }

    /// <summary>The control rows of <see cref="Items"/>. <paramref name="icon"/> may give null.</summary>
    public static void Fill(ToolStripItemCollection menu, IEnumerable<TrayItem> items, Func<ProfileListItem, Image?> icon,
        Action<TrayItem> run)
    {
        menu.Clear();
        foreach (var item in items)
        {
            if (item.Text is null)
            {
                menu.Add(new ToolStripSeparator());
                continue;
            }
            var row = new ToolStripMenuItem(item.Text.Replace("&", "&&")) { Checked = item.Checked, Enabled = item.Enabled };
            if (item.Children is { } children) Fill(row.DropDownItems, children, icon, run);
            if (item.Profile is { } profile)
            {
                row.Image = icon(profile);
                // next to an icon a check mark is barely visible, so open accounts are spelled out
                if (profile.Pid is not null) Open(row);
            }
            if (item is { Command: TrayCommand.HarnessLaunch, Account.Running: true }) Open(row);
            if (item.Command != TrayCommand.None) row.Click += (_, _) => run(item);
            menu.Add(row);
        }
    }

    private static void Open(ToolStripMenuItem row)
    {
        row.Font = new Font(row.Font, FontStyle.Bold);
        row.ShortcutKeyDisplayString = "open";
    }
}
