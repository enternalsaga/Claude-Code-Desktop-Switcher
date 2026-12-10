using Switcher.Core;

namespace Switcher.Tests.Core;

public class GuardTests
{
    [Fact]
    public void OldSwitcherGuardSeesTheNamedMutex()
    {
        // a name of its own, so a switcher running on this machine does not decide the result
        var name = @"Local\ClaudeSwitcherTest-" + Guid.NewGuid().ToString("N");
        Assert.False(OldSwitcherGuard.IsRunning(name));
        using (new Mutex(false, name)) Assert.True(OldSwitcherGuard.IsRunning(name));
        Assert.False(OldSwitcherGuard.IsRunning(name));
        Assert.Equal(@"Local\ClaudeProfileSwitcher", OldSwitcherGuard.MutexName);
    }
}
