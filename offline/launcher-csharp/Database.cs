using System.Runtime.InteropServices;
using System.Text;

namespace BfoOffline;

// Use the package-local SQLite build so the launcher also works on Windows 7,
// where winsqlite3.dll is not part of the OS. The distributed launcher is x86,
// and ships the matching e_sqlite3.dll beside the executable.
internal sealed class Database : IDisposable
{
    private IntPtr handle;
    private readonly object sync = new();
    private const string SqliteLibrary = "e_sqlite3";
    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] name, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr stmt, IntPtr tail);
    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_text(IntPtr stmt, int index, byte[] value, int length, IntPtr destroy);
    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);
    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr stmt);
    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_count(IntPtr stmt);
    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text(IntPtr stmt, int index);
    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes(IntPtr stmt, int index);

    public Database(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        int result = sqlite3_open_v2(Encoding.UTF8.GetBytes(path + "\0"), out handle, 2 | 4, IntPtr.Zero);
        if (result != 0) { string detail = Error(); Dispose(); throw new IOException(detail); }
        Check(sqlite3_busy_timeout(handle, 5000));
    }
    private string Error() => "SQLite: " + Platform.Utf8(sqlite3_errmsg(handle));
    private void Check(int result) { if (result != 0) throw new IOException(Error()); }
    public List<string[]> Query(string sql, params object[] parameters)
    {
        lock (sync)
        {
            Check(sqlite3_prepare_v2(handle, Encoding.UTF8.GetBytes(sql + "\0"), -1, out var stmt, IntPtr.Zero));
            try
            {
                for (int i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i] is string s)
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(s + "\0");
                        Check(sqlite3_bind_text(stmt, i + 1, bytes, bytes.Length - 1, new IntPtr(-1)));
                    }
                    else Check(sqlite3_bind_int64(stmt, i + 1, Convert.ToInt64(parameters[i])));
                }
                var rows = new List<string[]>();
                int result;
                while ((result = sqlite3_step(stmt)) == 100)
                {
                    var values = new string[sqlite3_column_count(stmt)];
                    for (int c = 0; c < values.Length; c++)
                    {
                        int length = sqlite3_column_bytes(stmt, c);
                        values[c] = Platform.Utf8(sqlite3_column_text(stmt, c), length) ?? "";
                    }
                    rows.Add(values);
                }
                if (result != 101) throw new IOException(Error());
                return rows;
            }
            finally { sqlite3_finalize(stmt); }
        }
    }
    public void Transaction(Action action)
    {
        lock (sync)
        {
            Query("BEGIN IMMEDIATE");
            try { action(); Query("COMMIT"); }
            catch
            {
                // An SQLite ON CONFLICT ROLLBACK or RAISE(ROLLBACK, ...) already ends
                // the transaction; swallow a secondary rollback error so the root cause propagates.
                try { Query("ROLLBACK"); } catch { }
                throw;
            }
        }
    }
    public void Dispose() { if (handle != IntPtr.Zero) { sqlite3_close_v2(handle); handle = IntPtr.Zero; } }
}
