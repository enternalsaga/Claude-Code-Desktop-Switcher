namespace Switcher;

/// <summary>What the check for unbuilt code says (UI-59).</summary>
public enum BuildCheck
{
    /// <summary>Not answered yet.</summary>
    Running,
    /// <summary>Built code is current; also when the check failed or did not run.</summary>
    Current,
    /// <summary>The sources are newer than the build that runs.</summary>
    Unbuilt,
}

/// <summary>Close the card now, or ask again after <see cref="AskAgainMs"/> (null: when something changes).</summary>
public readonly record struct SplashAnswer(bool Close, int? AskAgainMs = null);

/// <summary>
/// When the card closes once the page has loaded (spec §4b). Pure: no timer and no window, so it is tested without showing
/// anything; MainForm asks again after the time it names. Once it has said close, it always says close: a check that ends
/// later does not bring the card back.
/// </summary>
public sealed class SplashHold
{
    public const int CheckWaitMs = 300;
    public const int NoticeMs = 3000;
    private const int PaintPollMs = 50;

    public bool Closed { get; private set; }

    /// <param name="sincePageLoaded">Time since the page loaded.</param>
    /// <param name="sincePainted">Time since the notice was first painted; null while it was not.</param>
    public SplashAnswer Decide(bool pageLoaded, bool windowVisible, bool clicked, BuildCheck check, TimeSpan sincePageLoaded, TimeSpan? sincePainted)
    {
        if (Closed) return new SplashAnswer(true);
        var answer = Rule(pageLoaded, windowVisible, clicked, check, sincePageLoaded, sincePainted);
        Closed = answer.Close;
        return answer;
    }

    private static SplashAnswer Rule(bool pageLoaded, bool windowVisible, bool clicked, BuildCheck check, TimeSpan sincePageLoaded, TimeSpan? sincePainted)
    {
        // an empty window must not show: nothing closes the card before the page is there
        if (!pageLoaded) return new SplashAnswer(false);
        if (!windowVisible) return new SplashAnswer(true);
        if (clicked) return new SplashAnswer(true);
        switch (check)
        {
            case BuildCheck.Running:
                return Remaining(CheckWaitMs, sincePageLoaded);
            case BuildCheck.Unbuilt:
                // the 3 s count from the paint: a notice that was never drawn was never read
                return sincePainted is { } painted ? Remaining(NoticeMs, painted) : new SplashAnswer(false, PaintPollMs);
            default:
                return new SplashAnswer(true);
        }
    }

    private static SplashAnswer Remaining(int limitMs, TimeSpan elapsed)
    {
        var left = limitMs - (int)Math.Floor(elapsed.TotalMilliseconds);
        return left <= 0 ? new SplashAnswer(true) : new SplashAnswer(false, left);
    }
}
