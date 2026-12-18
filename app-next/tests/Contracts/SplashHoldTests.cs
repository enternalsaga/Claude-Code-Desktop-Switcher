namespace Switcher.Tests.Contracts;

/// <summary>When the card closes once the page has loaded (UI-59, spec §4b): no window, no timer.</summary>
public sealed class SplashHoldTests
{
    private static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    private static SplashAnswer Ask(BuildCheck check, bool pageLoaded = true, bool visible = true, bool clicked = false, int since = 0, int? painted = null) =>
        new SplashHold().Decide(pageLoaded, visible, clicked, check, Ms(since), painted is { } p ? Ms(p) : null);

    [Theory]
    [InlineData(BuildCheck.Running)]
    [InlineData(BuildCheck.Current)]
    [InlineData(BuildCheck.Unbuilt)]
    public void A_hidden_or_minimized_window_closes_at_once_whatever_the_check_says(BuildCheck check) =>
        Assert.True(Ask(check, visible: false, painted: 0).Close);

    [Theory]
    [InlineData(BuildCheck.Running)]
    [InlineData(BuildCheck.Current)]
    [InlineData(BuildCheck.Unbuilt)]
    public void A_card_that_was_clicked_earlier_closes_at_once(BuildCheck check) =>
        Assert.True(Ask(check, clicked: true).Close);

    [Fact]
    public void A_click_before_the_page_has_loaded_is_remembered_and_closes_nothing() =>
        Assert.Equal(new SplashAnswer(false), Ask(BuildCheck.Current, pageLoaded: false, clicked: true));

    [Fact]
    public void Current_closes_at_once() => Assert.True(Ask(BuildCheck.Current).Close);

    [Fact]
    public void A_running_check_is_waited_for_at_most_300_ms_after_the_page_loaded()
    {
        Assert.Equal(new SplashAnswer(false, 300), Ask(BuildCheck.Running, since: 0));
        Assert.Equal(new SplashAnswer(false, 1), Ask(BuildCheck.Running, since: 299));
        Assert.True(Ask(BuildCheck.Running, since: 300).Close);
        Assert.True(Ask(BuildCheck.Running, since: 5000).Close);
    }

    [Fact]
    public void Unbuilt_closes_3_s_after_the_notice_was_painted()
    {
        Assert.Equal(new SplashAnswer(false, 3000), Ask(BuildCheck.Unbuilt, painted: 0));
        Assert.Equal(new SplashAnswer(false, 1), Ask(BuildCheck.Unbuilt, painted: 2999));
        Assert.True(Ask(BuildCheck.Unbuilt, painted: 3000).Close);
    }

    [Fact]
    public void Unbuilt_but_not_yet_painted_does_not_start_the_3_s_however_long_the_page_has_been_there()
    {
        var answer = Ask(BuildCheck.Unbuilt, since: 60_000, painted: null);

        Assert.False(answer.Close);
        Assert.NotNull(answer.AskAgainMs);
    }

    // the order of the rows: each one beats the rows below it
    [Fact]
    public void The_rows_apply_in_order()
    {
        // page not loaded beats everything, also a hidden window
        Assert.False(Ask(BuildCheck.Current, pageLoaded: false, visible: false, clicked: true).Close);
        // hidden beats unbuilt, with the notice painted a moment ago
        Assert.True(Ask(BuildCheck.Unbuilt, visible: false, painted: 10).Close);
        // clicked beats a running check and an unbuilt one
        Assert.True(Ask(BuildCheck.Running, clicked: true, since: 0).Close);
        Assert.True(Ask(BuildCheck.Unbuilt, clicked: true, painted: 10).Close);
    }

    [Fact]
    public void A_check_that_ends_as_unbuilt_after_the_card_closed_does_not_bring_it_back()
    {
        var hold = new SplashHold();
        Assert.True(hold.Decide(true, true, false, BuildCheck.Running, Ms(300), null).Close);

        var later = hold.Decide(true, true, false, BuildCheck.Unbuilt, Ms(400), Ms(0));

        Assert.True(later.Close);
        Assert.True(hold.Closed);
    }

    [Fact]
    public void A_card_that_is_still_held_is_not_closed()
    {
        var hold = new SplashHold();
        Assert.False(hold.Decide(true, true, false, BuildCheck.Unbuilt, Ms(10), Ms(10)).Close);
        Assert.False(hold.Closed);
    }
}
