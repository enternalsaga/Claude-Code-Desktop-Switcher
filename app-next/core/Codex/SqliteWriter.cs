using System.Runtime.InteropServices;
using System.Text;

namespace Switcher.Core;

/// <summary>
/// The writing half of <see cref="SqliteReader"/>, over the same winsqlite3.dll. Storage Clear is its only user, and only on
/// a database whose app is closed. Parameters are bound, never pasted into the SQL.
/// </summary>
internal sealed class SqliteWriter : IDisposable
{
    private const string Library = "winsqlite3.dll";
    private const int ReadOnly = 1, ReadWrite = 2, Row = 100, Done = 101;
    private static readonly nint Transient = -1;
    private nint db;

    /// <param name="path">An existing database.</param>
    /// <param name="readOnly">For looking before writing: closing it changes nothing.</param>
    public SqliteWriter(string path, bool readOnly = false)
    {
        if (!File.Exists(path)) throw new IOException($"SQLite file not found: {path}");
        var rc = sqlite3_open_v2(Utf8(System.IO.Path.GetFullPath(path)), out db, readOnly ? ReadOnly : ReadWrite, 0);
        if (rc != 0)
        {
            Dispose();
            throw new IOException($"sqlite3_open_v2 failed (rc={rc}): {path}");
        }
        Query("PRAGMA busy_timeout=5000");
    }

    /// <summary>Runs one statement and returns the first column of its rows as text.</summary>
    public List<string> Query(string sql, params string[] parameters)
    {
        var rc = sqlite3_prepare_v2(db, Utf8(sql), -1, out var statement, 0);
        if (rc != 0) throw new IOException($"sqlite3_prepare_v2 failed (rc={rc}): {Error()}");
        try
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                var bytes = Encoding.UTF8.GetBytes(parameters[i]);
                rc = sqlite3_bind_text(statement, i + 1, bytes.Length == 0 ? [0] : bytes, bytes.Length, Transient);
                if (rc != 0) throw new IOException($"sqlite3_bind_text failed (rc={rc}): {Error()}");
            }
            var rows = new List<string>();
            while ((rc = sqlite3_step(statement)) == Row)
                rows.Add(Marshal.PtrToStringUni(sqlite3_column_text16(statement, 0)) ?? "");
            if (rc != Done) throw new IOException($"sqlite3_step failed (rc={rc}): {Error()}");
            return rows;
        }
        finally { _ = sqlite3_finalize(statement); }
    }

    /// <summary>All of <paramref name="statements"/> or none of them.</summary>
    public void Transaction(Action statements)
    {
        Query("BEGIN IMMEDIATE");
        try
        {
            statements();
            Query("COMMIT");
        }
        catch
        {
            try { Query("ROLLBACK"); }
            catch (IOException) { } // the first failure is the one to report
            throw;
        }
    }

    /// <summary>Throws unless the database says it is sound.</summary>
    public void Check()
    {
        if (Query("PRAGMA integrity_check") is not ["ok"]) throw new IOException("integrity_check failed");
    }

    /// <summary>Everything into the main file; a busy log is a failure.</summary>
    public void Checkpoint()
    {
        // the first column of the answer is "busy"
        if (Query("PRAGMA wal_checkpoint(TRUNCATE)") is ["1"]) throw new IOException("wal_checkpoint: the database is busy");
    }

    /// <summary>Rebuilds the file, so that deleted rows are gone from its bytes.</summary>
    public void Vacuum()
    {
        Query("VACUUM");
        Checkpoint();
    }

    public void Dispose()
    {
        if (db != 0) _ = sqlite3_close(db);
        db = 0;
    }

    private string Error() => Marshal.PtrToStringUni(sqlite3_errmsg16(db)) ?? "";

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + "\0");

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] file, out nint db, int flags, nint vfs);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(nint db, byte[] sql, int length, out nint statement, nint tail);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_text(nint statement, int i, byte[] text, int length, nint destructor);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(nint statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern nint sqlite3_column_text16(nint statement, int i);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(nint statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(nint db);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern nint sqlite3_errmsg16(nint db);
}
