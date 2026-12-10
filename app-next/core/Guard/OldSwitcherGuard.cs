namespace Switcher.Core;

/// <summary>
/// One writer until cutover: the PowerShell app holds this named mutex while it runs (ClaudeSwitcher.ps1), and every write of the new
/// app is refused while it exists.
/// </summary>
public static class OldSwitcherGuard
{
    public const string MutexName = @"Local\ClaudeProfileSwitcher";

    /// <summary>True when the mutex exists. Only opens it: never takes or releases it.</summary>
    public static bool IsRunning(string name = MutexName)
    {
        try
        {
            if (!Mutex.TryOpenExisting(name, out var mutex)) return false;
            mutex.Dispose();
            return true;
        }
        // it exists but may not be opened (an elevated switcher): that is still a running switcher
        catch (UnauthorizedAccessException) { return true; }
    }
}
