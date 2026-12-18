using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Switcher;

/// <summary>
/// The first paint: shown from the moment the window appears until the page has loaded, because WebView2 alone can take
/// seconds. Drawn natively after the apxn launch card (@apxn/splash: 600x300, square corners) in the colours of the UI (light or dark), so it is
/// sharp at every DPI.
/// </summary>
public sealed class SplashCard : Control
{
    private bool dark, unbuilt;
    private Color Win => dark ? HostTheme.DarkBack : HostTheme.LightBack;
    private Color Hair => dark ? Color.FromArgb(0x45, 0x43, 0x3e) : Color.FromArgb(0xdc, 0xd9, 0xd2);
    private Color Ink => dark ? Color.FromArgb(0xec, 0xea, 0xe4) : Color.FromArgb(0x26, 0x26, 0x24);
    private Color Muted => dark ? Color.FromArgb(0xa8, 0xa5, 0x9d) : Color.FromArgb(0x6b, 0x69, 0x63);
    // amber, not an error red: it must read on the light and on the dark card
    private Color Warn => dark ? Color.FromArgb(0xe3, 0xa5, 0x3c) : Color.FromArgb(0xa8, 0x62, 0x00);
    private Color App => dark ? Color.FromArgb(0xcb, 0x7b, 0x5d) : Color.FromArgb(0xa9, 0x57, 0x3a);

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Dark
    {
        get => dark;
        set
        {
            dark = value;
            BackColor = Win;
            Invalidate();
        }
    }

    /// <summary>The sources are newer than the build that runs (UI-59): the card says so under "Starting…".</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Unbuilt
    {
        get => unbuilt;
        set
        {
            unbuilt = value;
            Invalidate();
        }
    }

    private long paintedAt;

    /// <summary>Time since the notice was first painted (UI-59); null while it was not: a notice never drawn was never read.</summary>
    public TimeSpan? SincePainted => paintedAt == 0 ? null : Stopwatch.GetElapsedTime(paintedAt);

    /// <summary>A click or a key that counts: the card is to close (once).</summary>
    public event EventHandler? Dismissed;

    public SplashCard()
    {
        // selectable: while the card is held it takes the keyboard, so a key does not act on the page behind it
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Win;
    }

    /// <summary>Shift, Ctrl, Alt and the Windows key alone do not count: they are held for a shortcut, not pressed to dismiss.</summary>
    public static bool CountsAsKey(Keys keyData) => (keyData & Keys.KeyCode) is not (Keys.None or Keys.ShiftKey or Keys.ControlKey or Keys.Menu
        or Keys.LShiftKey or Keys.RShiftKey or Keys.LControlKey or Keys.RControlKey or Keys.LMenu or Keys.RMenu or Keys.LWin or Keys.RWin);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    // before the key is routed: arrow keys and Tab move the focus, and would never reach OnKeyDown
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!CountsAsKey(keyData)) return base.ProcessCmdKey(ref msg, keyData);
        Dismissed?.Invoke(this, EventArgs.Empty);
        return true; // the key that closes the card goes no further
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
        g.DrawString("Sessions", word, ink, 12, 26);
        g.FillRectangle(app, 22, 184, 9, 9);
        g.DrawString("SESSIONJANUS", name, ink, 36, 181);
        g.DrawString("Starting…", sub, muted, 20, 202);
        if (unbuilt)
        {
            using var warn = new SolidBrush(Warn);
            g.DrawString("Có code mới chưa build. Đang mở bản build cũ.", sub, warn, 20, 222);
            if (paintedAt == 0) paintedAt = Stopwatch.GetTimestamp();
        }
    }
}
