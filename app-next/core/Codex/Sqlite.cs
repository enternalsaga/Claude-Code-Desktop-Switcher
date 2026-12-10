using System.Runtime.InteropServices;
using System.Text;

namespace Switcher.Core;

/// <summary>
/// Read-only SQLite through the winsqlite3.dll of Windows (src\Harness.Sqlite.ps1). Always read a copy
/// (<see cref="Snapshot"/>): an app's live database is never queried. A row maps a column name to null, long, double,
/// string or byte[].
/// </summary>
public sealed class SqliteReader : IDisposable
{
    private const string Library = "winsqlite3.dll";
    private const int ReadOnly = 1, Row = 100, Done = 101;
    private nint db;

    public SqliteReader(string path)
    {
        if (!File.Exists(path)) throw new IOException($"SQLite file not found: {path}");
        var rc = sqlite3_open_v2(Utf8(System.IO.Path.GetFullPath(path)), out db, ReadOnly, 0);
        if (rc == 0) return;
        Dispose();
        throw new IOException($"sqlite3_open_v2 failed (rc={rc}): {path}");
    }

    public List<Dictionary<string, object?>> Query(string sql)
    {
        var rc = sqlite3_prepare_v2(db, Utf8(sql), -1, out var statement, 0);
        if (rc != 0) throw new IOException($"sqlite3_prepare_v2 failed (rc={rc}): {Error()}");
        try
        {
            var rows = new List<Dictionary<string, object?>>();
            var columns = sqlite3_column_count(statement);
            while ((rc = sqlite3_step(statement)) == Row)
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < columns; i++)
                    row[Marshal.PtrToStringUni(sqlite3_column_name16(statement, i))!] = Value(statement, i);
                rows.Add(row);
            }
            if (rc != Done) throw new IOException($"sqlite3_step failed (rc={rc}): {Error()}");
            return rows;
        }
        finally { _ = sqlite3_finalize(statement); }
    }

    /// <summary>
    /// A consistent copy of the database in a fresh temp folder; the caller deletes it with <see cref="Remove"/>. VACUUM INTO
    /// gives one file even while the app writes; when it fails, the file and its -wal and -shm are copied and the reason logged.
    /// </summary>
    public static string Snapshot(string path, Action<string>? log = null)
    {
        if (!File.Exists(path)) throw new IOException($"SQLite file not found: {path}");
        var folder = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sqlite-snap-{Guid.NewGuid():N}")).FullName;
        var target = System.IO.Path.Combine(folder, System.IO.Path.GetFileName(path));
        try
        {
            using (var reader = new SqliteReader(path))
            {
                reader.Query("PRAGMA busy_timeout=5000");
                reader.Query($"VACUUM INTO '{target.Replace("'", "''")}'");
            }
            if (File.Exists(target)) return target;
            throw new IOException("VACUUM INTO produced no file");
        }
        catch (IOException ex)
        {
            log?.Invoke($"VACUUM INTO failed for {System.IO.Path.GetFileName(path)}, copying the files instead: {ex.Message}");
        }
        try
        {
            File.Delete(target);
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                if (File.Exists(path + suffix)) File.Copy(path + suffix, target + suffix);
            return target;
        }
        catch
        {
            Remove(target); // a half copy of titles and folders must not stay in %TEMP%
            throw;
        }
    }

    /// <summary>Deletes the folder of a <see cref="Snapshot"/>.</summary>
    public static void Remove(string snapshot)
    {
        try { Directory.Delete(System.IO.Path.GetDirectoryName(snapshot)!, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (db != 0) _ = sqlite3_close(db);
        db = 0;
    }

    private string Error() => Marshal.PtrToStringUni(sqlite3_errmsg16(db)) ?? "";

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + "\0");

    private static object? Value(nint statement, int i)
    {
        switch (sqlite3_column_type(statement, i))
        {
            case 1: return sqlite3_column_int64(statement, i);
            case 2: return sqlite3_column_double(statement, i);
            case 3: return Marshal.PtrToStringUni(sqlite3_column_text16(statement, i));
            case 4:
                var data = sqlite3_column_blob(statement, i);
                var bytes = new byte[data == 0 ? 0 : sqlite3_column_bytes(statement, i)];
                if (bytes.Length > 0) Marshal.Copy(data, bytes, 0, bytes.Length);
                return bytes;
            default: return null;
        }
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] file, out nint db, int flags, nint vfs);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(nint db, byte[] sql, int length, out nint statement, nint tail);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(nint statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_count(nint statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_type(nint statement, int i);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern nint sqlite3_column_name16(nint statement, int i);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern nint sqlite3_column_text16(nint statement, int i);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern nint sqlite3_column_blob(nint statement, int i);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes(nint statement, int i);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern long sqlite3_column_int64(nint statement, int i);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern double sqlite3_column_double(nint statement, int i);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(nint statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(nint db);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern nint sqlite3_errmsg16(nint db);
}
