using Switcher.Core;

namespace Switcher.Tests.Contracts;

public class WriteGateTests
{
    [Fact]
    public void BlocksExactlyWhileTheOldSwitchersMutexExists()
    {
        // a name of its own, so a switcher running on this machine does not decide the result
        var name = @"Local\ClaudeSwitcherTest-" + Guid.NewGuid().ToString("N");
        var gate = new WriteGate(() => OldSwitcherGuard.IsRunning(name));

        gate.Check();
        using (new Mutex(false, name))
        {
            Assert.True(gate.Blocked);
            var refused = Assert.Throws<BridgeException>(gate.Check);
            Assert.Equal("old-switcher-running", refused.Code);
        }
        Assert.False(gate.Blocked);
    }
}
