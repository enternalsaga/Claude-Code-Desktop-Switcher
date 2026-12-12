using Switcher.Core;

namespace Switcher;

/// <summary>UI-48: the quarantine of this computer, and the purge of what is past its date: at start and every 6 hours.</summary>
public static class QuarantineHost
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(6);
    private static System.Threading.Timer? timer;

    /// <summary>One for the process, so that a restore and the purge never run over each other.</summary>
    public static QuarantineStore Store { get; } = new(QuarantineStore.ThisComputer(Log));

    /// <summary>Only the real app calls this: never a test, never a development run.</summary>
    public static void StartPurging() =>
        // a timer of the thread pool: off the UI thread
        timer ??= new System.Threading.Timer(_ =>
        {
            try { Store.Purge(); }
            catch (Exception ex) { Log($"quarantine: the purge failed: {ex.Message}"); }
        }, null, TimeSpan.Zero, Every);

    // ids and paths only
    private static void Log(string line)
    {
        var folder = Path.Combine(InstallFolders.Current().LocalAppData, "ClaudeProfiles", ".switcher");
        try
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "quarantine.log"), $"[{DateTime.Now:yyyy-MM-ddTHH:mm:ss}] {line}\r\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
