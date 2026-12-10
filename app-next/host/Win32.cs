using System.Runtime.InteropServices;

namespace Switcher;

/// <summary>AppUserModelID of the process and of the window. Neither writes the registry or a shortcut.</summary>
public static class Win32
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SetCurrentProcessExplicitAppUserModelID(string appId);

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetPropertyStoreForWindow(IntPtr hwnd, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    [DllImport("ole32.dll", PreserveSig = false)]
    private static extern void PropVariantClear(ref PropVariant value);

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(in PropertyKey key, out PropVariant value);
        void SetValue(in PropertyKey key, in PropVariant value);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        public ushort R1, R2, R3;
        public IntPtr Pointer;
        public IntPtr Extra;
    }

    private const ushort VtLpwstr = 31;
    private static readonly PropertyKey AppIdKey = new() { FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), PropertyId = 5 };

    public static void SetProcessAppId(string appId) => SetCurrentProcessExplicitAppUserModelID(appId);

    public static void SetWindowAppId(IntPtr window, string appId)
    {
        var store = Store(window);
        var value = new PropVariant { Type = VtLpwstr, Pointer = Marshal.StringToCoTaskMemUni(appId) };
        try
        {
            store.SetValue(AppIdKey, value);
            store.Commit();
        }
        finally
        {
            PropVariantClear(ref value);
            Marshal.ReleaseComObject(store);
        }
    }

    public static string? GetWindowAppId(IntPtr window)
    {
        var store = Store(window);
        try
        {
            store.GetValue(AppIdKey, out var value);
            try { return value.Type == VtLpwstr ? Marshal.PtrToStringUni(value.Pointer) : null; }
            finally { PropVariantClear(ref value); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    private static IPropertyStore Store(IntPtr window)
    {
        SHGetPropertyStoreForWindow(window, typeof(IPropertyStore).GUID, out var store);
        return store;
    }
}
