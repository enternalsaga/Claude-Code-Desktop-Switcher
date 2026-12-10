using System.Runtime.InteropServices;
using System.Text;

namespace Switcher.Core;

/// <summary>The windows of another process, as far as their taskbar button goes. Tests replace it.</summary>
public interface ITaskbarWindows
{
    /// <summary>
    /// The top-level Electron windows of the process that can have a button. Hidden ones are included on request: that is the
    /// moment to set an identity.
    /// </summary>
    IReadOnlyList<nint> ForProcess(int pid, bool includeHidden);

    bool IsVisible(nint window);
    string? GetIdentity(nint window);
    void SetIdentity(nint window, string id, string relaunchCommand, string displayName, string iconResource);
    nint GetIcon(nint window);
    void SetIcon(nint window, nint icon);

    /// <summary>Only for a visible window: adding a hidden one would leave a phantom button.</summary>
    void RebuildButton(nint window);
}

public sealed class WindowsTaskbarWindows(string windowClass = "Chrome_WidgetWin_1") : ITaskbarWindows
{
    private const uint WmSetIcon = 0x0080, WmGetIcon = 0x007F, GwOwner = 4;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x80;

    public IReadOnlyList<nint> ForProcess(int pid, bool includeHidden)
    {
        var found = new List<nint>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner != (uint)pid || (!includeHidden && !IsWindowVisible(window))) return true;
            if (GetWindow(window, GwOwner) != 0 || (ExStyle(window) & WsExToolWindow) != 0) return true;
            var name = new StringBuilder(256);
            _ = GetClassName(window, name, name.Capacity);
            if (name.ToString() == windowClass) found.Add(window);
            return true;
        }, 0);
        return found;
    }

    public bool IsVisible(nint window) => IsWindowVisible(window);

    public string? GetIdentity(nint window)
    {
        var store = AppUserModel.ForWindow(window);
        try { return AppUserModel.Get(store, AppUserModel.Id); }
        finally { Marshal.ReleaseComObject(store); }
    }

    public void SetIdentity(nint window, string id, string relaunchCommand, string displayName, string iconResource)
    {
        var store = AppUserModel.ForWindow(window);
        try
        {
            AppUserModel.Set(store, AppUserModel.Id, id);
            AppUserModel.Set(store, AppUserModel.RelaunchCommand, relaunchCommand);
            AppUserModel.Set(store, AppUserModel.RelaunchName, displayName);
            AppUserModel.Set(store, AppUserModel.RelaunchIcon, iconResource);
            Marshal.ThrowExceptionForHR(store.Commit());
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    public nint GetIcon(nint window) => SendMessage(window, WmGetIcon, 1, 0);

    public void SetIcon(nint window, nint icon)
    {
        SendMessage(window, WmSetIcon, 0, icon);
        SendMessage(window, WmSetIcon, 1, icon);
    }

    public void RebuildButton(nint window)
    {
        var taskbar = (ITaskbarList)new TaskbarList();
        try
        {
            taskbar.HrInit();
            taskbar.DeleteTab(window);
            taskbar.AddTab(window);
        }
        finally { Marshal.ReleaseComObject(taskbar); }
    }

    private static long ExStyle(nint window) =>
        nint.Size == 8 ? GetWindowLongPtr(window, GwlExStyle) : GetWindowLong(window, GwlExStyle);

    private delegate bool EnumWindowsProc(nint window, nint parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(nint window);
        void DeleteTab(nint window);
        void ActivateTab(nint window);
        void SetActiveAlt(nint window);
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    private class TaskbarList { }
}
