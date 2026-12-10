using System.Runtime.InteropServices;
using System.Text;

namespace Switcher.Core;

/// <summary>Two questions only Windows can answer. Both only read.</summary>
public static class ShellQueries
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int str, string assoc, string? extra, StringBuilder result, ref uint length);

    [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr parent);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    /// <summary>
    /// The ProgID Windows will really use for claude:// links. Asked of the shell, not read from UserChoice: Windows ignores a
    /// choice whose hash does not verify.
    /// </summary>
    public static string? LinkHandlerProgId()
    {
        uint length = 260;
        var result = new StringBuilder(260);
        // ASSOCF_IS_PROTOCOL, ASSOCSTR_PROGID
        return AssocQueryString(0x1000, 20, RouterKeys.Scheme, null, result, ref length) == 0 ? result.ToString() : null;
    }

    /// <summary>
    /// Windows are walked front to back, so the first visible, unowned, titled one of these processes was used most recently
    /// (the browser is in front while a sign-in completes). 0 when none.
    /// </summary>
    public static int FrontmostPid(IReadOnlyList<int> processIds)
    {
        const uint Next = 2, Owner = 4;
        if (processIds.Count == 0) return 0;
        var window = GetTopWindow(IntPtr.Zero);
        for (var i = 0; i < 10000 && window != IntPtr.Zero; i++, window = GetWindow(window, Next))
        {
            if (!IsWindowVisible(window) || GetWindow(window, Owner) != IntPtr.Zero || GetWindowTextLength(window) <= 0) continue;
            GetWindowThreadProcessId(window, out var pid);
            if (processIds.Contains((int)pid)) return (int)pid;
        }
        return 0;
    }
}
