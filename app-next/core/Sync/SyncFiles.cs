using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Switcher.Core;

/// <summary>
/// File access on the sync folder. Drive answers with a sharing violation or access denied for a moment while it syncs, so
/// every step is tried again; a missing file fails at once. A reader shares write and delete, so it never blocks the machine
/// that replaces the file. A write goes to a temp file beside the target, is renamed into place and read back.
/// </summary>
internal sealed class SyncFiles(int retryDelayMs)
{
    private const int Tries = 10, ReplaceExisting = 1, WriteThrough = 8;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "MoveFileExW")]
    private static extern bool MoveFileEx(string from, string to, int flags);

    public T Retry<T>(Func<T> step)
    {
        for (var i = 1; ; i++)
        {
            try { return step(); }
            catch (Exception ex) when (i < Tries && ex is IOException or UnauthorizedAccessException &&
                ex is not (FileNotFoundException or DirectoryNotFoundException or SyncException))
            {
                Thread.Sleep(retryDelayMs);
            }
        }
    }

    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public string ReadText(string path) => Retry(() =>
    {
        using var reader = new StreamReader(Open(path), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    });

    public string Sha256(string path) => Retry(() =>
    {
        using var stream = Open(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    });

    public void CopyShared(string source, string destination) => Retry(() =>
    {
        using var input = Open(source);
        using var output = File.Create(destination);
        input.CopyTo(output);
        return true;
    });

    // File.Move does not write through; MoveFileEx does, and replaces a file that Drive has open
    private void Move(string from, string to, bool noClobber) => Retry(() =>
        MoveFileEx(from, to, noClobber ? WriteThrough : WriteThrough | ReplaceExisting)
            ? true
            : throw new IOException($"The file could not be moved into place: {new Win32Exception(Marshal.GetLastWin32Error()).Message}"));

    private void Atomic(string path, bool noClobber, Action<string> fill)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = $"{path}.tmp-{Guid.NewGuid():N}";
        try
        {
            fill(temp);
            if (noClobber && File.Exists(path)) throw new IOException($"{path} already exists.");
            var sha = Sha256(temp);
            Move(temp, path, noClobber);
            if (Sha256(path) != sha) throw new IOException("write-verify-failed"); // Drive can hand back a short file
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void WriteText(string path, string text, bool noClobber = false) =>
        Atomic(path, noClobber, temp => File.WriteAllBytes(temp, new UTF8Encoding(false).GetBytes(text)));

    public void Copy(string source, string path, bool noClobber = false) =>
        Atomic(path, noClobber, temp => Retry(() => { File.Copy(source, temp, overwrite: true); return true; }));
}
