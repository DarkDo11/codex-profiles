using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CodexProfileSwitcher
{
    // Windows ships SQLite. The backup API includes committed WAL pages without
    // copying an open database file or interrupting its writers.
    internal sealed class HistoryDatabase : IDisposable
    {
        private IntPtr database;
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close_v2(IntPtr db);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr argument, IntPtr error);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr statement, IntPtr tail);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr statement);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr statement);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_column_count(IntPtr statement);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_column_bytes(IntPtr statement, int column);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_backup_init(IntPtr destination, byte[] destinationName, IntPtr source, byte[] sourceName);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_backup_step(IntPtr backup, int pages);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_backup_finish(IntPtr backup);

        internal HistoryDatabase(string path, bool readOnly)
        {
            int result = sqlite3_open_v2(Utf8(Path.GetFullPath(path)), out database, readOnly ? 1 : 6, IntPtr.Zero);
            if (result != 0) { Dispose(); Fail(); }
            sqlite3_busy_timeout(database, 5000);
        }

        private static byte[] Utf8(string value) { return Encoding.UTF8.GetBytes(value + "\0"); }
        internal static string Literal(string value) { return "'" + value.Replace("'", "''") + "'"; }
        internal static string Identifier(string value) { return "\"" + value.Replace("\"", "\"\"") + "\""; }
        private static void Fail() { throw new IOException("Не удалось прочитать или объединить базу истории Codex. Исходные базы сохранены."); }

        internal void Execute(string sql)
        {
            if (sqlite3_exec(database, Utf8(sql), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0) Fail();
        }

        internal List<string[]> Query(string sql)
        {
            IntPtr statement;
            if (sqlite3_prepare_v2(database, Utf8(sql), -1, out statement, IntPtr.Zero) != 0) Fail();
            try
            {
                List<string[]> rows = new List<string[]>();
                int result;
                while ((result = sqlite3_step(statement)) == 100)
                {
                    string[] row = new string[sqlite3_column_count(statement)];
                    for (int i = 0; i < row.Length; i++)
                    {
                        IntPtr pointer = sqlite3_column_text(statement, i);
                        if (pointer == IntPtr.Zero) continue;
                        byte[] bytes = new byte[sqlite3_column_bytes(statement, i)];
                        Marshal.Copy(pointer, bytes, 0, bytes.Length);
                        row[i] = Encoding.UTF8.GetString(bytes);
                    }
                    rows.Add(row);
                }
                if (result != 101) Fail();
                return rows;
            }
            finally { sqlite3_finalize(statement); }
        }

        internal static void Snapshot(string source, string destination)
        {
            using (HistoryDatabase from = new HistoryDatabase(source, true))
            using (HistoryDatabase to = new HistoryDatabase(destination, false))
            {
                IntPtr backup = sqlite3_backup_init(to.database, Utf8("main"), from.database, Utf8("main"));
                if (backup == IntPtr.Zero) Fail();
                int result = 0;
                try
                {
                    DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                    do
                    {
                        result = sqlite3_backup_step(backup, -1);
                        if (result == 5 || result == 6) Thread.Sleep(25);
                    } while ((result == 5 || result == 6) && DateTime.UtcNow < deadline);
                }
                finally { if (sqlite3_backup_finish(backup) != 0) result = -1; }
                if (result != 101) Fail();
                if (to.Query("PRAGMA quick_check")[0][0] != "ok") Fail();
            }
        }

        public void Dispose()
        {
            if (database != IntPtr.Zero) { sqlite3_close_v2(database); database = IntPtr.Zero; }
        }
    }
}
