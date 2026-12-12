using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Switcher.Core;

/// <summary>Windows Overlay Filter calls, one file at a time (UI-50B). Reading a compacted file needs none of them.</summary>
internal static class StorageWof
{
    private const uint ProviderFile = 2, Lzx = 1, DeleteExternalBacking = 0x00090314;
    private const int NotExternallyBacked = 342, NotBeneficial = 344;

    // WOF_FILE_COMPRESSION_INFO_V1: what WofUtil takes. FILE_PROVIDER_EXTERNAL_INFO_V1 is the FSCTL's struct, with a Version first.
    [StructLayout(LayoutKind.Sequential)]
    private struct CompressionInfo
    {
        public uint Algorithm;
        public uint Flags;
    }

    [DllImport("wofutil.dll")]
    private static extern int WofSetFileDataLocation(SafeFileHandle file, uint provider, ref CompressionInfo info, uint length);

    [DllImport("wofutil.dll", CharSet = CharSet.Unicode)]
    private static extern int WofIsExternalFile(string path, out int external, out uint provider, IntPtr info, IntPtr length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, uint inputSize, IntPtr output, uint outputSize,
        out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string path, out uint high);

    // the calls above take no long path without the prefix
    private static string Long(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + Path.GetFullPath(path);

    internal static long DiskBytes(string path)
    {
        var low = GetCompressedFileSizeW(Long(path), out var high);
        if (low == uint.MaxValue && Marshal.GetLastPInvokeError() is not 0 and var error) throw new IOException(new Win32Exception(error).Message);
        return ((long)high << 32) | low;
    }

    internal static bool IsCompacted(string path) =>
        WofIsExternalFile(Long(path), out var external, out var provider, IntPtr.Zero, IntPtr.Zero) == 0 && external != 0 && provider == ProviderFile;

    /// <summary>LZX. A file Windows says would not shrink stays as it is.</summary>
    internal static void Compact(string path)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var info = new CompressionInfo { Algorithm = Lzx };
        var result = WofSetFileDataLocation(file, ProviderFile, ref info, (uint)Marshal.SizeOf<CompressionInfo>());
        // an HRESULT; 0x8007xxxx carries the Win32 code
        if (result < 0 && (result & 0xFFFF) != NotBeneficial) throw new IOException(Marshal.GetExceptionForHR(result)!.Message);
    }

    internal static void Uncompact(string path)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (!DeviceIoControl(file, DeleteExternalBacking, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero)
            && Marshal.GetLastPInvokeError() is var error && error != NotExternallyBacked)
            throw new IOException(new Win32Exception(error).Message);
    }
}
