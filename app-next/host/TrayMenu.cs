using Switcher.Core;

namespace Switcher;

public enum TrayCommand { None, Launch, Open, Exit }

/// <summary>One row of the tray menu. A null <see cref="Text"/> is a separator.</summary>
public sealed record TrayItem(string? Text, TrayCommand Command = TrayCommand.None, ProfileListItem? Profile = null,
    bool Enabled = true, bool Checked = false);

/// <summary>The rows of the tray menu, in the order of the old switcher's. Rows that would write are shown disabled.</summary>
public static class TrayMenu
{
    public const string Later = "Available in a later version";

    public static List<TrayItem> Items(IEnumerable<ProfileListItem> profiles, bool startWithWindows, bool signInRouting) =>
    [
        .. profiles.Select(p => new TrayItem(p.Name, TrayCommand.Launch, p)),
        new(null),
        new("Add account...", Enabled: false),
        new("Chats and Drive...", TrayCommand.Open),
        new("Open Session Manager", TrayCommand.Open),
        new("Start with Windows", Enabled: false, Checked: startWithWindows),
        new("Send sign-ins to the right account", Enabled: false, Checked: signInRouting),
        new(null),
        new("Exit", TrayCommand.Exit),
    ];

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
            var row = new ToolStripMenuItem(item.Text.Replace("&", "&&")) { Enabled = item.Enabled, Checked = item.Checked };
            if (!item.Enabled) row.ToolTipText = Later;
            if (item.Profile is { } profile)
            {
                row.Image = icon(profile);
                // next to an icon a check mark is barely visible, so open accounts are spelled out
                if (profile.Pid is not null)
                {
                    row.Font = new Font(row.Font, FontStyle.Bold);
                    row.ShortcutKeyDisplayString = "open";
                }
            }
            if (item.Command != TrayCommand.None) row.Click += (_, _) => run(item);
            menu.Add(row);
        }
    }
}
