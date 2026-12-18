using System.Drawing.Imaging;
using Switcher;

namespace Switcher.Tests.Contracts;

/// <summary>UI-59: the card says when the code is not built. It is drawn to a bitmap; no window opens.</summary>
public sealed class SplashCardTests
{
    private static Bitmap Draw(bool dark, bool unbuilt)
    {
        using var card = new SplashCard { Size = new Size(600, 300), Dark = dark, Unbuilt = unbuilt };
        var bitmap = new Bitmap(600, 300);
        card.DrawToBitmap(bitmap, new Rectangle(0, 0, 600, 300));
        // for the reviewer: SPLASH_PNG_DIR names a folder to write the cards into
        if (Environment.GetEnvironmentVariable("SPLASH_PNG_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            bitmap.Save(Path.Combine(dir, $"splash-{(dark ? "dark" : "light")}-{(unbuilt ? "unbuilt" : "built")}.png"), ImageFormat.Png);
        }
        return bitmap;
    }

    // pixels of the amber the notice is drawn in (not the muted grey of "Starting…", not the terracotta of the name)
    private static int Amber(Bitmap card, Rectangle area)
    {
        var n = 0;
        for (var y = area.Top; y < area.Bottom; y++)
            for (var x = area.Left; x < area.Right; x++)
            {
                var c = card.GetPixel(x, y);
                if (c.R > 150 && c.G > 90 && c.G < c.R - 25 && c.B < c.G - 40) n++;
            }
        return n;
    }

    [Fact]
    public void The_paint_time_of_the_notice_is_noted_once_and_only_when_it_was_drawn()
    {
        using var card = new SplashCard { Size = new Size(600, 300), Unbuilt = true };
        using var plain = new SplashCard { Size = new Size(600, 300) };
        using var bitmap = new Bitmap(600, 300);

        Assert.Null(card.SincePainted);
        plain.DrawToBitmap(bitmap, new Rectangle(0, 0, 600, 300));
        Assert.Null(plain.SincePainted);

        card.DrawToBitmap(bitmap, new Rectangle(0, 0, 600, 300));
        var first = card.SincePainted;
        Thread.Sleep(30);
        card.DrawToBitmap(bitmap, new Rectangle(0, 0, 600, 300));

        Assert.NotNull(first);
        Assert.True(card.SincePainted > first, "A second paint moved the time the notice was first painted.");
    }

    [Theory]
    [InlineData(Keys.Tab, true)]
    [InlineData(Keys.Left, true)]
    [InlineData(Keys.Down, true)]
    [InlineData(Keys.Enter, true)]
    [InlineData(Keys.Delete, true)]
    [InlineData(Keys.A | Keys.Control, true)]
    [InlineData(Keys.F4 | Keys.Alt, true)]
    [InlineData(Keys.ShiftKey | Keys.Shift, false)]
    [InlineData(Keys.ControlKey | Keys.Control, false)]
    [InlineData(Keys.Menu | Keys.Alt, false)]
    [InlineData(Keys.LWin, false)]
    [InlineData(Keys.RWin, false)]
    [InlineData(Keys.None, false)]
    public void A_key_counts_unless_it_is_a_bare_modifier(Keys key, bool counts) => Assert.Equal(counts, SplashCard.CountsAsKey(key));

    [Fact]
    public void A_click_and_a_key_raise_the_one_event_and_a_bare_modifier_does_not()
    {
        using var card = new SplashCard { Size = new Size(600, 300) };
        var raised = 0;
        card.Dismissed += (_, _) => raised++;
        // the protected handlers are called directly: no window, no real input
        bool Key(Keys key) => (bool)typeof(SplashCard).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(card, [new Message(), key])!;

        Assert.False(Key(Keys.ShiftKey | Keys.Shift));
        Assert.Equal(0, raised);
        Assert.True(Key(Keys.Tab)); // handled: the key goes no further
        Assert.Equal(1, raised);
        typeof(SplashCard).GetMethod("OnMouseDown", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(card, [new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0)]);
        Assert.Equal(2, raised);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_notice_shows_only_when_the_code_is_unbuilt(bool dark)
    {
        using var built = Draw(dark, unbuilt: false);
        using var unbuiltCard = Draw(dark, unbuilt: true);
        var line = new Rectangle(10, 218, 580, 30);

        Assert.Equal(0, Amber(built, line));
        Assert.True(Amber(unbuiltCard, line) > 40, "The notice is not drawn.");
        // inside the card, and the rest of the card is as before
        Assert.Equal(0, Amber(unbuiltCard, new Rectangle(0, 0, 600, 218)));
        Assert.Equal(0, Amber(unbuiltCard, new Rectangle(0, 250, 600, 50)));
        Assert.Equal(0, Amber(unbuiltCard, new Rectangle(580, 218, 20, 30)));
    }
}
