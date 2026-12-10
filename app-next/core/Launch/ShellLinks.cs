using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Switcher.Core;

public sealed record ShellLinkData(
    string Target, string Arguments, string IconLocation, string Description, string WorkingDirectory, int ShowCommand = 1);

/// <summary>.lnk files (IShellLink), and the taskbar identity stored in them.</summary>
public static class ShellLinks
{
    public static void Save(string path, ShellLinkData data)
    {
        var link = (IShellLinkW)new ShellLinkClass();
        try
        {
            link.SetPath(data.Target);
            link.SetArguments(data.Arguments);
            link.SetDescription(data.Description);
            link.SetWorkingDirectory(data.WorkingDirectory);
            link.SetShowCmd(data.ShowCommand);
            var comma = data.IconLocation.LastIndexOf(',');
            link.SetIconLocation(data.IconLocation[..comma], int.Parse(data.IconLocation[(comma + 1)..], System.Globalization.CultureInfo.InvariantCulture));
            ((IPersistFile)link).Save(path, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    /// <summary>Points an existing shortcut elsewhere; everything else in it stays.</summary>
    public static void Retarget(string path, string target, string arguments, int showCommand = 1) => With(path, 2 /* STGM_READWRITE */, link =>
    {
        link.SetPath(target);
        link.SetArguments(arguments);
        link.SetShowCmd(showCommand);
        ((IPersistFile)link).Save(path, true);
        return true;
    });

    public static ShellLinkData Read(string path) => With(path, 0, link =>
    {
        var text = new StringBuilder(2048);
        link.GetPath(text, text.Capacity, 0, 4); // SLGP_RAWPATH
        var target = text.ToString();
        link.GetArguments(text.Clear(), text.Capacity);
        var arguments = text.ToString();
        link.GetIconLocation(text.Clear(), text.Capacity, out var index);
        var icon = $"{text},{index}";
        link.GetDescription(text.Clear(), text.Capacity);
        var description = text.ToString();
        link.GetWorkingDirectory(text.Clear(), text.Capacity);
        link.GetShowCmd(out var show);
        return new ShellLinkData(target, arguments, icon, description, text.ToString(), show);
    });

    /// <summary>So a pinned copy of the shortcut shares a button with its window.</summary>
    public static void SetIdentity(string path, string id) => With(path, 2 /* STGM_READWRITE */, link =>
    {
        var store = (IPropertyStore)link;
        AppUserModel.Set(store, AppUserModel.Id, id);
        Marshal.ThrowExceptionForHR(store.Commit());
        ((IPersistFile)link).Save(path, true);
        return true;
    });

    public static string? GetIdentity(string path) => With(path, 0, link => AppUserModel.Get((IPropertyStore)link, AppUserModel.Id));

    private static T With<T>(string path, int mode, Func<IShellLinkW, T> use)
    {
        var link = (IShellLinkW)new ShellLinkClass();
        try
        {
            ((IPersistFile)link).Load(path, mode);
            return use(link);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkClass { }

    // the order is the interface's
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, nint findData, uint flags);
        void GetIDList(out nint list);
        void SetIDList(nint list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
