using System.Runtime.InteropServices;

namespace UsagiNotes.Core;

// Windows ships this SQLite engine. All SQL is application-owned and all data is bound.
internal sealed class SqliteConnection : IDisposable
{
    private const string Library = "winsqlite3.dll";
    private const CallingConvention C = CallingConvention.Cdecl;
    private static readonly IntPtr Transient = new(-1);
    private IntPtr handle;

    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_open_v2(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_get_autocommit(IntPtr db);
    [DllImport(Library, CallingConvention = C)] private static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_prepare_v2(IntPtr db,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int size, out IntPtr stmt, IntPtr tail);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_bind_blob(IntPtr stmt,
        int index, byte[] value, int size, IntPtr destructor);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Library, CallingConvention = C)] private static extern long sqlite3_column_int64(IntPtr stmt, int column);
    [DllImport(Library, CallingConvention = C)] private static extern IntPtr sqlite3_column_text(IntPtr stmt, int column);
    [DllImport(Library, CallingConvention = C)] private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int column);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_column_bytes(IntPtr stmt, int column);

    internal SqliteConnection(string path, bool readOnly = false)
    {
        int rc = sqlite3_open_v2(path, out handle, readOnly ? 1 : 6, IntPtr.Zero);
        try
        {
            Check(rc);
            Check(sqlite3_busy_timeout(handle, 6000));
            Run("PRAGMA trusted_schema=OFF");
            Run("PRAGMA foreign_keys=ON");
        }
        catch { Dispose(); throw; }
    }

    private void Check(int code)
    {
        if (code == 0) return;
        var message = handle == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(sqlite3_errmsg(handle));
        throw new IOException($"SQLite 数据库操作失败（{code}）：{message}");
    }

    internal Statement Prepare(string sql, params object[] values)
    {
        ObjectDisposedException.ThrowIf(handle == IntPtr.Zero, this);
        Check(sqlite3_prepare_v2(handle, sql, -1, out var stmt, IntPtr.Zero));
        var statement = new Statement(this, stmt);
        try
        {
            for (int i = 0; i < values.Length; ++i)
            {
                int rc = values[i] switch
                {
                    byte[] bytes => sqlite3_bind_blob(stmt, i + 1, bytes, bytes.Length, Transient),
                    Guid id => sqlite3_bind_blob(stmt, i + 1, id.ToByteArray(), 16, Transient),
                    int n => sqlite3_bind_int64(stmt, i + 1, n),
                    long n => sqlite3_bind_int64(stmt, i + 1, n),
                    _ => throw new ArgumentException("不支持该参数类型。")
                };
                Check(rc);
            }
            return statement;
        }
        catch { statement.Dispose(); throw; }
    }

    internal void Run(string sql, params object[] values)
    {
        using var stmt = Prepare(sql, values);
        while (stmt.Read()) { }
    }

    internal long Number(string sql)
    {
        using var stmt = Prepare(sql);
        if (!stmt.Read()) throw new InvalidDataException("数据库查询缺少结果。");
        return stmt.Number(0);
    }

    internal void InTransaction(Action action, bool readOnly = false)
    {
        Run(readOnly ? "BEGIN" : "BEGIN IMMEDIATE");
        try { action(); Run("COMMIT"); }
        catch
        {
            // SQLite can already have rolled back on a disk-full or I/O error.
            if (sqlite3_get_autocommit(handle) == 0) Run("ROLLBACK");
            throw;
        }
    }

    public void Dispose()
    {
        if (handle == IntPtr.Zero) return;
        sqlite3_close_v2(handle);
        handle = IntPtr.Zero;
    }

    internal sealed class Statement(SqliteConnection owner, IntPtr handle) : IDisposable
    {
        private IntPtr pointer = handle;
        internal bool Read()
        {
            int rc = sqlite3_step(pointer);
            if (rc == 100) return true;
            if (rc != 101) owner.Check(rc);
            return false;
        }
        internal long Number(int column) => sqlite3_column_int64(pointer, column);
        internal string Text(int column) => Marshal.PtrToStringUTF8(sqlite3_column_text(pointer, column)) ?? "";
        internal byte[] Bytes(int column)
        {
            var raw = sqlite3_column_blob(pointer, column);
            int length = sqlite3_column_bytes(pointer, column);
            if (raw == IntPtr.Zero || length == 0) throw new InvalidDataException("便签记录缺少加密数据。");
            var bytes = new byte[length];
            Marshal.Copy(raw, bytes, 0, length);
            return bytes;
        }
        public void Dispose()
        {
            if (pointer == IntPtr.Zero) return;
            sqlite3_finalize(pointer);
            pointer = IntPtr.Zero;
        }
    }
}
