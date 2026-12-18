namespace Switcher;

/// <summary>
/// Is a source newer than the build the app runs from (UI-59)? SessionManager.ps1 opens the last build without checking, so the
/// host does it and says so on the splash card. Same inputs as the script had: every file and folder under host, core and ui\src
/// without bin and obj (a deleted file shows on its folder), Directory.Build.*, and the files the page is built from.
/// </summary>
public static class BuildFreshness
{
    private static readonly string[] PageFiles = ["index.html", "vite.config.ts", "package.json", "tsconfig.json"];

    /// <summary>built.stamp lies beside the folder the exe runs from (host\bin\Release for host\bin\Release\net10.0-…).</summary>
    public static string StampPath(string baseDirectory) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar))!, "built.stamp");

    /// <summary>True when a source is newer than the stamp. No stamp (a Debug or dev run) or any IO error: false.</summary>
    public static bool IsStale(string appRoot, string stampPath)
    {
        try
        {
            if (!File.Exists(stampPath)) return false;
            var built = File.GetLastWriteTimeUtc(stampPath);
            foreach (var file in Directory.GetFiles(appRoot, "Directory.Build.*"))
                if (File.GetLastWriteTimeUtc(file) > built) return true;
            foreach (var name in PageFiles)
                if (File.Exists(Path.Combine(appRoot, "ui", name)) && File.GetLastWriteTimeUtc(Path.Combine(appRoot, "ui", name)) > built) return true;
            var left = new Stack<DirectoryInfo>([new(Path.Combine(appRoot, "host")), new(Path.Combine(appRoot, "core")), new(Path.Combine(appRoot, "ui", "src"))]);
            while (left.Count > 0)
            {
                var folder = left.Pop();
                if (folder.LastWriteTimeUtc > built) return true;
                foreach (var file in folder.GetFiles())
                    if (file.LastWriteTimeUtc > built) return true;
                foreach (var child in folder.GetDirectories())
                    if (child.Name is not ("bin" or "obj")) left.Push(child);
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
