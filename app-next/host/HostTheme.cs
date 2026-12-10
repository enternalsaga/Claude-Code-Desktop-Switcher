using System.Runtime.InteropServices;
using Switcher.Core;

namespace Switcher;

/// <summary>
/// The theme of the Windows parts (UI-17): the choice of Settings (system, light, dark), the title bar and the colours a
/// window shows before the page paints. The page itself follows by CSS.
/// </summary>
public static class HostTheme
{
    public static readonly Color DarkBack = Color.FromArgb(0x1f, 0x1e, 0x1c);
    public static readonly Color LightBack = Color.FromArgb(0xfa, 0xf9, 0xf5);

    /// <summary>The choice was written: whatever is on screen applies it again.</summary>
    public static event Action? Changed;

    public static void RaiseChanged() => Changed?.Invoke();

    public static string Choice(SettingsStore settings) =>
        settings.GetString("Theme") is "light" or "dark" ? settings.GetString("Theme")! : "system";

    /// <summary>Anything that is no choice of ours is "system".</summary>
    public static bool IsDark(string? choice, Func<bool> windowsDark) => choice == "dark" || (choice != "light" && windowsDark());

    /// <summary>The app mode of Windows; read only.</summary>
    public static bool WindowsDark() => Microsoft.Win32.Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    public static void TitleBar(nint window, bool dark)
    {
        var on = dark ? 1 : 0;
        // DWMWA_USE_IMMERSIVE_DARK_MODE; a Windows without it keeps its light bar
        _ = DwmSetWindowAttribute(window, 20, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}

/// <summary>The tray menu in the dark colours of the page.</summary>
public static class TrayTheme
{
    private static readonly Color Back = Color.FromArgb(0x26, 0x25, 0x23);
    private static readonly Color Hover = Color.FromArgb(0x31, 0x30, 0x2c);
    private static readonly Color Line = Color.FromArgb(0x45, 0x43, 0x3e);
    private static readonly Color Ink = Color.FromArgb(0xec, 0xea, 0xe4);
    private static readonly Color Muted = Color.FromArgb(0x97, 0x93, 0x8b);

    /// <summary>The menu and every sub menu of it.</summary>
    public static void Apply(ToolStrip menu, bool dark)
    {
        if (dark) menu.Renderer = new DarkRenderer();
        else menu.RenderMode = ToolStripRenderMode.ManagerRenderMode;
        foreach (var item in menu.Items.OfType<ToolStripMenuItem>())
            if (item.HasDropDownItems) Apply(item.DropDown, dark);
    }

    public sealed class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new Colours()) => RoundedEdges = false;

        // the stock selected row is light blue wherever the colour table is not asked
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            using var brush = new SolidBrush(e.Item is { Selected: true, Enabled: true } ? Hover : Back);
            e.Graphics.FillRectangle(brush, new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height));
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Ink : Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Ink;
            base.OnRenderArrow(e);
        }

        // the stock tick is black
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var box = e.ImageRectangle;
            using var pen = new Pen(Ink, Math.Max(1.5f, box.Width / 9f));
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.DrawLines(pen, [new PointF(box.Left + box.Width * .2f, box.Top + box.Height * .52f),
                new PointF(box.Left + box.Width * .42f, box.Top + box.Height * .72f), new PointF(box.Left + box.Width * .8f, box.Top + box.Height * .3f)]);
        }
    }

    private sealed class Colours : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Back;
        public override Color ImageMarginGradientBegin => Back;
        public override Color ImageMarginGradientMiddle => Back;
        public override Color ImageMarginGradientEnd => Back;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Back;
        public override Color CheckBackground => Back;
        public override Color CheckSelectedBackground => Hover;
        public override Color CheckPressedBackground => Hover;
    }
}
