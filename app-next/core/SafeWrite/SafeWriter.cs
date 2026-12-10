using System.Text;

namespace Switcher.Core;

/// <summary>Several writes that can be taken back as one (New-ChatWriteTxn).</summary>
public sealed class WriteTxn(string op)
{
    public string Op { get; } = op;
    public List<string> Created { get; } = [];
    public List<(string Original, string Backup)> Backups { get; } = [];
    internal List<string> Folders { get; } = [];
    public bool Done { get; internal set; }
}

/// <summary>
/// The one way to write a chat file (Write-FileSafe): a temp file next to the target, a backup of what it replaces, an atomic
/// put-in-place and a SHA-256 read-back. One instance per switcher home: it knows which backups its open transactions hold.
/// </summary>
public sealed class SafeWriter(string switcherHome, Action<string>? log = null)
{
    public const string Created = "created", Replaced = "replaced", Unchanged = "unchanged";

    private readonly BackupStore _store = new(switcherHome);
    private readonly List<WriteTxn> _open = [];

    public static string Sha256(string path) => BackupStore.Sha256(path);

    public WriteTxn Begin(string op)
    {
        var txn = new WriteTxn(op);
        lock (_open) _open.Add(txn);
        return txn;
    }

    /// <summary>UTF-8 without a BOM.</summary>
    public string WriteText(string path, string text, WriteTxn? txn = null, string op = "write", Func<string, string, bool>? verify = null) =>
        Write(path, temp => File.WriteAllText(temp, text, new UTF8Encoding(false)), txn, op, verify);

    public string WriteBytes(string path, byte[] bytes, WriteTxn? txn = null, string op = "write", Func<string, string, bool>? verify = null) =>
        Write(path, temp => File.WriteAllBytes(temp, bytes), txn, op, verify);

    public string CopyFrom(string path, string source, WriteTxn? txn = null, string op = "write", Func<string, string, bool>? verify = null) =>
        Write(path, temp => File.Copy(source, temp), txn, op, verify);

    // verify(path, expected sha) is a hook for tests; by default the SHA-256 of the file on disk is compared
    private string Write(string path, Action<string> fill, WriteTxn? txn, string op, Func<string, string, bool>? verify)
    {
        path = Path.GetFullPath(path);
        var folder = Path.GetDirectoryName(path)!;
        var opName = txn?.Op ?? op;
        var temp = Path.Combine(folder, $".{Path.GetFileName(path)}.tmp-{Guid.NewGuid():N}");
        var isNew = !File.Exists(path);
        string? backup = null, result = null;
        try
        {
            MakeFolder(folder, txn);
            fill(temp);
            using (var stream = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) stream.Flush(true);
            var expected = BackupStore.Sha256(temp);
            if (!isNew)
            {
                if (new FileInfo(path).Length == new FileInfo(temp).Length && BackupStore.Sha256(path) == expected) return Unchanged;
                backup = _store.Copy(path, opName);
                File.Replace(temp, path, null);
                result = Replaced;
                txn?.Backups.Add((path, backup)); // at once: from here on an undo must put the old file back
            }
            else
            {
                File.Move(temp, path);
                result = Created;
                txn?.Created.Add(path);
            }
            if (!(verify?.Invoke(path, expected) ?? BackupStore.Sha256(path) == expected))
            {
                PutBack(path, backup, txn);
                throw new IOException($"write-verify-failed: {path}");
            }
            // the file is in place and checked: what follows is bookkeeping and never turns a good write into an error
            try
            {
                if (backup is not null) _store.AddLine(opName, path, backup);
                if (txn is null) Retain();
            }
            catch (Exception ex) { log?.Invoke($"Backup bookkeeping failed for {path}: {ex.Message}"); }
            return result;
        }
        catch
        {
            // a failed Replace leaves the target as it was; the copy made for it is of no use
            if (backup is not null && result is null) TryDelete(backup);
            throw;
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static void PutBack(string path, string? backup, WriteTxn? txn)
    {
        if (backup is null) File.Delete(path);
        else
        {
            File.Copy(backup, path, true);
            TryDelete(backup);
        }
        txn?.Backups.RemoveAll(b => b.Original.Equals(path, StringComparison.OrdinalIgnoreCase));
        txn?.Created.Remove(path);
    }

    private static void MakeFolder(string folder, WriteTxn? txn)
    {
        var missing = new List<string>();
        for (var d = folder; !string.IsNullOrEmpty(d) && !Directory.Exists(d); d = Path.GetDirectoryName(d)) missing.Add(d);
        if (missing.Count == 0) return;
        Directory.CreateDirectory(folder);
        txn?.Folders.AddRange(missing);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Deletes what the transaction created and restores what it replaced, newest first. Returns what could not be put back.</summary>
    public IReadOnlyList<string> Undo(WriteTxn txn)
    {
        var failed = new List<string>();
        void Try(string path, Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(path); }
        }
        for (var i = txn.Backups.Count - 1; i >= 0; i--)
        {
            var (original, backup) = txn.Backups[i];
            Try(original, () => File.Copy(backup, original, true));
        }
        foreach (var path in txn.Created) Try(path, () => { if (File.Exists(path)) File.Delete(path); });
        foreach (var folder in txn.Folders.OrderByDescending(f => f.Length))
            Try(folder, () => { if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); });
        Close(txn);
        return failed;
    }

    /// <summary>The transaction worked: its backups stay as history and retention runs.</summary>
    public void Complete(WriteTxn txn)
    {
        Close(txn);
        try { Retain(); }
        catch (Exception ex) { log?.Invoke($"Backup retention failed: {ex.Message}"); }
    }

    private void Close(WriteTxn txn)
    {
        txn.Done = true;
        lock (_open) _open.Remove(txn);
    }

    public void Retain(int maxPerPath = 5, int maxDays = 7, long maxBytes = 200L * 1024 * 1024, IEnumerable<string>? held = null, DateTime? now = null)
    {
        var holds = new HashSet<string>(held ?? [], StringComparer.OrdinalIgnoreCase);
        lock (_open) holds.UnionWith(_open.SelectMany(t => t.Backups).Select(b => b.Backup));
        _store.Retain(holds, maxPerPath, maxDays, maxBytes, now ?? DateTime.UtcNow);
    }
}
