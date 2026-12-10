using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Switcher;

/// <summary>
/// The first paint: shown from the moment the window appears until the page has loaded, because WebView2 alone can take
/// seconds. Drawn natively after the apxn launch card (@apxn/splash: 600x300, square corners) in the light colours of the UI, so it is
/// sharp at every DPI.
/// </summary>
internal sealed class SplashCard : Control
{
    private static readonly Color Win = Color.FromArgb(0xfa, 0xf9, 0xf5);
    private static readonly Color Hair = Color.FromArgb(0xdc, 0xd9, 0xd2);
    private static readonly Color Ink = Color.FromArgb(0x26, 0x26, 0x24);
    private static readonly Color Muted = Color.FromArgb(0x6b, 0x69, 0x63);
    private static readonly Color App = Color.FromArgb(0xa9, 0x57, 0x3a);

    public SplashCard()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Win;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Win);
        // the card is 600x300 at 96 DPI; like the original it shrinks in a small window and never grows past the DPI scale
        var k = Math.Min(DeviceDpi / 96f, Math.Min(ClientSize.Width / 600f, ClientSize.Height / 300f));
        if (k <= 0) return;
        g.TranslateTransform((ClientSize.Width - 600 * k) / 2, (ClientSize.Height - 300 * k) / 2);
        g.ScaleTransform(k, k);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        using var hair = new Pen(Hair, 1);
        g.DrawRectangle(hair, 0.5f, 0.5f, 599, 299);
        g.DrawLine(hair, 1, 166, 599, 166);

        using var word = new Font("Segoe UI Semibold", 96, GraphicsUnit.Pixel);
        using var name = new Font("Segoe UI Semibold", 12, GraphicsUnit.Pixel);
        using var sub = new Font("Consolas", 12, GraphicsUnit.Pixel);
        using var ink = new SolidBrush(Ink);
        using var muted = new SolidBrush(Muted);
        using var app = new SolidBrush(App);
        g.DrawString("Switcher", word, ink, 12, 26);
        g.FillRectangle(app, 22, 184, 9, 9);
        g.DrawString("CLAUDE SWITCHER", name, ink, 36, 181);
        g.DrawString("Starting…", sub, muted, 20, 202);
    }
}
