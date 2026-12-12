namespace Switcher.Tests.Core;

/// <summary>
/// Waits for a state a background task is to reach. The limit is only a guard against a hang: on a loaded machine the thread pool
/// can take many seconds to start a task, so a short limit decides nothing but the load. The wait itself holds no thread.
/// </summary>
public static class TestWait
{
    public static readonly TimeSpan Guard = TimeSpan.FromSeconds(60);

    public static async Task Until(Func<bool> done)
    {
        var end = DateTime.UtcNow + Guard;
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, "timed out");
            await Task.Delay(5);
        }
    }
}
