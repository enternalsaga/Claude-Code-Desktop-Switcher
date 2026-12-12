using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Switcher.Core;

/// <summary>
/// Storage.CliProcess.ps1: the working folders of the running Claude Code CLIs, which the storage guard keeps hands off. A CLI
/// is a claude.exe that is not the desktop app, or a node.exe that runs a file of the @anthropic-ai/claude-code package. A
/// folder that cannot be read gives '*', which blocks every Claude session.
/// </summary>
public static class ClaudeCliFolders
{
    /// <summary>A failure to list the processes is thrown: then nothing is known.</summary>
    public static List<string> Find(IProcessSource processes, Regex desktopExe, Func<int, string>? readFolder = null)
    {
        var found = new List<string>();
        var clis = processes.Find("claude.exe")
            .Where(p => !(p.CommandLine ?? "").Contains("--type=") && !(p.ExecutablePath is { Length: > 0 } exe && desktopExe.IsMatch(exe)))
            // the package itself, not any path that merely says claude-code (a repository, our own MCP server: UI-49)
            .Concat(processes.Find("node.exe").Where(p => Regex.IsMatch(p.CommandLine ?? "", @"[\\/]@anthropic-ai[\\/]claude-code[\\/]", RegexOptions.IgnoreCase)));
        foreach (var p in clis)
        {
            string folder;
            try { folder = (readFolder ?? Read)(p.Id).TrimEnd('\\'); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or IOException) { folder = "*"; }
            if (folder.Length == 0) folder = "*";
            if (!found.Contains(folder, StringComparer.OrdinalIgnoreCase)) found.Add(folder);
        }
        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInformation { public IntPtr Exit, Peb, Affinity, Priority, Pid, ParentPid; }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int kind, ref BasicInformation info, int length, out int returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(SafeProcessHandle process, IntPtr address, byte[] buffer, nint size, out nint read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsWow64Process(SafeProcessHandle process, out bool wow64);

    /// <summary>The current folder of a process, read from its PEB (read only, 64-bit processes).</summary>
    public static string Read(int pid)
    {
        if (IntPtr.Size != 8) throw new NotSupportedException("a 64-bit process is required to read the folder of a process");
        using var process = OpenProcess(0x1010, false, pid); // QUERY_LIMITED_INFORMATION | VM_READ
        if (process.IsInvalid) throw new InvalidOperationException($"cannot open process {pid}");
        if (!IsWow64Process(process, out var wow) || wow) throw new NotSupportedException($"process {pid} is a 32-bit process");
        var info = new BasicInformation();
        if (NtQueryInformationProcess(process, 0, ref info, Marshal.SizeOf<BasicInformation>(), out _) != 0)
            throw new InvalidOperationException($"cannot query process {pid}");

        byte[] Memory(long address, int count)
        {
            var buffer = new byte[count];
            return ReadProcessMemory(process, (IntPtr)address, buffer, count, out var got) && got == count
                ? buffer : throw new InvalidOperationException($"cannot read the memory of process {pid}");
        }
        var parameters = BitConverter.ToInt64(Memory(info.Peb.ToInt64() + 0x20, 8));  // PEB.ProcessParameters
        var text = Memory(parameters + 0x38, 16);                                      // CurrentDirectory.DosPath (UNICODE_STRING)
        int length = BitConverter.ToUInt16(text);
        var at = BitConverter.ToInt64(text, 8);
        if (length == 0 || length % 2 != 0 || at == 0) throw new InvalidOperationException($"process {pid} has no current folder");
        return Encoding.Unicode.GetString(Memory(at, length));
    }
}
