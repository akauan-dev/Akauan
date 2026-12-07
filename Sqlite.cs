// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Pluma
{
    /// <summary>
    /// Acesso mínimo ao SQLite que já vem no Windows 10/11 (winsqlite3.dll, em System32).
    /// Nada é instalado junto com o Akauan para isso.
    /// </summary>
    static class Sqlite
    {
        const string Lib = "winsqlite3";
        public const int OK = 0, ROW = 100, DONE = 101;
        public const int OPEN_READONLY = 0x1, OPEN_READWRITE = 0x2, OPEN_CREATE = 0x4, OPEN_FULLMUTEX = 0x10000;
        static readonly IntPtr Transient = new IntPtr(-1);

        [DllImport(Lib)] public static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Lib)] public static extern int sqlite3_close_v2(IntPtr db);
        [DllImport(Lib)] public static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr err);
        [DllImport(Lib)] public static extern void sqlite3_free(IntPtr p);
        [DllImport(Lib)] public static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr stmt, IntPtr tail);
        [DllImport(Lib)] public static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Lib)] public static extern int sqlite3_reset(IntPtr stmt);
        [DllImport(Lib)] public static extern int sqlite3_clear_bindings(IntPtr stmt);
        [DllImport(Lib)] public static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Lib)] public static extern int sqlite3_bind_text(IntPtr stmt, int i, byte[] text, int n, IntPtr destructor);
        [DllImport(Lib)] public static extern int sqlite3_bind_int64(IntPtr stmt, int i, long v);
        [DllImport(Lib)] public static extern int sqlite3_bind_null(IntPtr stmt, int i);
        [DllImport(Lib)] public static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
        [DllImport(Lib)] public static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);
        [DllImport(Lib)] public static extern int sqlite3_column_bytes(IntPtr stmt, int col);
        [DllImport(Lib)] public static extern long sqlite3_column_int64(IntPtr stmt, int col);
        [DllImport(Lib)] public static extern int sqlite3_column_type(IntPtr stmt, int col);
        [DllImport(Lib)] public static extern IntPtr sqlite3_errmsg(IntPtr db);

        public static byte[] Z(string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            Array.Resize(ref b, b.Length + 1);
            return b;
        }

        [ThreadStatic] static byte[] _utf8Buf;

        public static string Utf8(IntPtr p, int n)
        {
            if (p == IntPtr.Zero || n <= 0) return n == 0 && p != IntPtr.Zero ? "" : null;
            // Um vetor só por thread, reaproveitado: ler o histórico eram 120 mil vetores descartáveis.
            // (Texto enorme, acima de 64 KB, usa um vetor próprio: não fica preso na memória.)
            var buf = _utf8Buf;
            if (n > 65536) buf = new byte[n];
            else if (buf == null || buf.Length < n) _utf8Buf = buf = new byte[Math.Max(n, 512)];
            Marshal.Copy(p, buf, 0, n);
            return Encoding.UTF8.GetString(buf, 0, n);
        }

        public static void Bind(IntPtr stmt, int i, string s)
        {
            if (s == null) { sqlite3_bind_null(stmt, i); return; }
            var b = Encoding.UTF8.GetBytes(s);
            sqlite3_bind_text(stmt, i, b, b.Length, Transient);
        }
    }

    sealed class Db : IDisposable
    {
        IntPtr _h;

        Db(IntPtr h) { _h = h; }

        public static Db Open(string path, bool readOnly)
        {
            int flags = (readOnly ? Sqlite.OPEN_READONLY : Sqlite.OPEN_READWRITE | Sqlite.OPEN_CREATE) | Sqlite.OPEN_FULLMUTEX;
            int rc = Sqlite.sqlite3_open_v2(Sqlite.Z(path), out var h, flags, IntPtr.Zero);
            if (rc != Sqlite.OK)
            {
                var msg = h != IntPtr.Zero ? Marshal.PtrToStringAnsi(Sqlite.sqlite3_errmsg(h)) : "código " + rc;
                if (h != IntPtr.Zero) Sqlite.sqlite3_close_v2(h);
                throw new InvalidOperationException("Não foi possível abrir " + path + ": " + msg);
            }
            return new Db(h);
        }

        public void Exec(string sql)
        {
            int rc = Sqlite.sqlite3_exec(_h, Sqlite.Z(sql), IntPtr.Zero, IntPtr.Zero, out var err);
            if (rc != Sqlite.OK)
            {
                var msg = err != IntPtr.Zero ? Marshal.PtrToStringAnsi(err) : "código " + rc;
                if (err != IntPtr.Zero) Sqlite.sqlite3_free(err);
                throw new InvalidOperationException(msg);
            }
        }

        public Stmt Prepare(string sql)
        {
            var b = Sqlite.Z(sql);
            int rc = Sqlite.sqlite3_prepare_v2(_h, b, b.Length, out var s, IntPtr.Zero);
            if (rc != Sqlite.OK) throw new InvalidOperationException(Marshal.PtrToStringAnsi(Sqlite.sqlite3_errmsg(_h)));
            return new Stmt(s);
        }

        public void Dispose()
        {
            if (_h != IntPtr.Zero) { Sqlite.sqlite3_close_v2(_h); _h = IntPtr.Zero; }
        }
    }

    sealed class Stmt : IDisposable
    {
        IntPtr _h;
        public Stmt(IntPtr h) { _h = h; }

        public bool Step()
        {
            int rc = Sqlite.sqlite3_step(_h);
            if (rc == Sqlite.ROW) return true;
            if (rc == Sqlite.DONE) return false;
            throw new InvalidOperationException("SQLite: código " + rc);
        }

        public void Reset() { Sqlite.sqlite3_reset(_h); Sqlite.sqlite3_clear_bindings(_h); }
        public Stmt Bind(int i, string s) { Sqlite.Bind(_h, i, s); return this; }
        public Stmt Bind(int i, long v) { Sqlite.sqlite3_bind_int64(_h, i, v); return this; }

        public string Text(int col)
        {
            var p = Sqlite.sqlite3_column_text(_h, col);
            int n = Sqlite.sqlite3_column_bytes(_h, col);
            return Sqlite.Utf8(p, n);
        }

        public byte[] Blob(int col)
        {
            var p = Sqlite.sqlite3_column_blob(_h, col);
            int n = Sqlite.sqlite3_column_bytes(_h, col);
            if (p == IntPtr.Zero || n <= 0) return null;
            var b = new byte[n];
            Marshal.Copy(p, b, 0, n);
            return b;
        }

        public long Long(int col) => Sqlite.sqlite3_column_int64(_h, col);

        public void Dispose()
        {
            if (_h != IntPtr.Zero) { Sqlite.sqlite3_finalize(_h); _h = IntPtr.Zero; }
        }
    }
}
