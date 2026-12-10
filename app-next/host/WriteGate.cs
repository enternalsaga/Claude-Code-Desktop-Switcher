using Switcher.Core;

namespace Switcher;

/// <summary>One writer until cutover (D3): no write of this app starts while the old switcher holds its mutex.</summary>
public sealed class WriteGate(Func<bool>? oldSwitcherRunning = null)
{
    private readonly Func<bool> running = oldSwitcherRunning ?? (() => OldSwitcherGuard.IsRunning());

    public bool Blocked => running();

    public void Check()
    {
        if (Blocked) throw new BridgeException(BridgeError.OldSwitcherRunning, "Close the old switcher to make changes.");
    }
}
