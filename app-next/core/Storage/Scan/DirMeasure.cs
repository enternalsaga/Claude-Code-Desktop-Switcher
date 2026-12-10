using System.IO.Enumeration;

namespace Switcher.Core;

/// <summary>NewestTicks is the newest write time (UTC ticks) of a file, 0 for an empty folder.</summary>
public sealed record FolderSize(long Bytes, int Files, long NewestTicks);

/// <summary>
/// The walking part of Storage.Scan.ps1. Junctions and symlinks are never followed; what cannot be read is left out. The .NET
/// enumerator reads a whole directory per call, as FindFirstFileExW with large fetch did there.
/// </summary>
public static class DirMeasure
{
    private static readonly EnumerationOptions Flat = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
    private static readonly EnumerationOptions Deep = new()
        { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = true };

    public static FolderSize Measure(string folder, CancellationToken ct = default)
    {
        long bytes = 0, newest = 0;
        var files = 0;
        try
        {
            if (!Directory.Exists(folder)) return new FolderSize(0, 0, 0);
            var sizes = new FileSystemEnumerable<(long Length, long Ticks)>(folder,
                (ref FileSystemEntry e) => (e.Length, e.LastWriteTimeUtc.UtcDateTime.Ticks), Deep)
                { ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory };
            foreach (var (length, ticks) in sizes)
            {
                if (ct.IsCancellationRequested) break;
                bytes += length;
                files++;
                newest = Math.Max(newest, ticks);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new FolderSize(bytes, files, newest);
    }

    /// <summary>The entries of one folder; empty when it is not there.</summary>
    public static IReadOnlyList<FileSystemInfo> Entries(string folder)
    {
        var found = new List<FileSystemInfo>();
        try
        {
            if (Directory.Exists(folder)) found.AddRange(new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Flat));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return found;
    }

    /// <summary>Every file under a folder.</summary>
    public static IEnumerable<FileInfo> Files(string folder, CancellationToken ct = default)
    {
        var todo = new Stack<string>([folder]);
        while (todo.Count > 0 && !ct.IsCancellationRequested)
            foreach (var entry in Entries(todo.Pop()))
                if (entry is FileInfo file) yield return file;
                else todo.Push(entry.FullName);
    }

    /// <summary>OFFLINE, RECALL_ON_OPEN or RECALL_ON_DATA_ACCESS: opening it would download it.</summary>
    public static bool IsCloudPlaceholder(FileAttributes attributes) => ((int)attributes & (0x1000 | 0x40000 | 0x400000)) != 0;
}
