using System.Globalization;
using System.Management;

namespace Switcher.Core;

public sealed record ProcessInfo(int Id, int ParentId, string? CommandLine, string? ExecutablePath);

/// <summary>The process list, replaceable by tests.</summary>
public interface IProcessSource
{
    /// <summary>The processes with that file name (Claude.exe), or all of them when null. Throws when the list cannot be read.</summary>
    IReadOnlyList<ProcessInfo> Find(string? exeName);
}

/// <summary>Win32_Process: the only place that gives another process's command line.</summary>
public sealed class WmiProcessSource : IProcessSource
{
    public IReadOnlyList<ProcessInfo> Find(string? exeName)
    {
        var query = "SELECT ProcessId, ParentProcessId, CommandLine, ExecutablePath FROM Win32_Process";
        if (exeName is not null) query += $" WHERE Name='{exeName.Replace("\\", "\\\\").Replace("'", "\\'")}'";
        using var searcher = new ManagementObjectSearcher(query);
        using var found = searcher.Get();
        var list = new List<ProcessInfo>();
        foreach (var item in found)
        {
            using (item)
                list.Add(new ProcessInfo(Convert.ToInt32(item["ProcessId"], CultureInfo.InvariantCulture),
                    Convert.ToInt32(item["ParentProcessId"], CultureInfo.InvariantCulture),
                    item["CommandLine"] as string, item["ExecutablePath"] as string));
        }
        return list;
    }
}
