using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Switcher.Core;

/// <summary>A directory junction. .NET only makes symbolic links, which need a right a normal user does not have.</summary>
public static class Junction
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, IntPtr output, int outputSize,
        out int returned, IntPtr overlapped);

    /// <summary>Makes <paramref name="link"/>, which must not exist, point at <paramref name="target"/>.</summary>
    public static void Create(string link, string target)
    {
        if (Directory.Exists(link) || File.Exists(link)) throw new IOException($"{link} already exists");
        Directory.CreateDirectory(link);
        try { Point(link, System.IO.Path.GetFullPath(target)); }
        catch
        {
            Directory.Delete(link);
            throw;
        }
    }

    private static void Point(string link, string target)
    {
        // GENERIC_WRITE, share all, OPEN_EXISTING, BACKUP_SEMANTICS | OPEN_REPARSE_POINT
        using var handle = CreateFileW(link, 0x40000000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid) throw Error();
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        var print = Encoding.Unicode.GetBytes(target);
        var data = new MemoryStream();
        using (var writer = new BinaryWriter(data))
        {
            writer.Write(0xA0000003u); // IO_REPARSE_TAG_MOUNT_POINT
            writer.Write((ushort)(8 + substitute.Length + 2 + print.Length + 2));
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)substitute.Length);
            writer.Write((ushort)(substitute.Length + 2));
            writer.Write((ushort)print.Length);
            writer.Write(substitute);
            writer.Write((ushort)0);
            writer.Write(print);
            writer.Write((ushort)0);
        }
        var buffer = data.ToArray();
        // FSCTL_SET_REPARSE_POINT
        if (!DeviceIoControl(handle, 0x000900A4, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero)) throw Error();
    }

    private static IOException Error() => new(new Win32Exception(Marshal.GetLastWin32Error()).Message);
}
