namespace Switcher.Core;

/// <summary>
/// Folder listings that give nothing instead of throwing. Shared chats and Claude's data move leave junctions in these folders,
/// and one whose target is gone cannot be listed: it must not take the rest of the scan with it.
/// </summary>
public static class SafeScan
{
    public static DirectoryInfo[] SubFolders(DirectoryInfo folder)
    {
        try { return folder.GetDirectories(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public static FileInfo[] Files(DirectoryInfo folder, string pattern)
    {
        try { return folder.GetFiles(pattern); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
