using System.Runtime.InteropServices;

namespace Switcher.Core;

/// <summary>The shell property store of a window or a shortcut, and its System.AppUserModel strings.</summary>
internal static class AppUserModel
{
    public const uint RelaunchCommand = 2, RelaunchIcon = 3, RelaunchName = 4, Id = 5;

    private const short VtLpwstr = 31;
    private static readonly Guid Format = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

    public static IPropertyStore ForWindow(nint window)
    {
        var iid = typeof(IPropertyStore).GUID;
        SHGetPropertyStoreForWindow(window, ref iid, out var store);
        return store;
    }

    // A PROPVARIANT built by hand, because InitPropVariantFromString is an inline SDK helper: vt at 0, the pointer at 8
    public static void Set(IPropertyStore store, uint property, string value)
    {
        var key = new PropertyKey(Format, property);
        var variant = NewVariant();
        try
        {
            Marshal.WriteInt16(variant, 0, VtLpwstr);
            Marshal.WriteIntPtr(variant, 8, Marshal.StringToCoTaskMemUni(value)); // freed by PropVariantClear
            Marshal.ThrowExceptionForHR(store.SetValue(ref key, variant));
        }
        finally { Free(variant); }
    }

    public static string? Get(IPropertyStore store, uint property)
    {
        var key = new PropertyKey(Format, property);
        var variant = NewVariant();
        try
        {
            if (store.GetValue(ref key, variant) != 0 || Marshal.ReadInt16(variant, 0) != VtLpwstr) return null;
            return Marshal.PtrToStringUni(Marshal.ReadIntPtr(variant, 8));
        }
        finally { Free(variant); }
    }

    private static nint NewVariant()
    {
        var variant = Marshal.AllocCoTaskMem(32);
        for (var i = 0; i < 32; i++) Marshal.WriteByte(variant, i, 0);
        return variant;
    }

    private static void Free(nint variant)
    {
        PropVariantClear(variant);
        Marshal.FreeCoTaskMem(variant);
    }

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetPropertyStoreForWindow(nint window, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(nint value);
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct PropertyKey(Guid formatId, uint propertyId)
{
    public Guid FormatId = formatId;
    public uint PropertyId = propertyId;
}

[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out PropertyKey key);
    [PreserveSig] int GetValue(ref PropertyKey key, nint value);
    [PreserveSig] int SetValue(ref PropertyKey key, nint value);
    [PreserveSig] int Commit();
}
