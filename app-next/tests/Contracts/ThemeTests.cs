using System.Drawing;
using System.Windows.Forms;
using Switcher;

namespace Switcher.Tests.Contracts;

/// <summary>The Windows parts of the theme. Windows' own app mode is a made-up value here: it is never read or changed.</summary>
public sealed class ThemeTests
{
    [Theory]
    [InlineData("dark", false, true)]
    [InlineData("light", true, false)]
    [InlineData("system", true, true)]
    [InlineData("system", false, false)]
    [InlineData(null, true, true)]
    [InlineData("neon", false, false)]
    public void OnlySystemFollowsWindows(string? choice, bool windowsDark, bool dark) =>
        Assert.Equal(dark, HostTheme.IsDark(choice, () => windowsDark));

    [Fact]
    public void TheSelectedRowOfTheDarkTrayMenuStaysDark()
    {
        var drawn = Color.Empty;
        var ui = new Thread(() =>
        {
            using var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem("Open Session Manager"));
            TrayTheme.Apply(menu, dark: true);
            menu.Show(new Point(100, 100));
            menu.Items[0].Select();
            Application.DoEvents();
            using var bitmap = new Bitmap(menu.Width, menu.Height);
            menu.DrawToBitmap(bitmap, new Rectangle(Point.Empty, menu.Size));
            drawn = bitmap.GetPixel(menu.Items[0].Bounds.Right - 6, menu.Items[0].Bounds.Top + menu.Items[0].Height / 2);
        });
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        ui.Join();
        Assert.True(drawn.GetBrightness() < 0.3f, $"the selected row is {drawn}");
    }

    [Fact]
    public void TheTrayMenuAndItsSubMenusAreDarkAndLightAgain()
    {
        using var menu = new ContextMenuStrip();
        var parent = new ToolStripMenuItem("Codex");
        parent.DropDownItems.Add(new ToolStripMenuItem("work"));
        menu.Items.Add(parent);
        menu.Items.Add(new ToolStripSeparator());

        TrayTheme.Apply(menu, dark: true);
        Assert.IsType<TrayTheme.DarkRenderer>(menu.Renderer);
        Assert.IsType<TrayTheme.DarkRenderer>(parent.DropDown.Renderer);

        TrayTheme.Apply(menu, dark: false);
        Assert.IsNotType<TrayTheme.DarkRenderer>(menu.Renderer);
        Assert.IsNotType<TrayTheme.DarkRenderer>(parent.DropDown.Renderer);
    }
}
