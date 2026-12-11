using System.Globalization;
using System.Management;

namespace Switcher.Core;

public sealed record ProcessInfo(int Id, int ParentId, string? CommandLine, string? ExecutablePath, string Name = "");

/// <summary>The process list, replaceable by tests.</summary>
public interface IProcessSource
{
    /// <summary>The processes with that file name (Claude.exe), or all of them when null. Throws when the list cannot be read.</summary>
    IReadOnlyList<ProcessInfo> Find(string? exeName);
}

/// <summary>
/// UI-40: the whole list asked once, on first use, and every name answered from it. One query costs about as much as the
/// query for a single name. All checks over it see that one instant. Make a new one for every check run: it never reads again.
/// A query that threw throws the same on every Find.
/// </summary>
public sealed class ProcessSnapshot(IProcessSource processes) : IProcessSource
{
    private readonly Lazy<IReadOnlyList<ProcessInfo>> all = new(() => processes.Find(null));

    public IReadOnlyList<ProcessInfo> Find(string? exeName) =>
        exeName is null ? all.Value : all.Value.Where(p => p.Name.Equals(exeName, StringComparison.OrdinalIgnoreCase)).ToList();
}

/// <summary>Win32_Process: the only place that gives another process's command line.</summary>
public sealed class WmiProcessSource : IProcessSource
{
    public IReadOnlyList<ProcessInfo> Find(string? exeName)
    {
        var query = "SELECT ProcessId, ParentProcessId, Name, CommandLine, ExecutablePath FROM Win32_Process";
        if (exeName is not null) query += $" WHERE Name='{exeName.Replace("\\", "\\\\").Replace("'", "\\'")}'";
        using var searcher = new ManagementObjectSearcher(query);
        using var found = searcher.Get();
        var list = new List<ProcessInfo>();
        foreach (var item in found)
        {
            using (item)
                list.Add(new ProcessInfo(Convert.ToInt32(item["ProcessId"], CultureInfo.InvariantCulture),
                    Convert.ToInt32(item["ParentProcessId"], CultureInfo.InvariantCulture),
                    item["CommandLine"] as string, item["ExecutablePath"] as string, item["Name"] as string ?? ""));
        }
        return list;
    }
}
