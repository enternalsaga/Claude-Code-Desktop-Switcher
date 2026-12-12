using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Switcher.Core;

// what only Windows can answer or do: long-path renames, volume serials, the roots of this computer
public sealed partial class QuarantineStore
{
    // no MOVEFILE_COPY_ALLOWED: a move to another volume fails instead of copying
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileExW(string existing, string replacement, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, out BasicInformation information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, IntPtr information, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInformation
    {
        public long Created, Accessed, Written, Changed;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    /// <summary>The \\?\ form, so that no length limit applies.</summary>
    internal static string Extended(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    /// <summary>0, or the Windows error.</summary>
    private static int Rename(string from, string to) => MoveFileExW(Extended(from), Extended(to), 0) ? 0 : Marshal.GetLastWin32Error();

    /// <summary>
    /// A rename only one caller can win. MoveFileExW is not one: two callers that open the folder before either renames it
    /// both succeed, the second renaming it away from the first. So the folder is opened for delete without sharing delete,
    /// which every other rename needs, and renamed through that handle.
    /// </summary>
    private static bool RenameExclusive(string from, string to)
    {
        const uint delete = 0x00010000, shareReadWrite = 3, openExisting = 3, backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        using var handle = CreateFileW(Extended(from), delete, shareReadWrite, IntPtr.Zero, openExisting, backupSemantics | openReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) return false;
        // FILE_RENAME_INFO: the flags (0: replace nothing), the root handle (none), the length of the name in bytes, the name
        var name = Extended(to);
        var nameAt = 2 * IntPtr.Size + 4;
        var size = nameAt + (name.Length + 1) * 2;
        var information = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.Copy(new byte[size], 0, information, size);
            Marshal.WriteInt32(information, 2 * IntPtr.Size, name.Length * 2);
            Marshal.Copy(name.ToCharArray(), 0, information + nameAt, name.Length);
            return SetFileInformationByHandle(handle, 3 /* FileRenameInfo */, information, (uint)size);
        }
        finally { Marshal.FreeHGlobal(information); }
    }

    private static bool Exists(string path) => File.Exists(Extended(path)) || Directory.Exists(Extended(path));

    private static bool IsLink(FileAttributes attributes) => attributes.HasFlag(FileAttributes.ReparsePoint);

    /// <summary>The serial of the volume holding a path (the path itself, not what a link points at); null when unreadable.</summary>
    public static ulong? VolumeSerialOf(string path)
    {
        const uint shareAll = 7, openExisting = 3, backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        using var handle = CreateFileW(Extended(path), 0, shareAll, IntPtr.Zero, openExisting, backupSemantics | openReparsePoint, IntPtr.Zero);
        return !handle.IsInvalid && GetFileInformationByHandle(handle, out var information) ? information.VolumeSerial : null;
    }

    // when anything about the entry itself last changed, a rename included; null when unreadable
    private static DateTime? ChangedUtc(string path)
    {
        const uint readAttributes = 0x80, shareAll = 7, openExisting = 3, backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        using var handle = CreateFileW(Extended(path), readAttributes, shareAll, IntPtr.Zero, openExisting, backupSemantics | openReparsePoint, IntPtr.Zero);
        return !handle.IsInvalid && GetFileInformationByHandleEx(handle, 0, out var information, (uint)Marshal.SizeOf<BasicInformation>())
            ? DateTime.FromFileTimeUtc(information.Changed) : null;
    }

    /// <summary>The probes of this computer. <paramref name="log"/> takes ids and paths.</summary>
    public static QuarantineProbes ThisComputer(Action<string> log) => new(
        path => Path.Combine(Path.GetPathRoot(path)!, FolderName),
        () => DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => Path.Combine(d.RootDirectory.FullName, FolderName)).Where(Directory.Exists).ToList(),
        VolumeSerialOf, SyncRoots, () => DateTimeOffset.UtcNow, log);

    // OneDrive's folders and every folder a cloud provider registered with Windows; a registry that cannot be read throws
    private static List<string> SyncRoots()
    {
        var roots = new List<string>();
        foreach (var name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } folder) roots.Add(folder);
        using (var accounts = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts"))
            foreach (var name in accounts?.GetSubKeyNames() ?? [])
            {
                using var account = accounts!.OpenSubKey(name);
                if (account?.GetValue("UserFolder") is string { Length: > 0 } folder) roots.Add(folder);
            }
        using (var providers = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager"))
            foreach (var name in providers?.GetSubKeyNames() ?? [])
            {
                using var users = providers!.OpenSubKey(name + @"\UserSyncRoots");
                foreach (var user in users?.GetValueNames() ?? [])
                    if (users!.GetValue(user) is string { Length: > 0 } folder) roots.Add(folder);
            }
        return roots;
    }
}
