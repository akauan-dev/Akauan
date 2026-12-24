// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Pluma
{
    sealed class SavedLogin
    {
        public string Site { get; set; } = "";
        public string Origin { get; set; } = "";
        public string Realm { get; set; } = "";
        public string User { get; set; } = "";
        public string Password { get; set; } = "";
        public long Created { get; set; }
        public long LastUsed { get; set; }
    }

    /// <summary>
    /// Senhas salvas pelo motor (o mesmo gerenciador do Edge). O motor não oferece uma forma de listá-las, então o
    /// Akauan lê o arquivo dele (protegido com a conta do Windows) e mantém uma cópia própria, também protegida pela
    /// conta do Windows. Se a Microsoft mudar a proteção do arquivo, a cópia continua com tudo o que foi salvo até
    /// ali. Salvar e preencher senhas continua sendo trabalho do motor.
    /// </summary>
    static class Passwords
    {
        /// <summary>Lê um arquivo que o motor pode estar gravando na hora.</summary>
        static string ShareRead(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs, Encoding.UTF8))
                return r.ReadToEnd();
        }

        static void ShareCopy(string from, string to)
        {
            using (var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None))
                src.CopyTo(dst);
        }

        static string EngineDir => Path.Combine(Paths.Profile, "EBWebView");
        static string LoginData => Path.Combine(EngineDir, "Default", "Login Data");
        static string LocalState => Path.Combine(EngineDir, "Local State");
        static string MirrorFile => Path.Combine(Paths.Root, "senhas.bin");
        static string DeleteQueue => Path.Combine(Paths.Root, "senhas-apagar.bin");
        /// <summary>Até a 1.5.91, a fila ficava em texto aberto (site e usuário).</summary>
        static string OldQueue => Path.Combine(Paths.Root, "senhas-apagar.json");
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Pluma · cópia das senhas");

        sealed class Mirror
        {
            public List<SavedLogin> Logins { get; set; } = new List<SavedLogin>();
            public DateTime Updated { get; set; }
            /// <summary>Desde quando a leitura do arquivo do motor falha (null = funcionando).</summary>
            public DateTime? FailingSince { get; set; }
            public string FailReason { get; set; } = "";
        }

        static readonly object Gate = new object();
        static Mirror _mirror;

        // ------------------------------------------------------------------ Estado para a tela

        public static List<SavedLogin> Logins { get { lock (Gate) return Load().Logins.ToList(); } }
        public static DateTime Updated { get { lock (Gate) return Load().Updated; } }
        public static DateTime? FailingSince { get { lock (Gate) return Load().FailingSince; } }
        public static string FailReason { get { lock (Gate) return Load().FailReason; } }

        static Mirror Load()
        {
            if (_mirror != null) return _mirror;
            try
            {
                if (File.Exists(MirrorFile))
                {
                    var plain = ProtectedData.Unprotect(File.ReadAllBytes(MirrorFile), Entropy, DataProtectionScope.CurrentUser);
                    try { _mirror = Json.S.Deserialize<Mirror>(Encoding.UTF8.GetString(plain)); }
                    finally { Array.Clear(plain, 0, plain.Length); } // as senhas abertas não ficam soltas na memória
                }
            }
            catch (Exception ex) { Log.Write("Cópia das senhas ilegível: " + ex.Message); }
            return _mirror ?? (_mirror = new Mirror());
        }

        static void SaveMirror()
        {
            try
            {
                Directory.CreateDirectory(Paths.Root);
                var plain = Encoding.UTF8.GetBytes(Json.S.Serialize(_mirror));
                byte[] bytes;
                try { bytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser); }
                finally { Array.Clear(plain, 0, plain.Length); }
                AtomicFile.Write(MirrorFile, bytes);
            }
            catch (Exception ex) { Log.Write("Salvar cópia das senhas: " + ex.Message); }
        }

        // ------------------------------------------------------------------ Leitura do motor

        static string StampFile => Path.Combine(Paths.Root, "senhas.marca");

        /// <summary>Data e tamanho do arquivo do motor (não diz nada das senhas): mudou = alguma senha mudou.</summary>
        static string EngineStamp()
        {
            var sb = new StringBuilder();
            foreach (var f in new[] { LoginData, LoginData + "-wal" })
            {
                var fi = new FileInfo(f);
                sb.Append(fi.Exists ? fi.LastWriteTimeUtc.Ticks + ":" + fi.Length : "0").Append(';');
            }
            return sb.ToString();
        }

        /// <summary>
        /// Para a manutenção em segundo plano: só lê o motor se o arquivo dele mudou desde a última leitura. Sem
        /// mudança, custa 3 consultas de arquivo (nada de descriptografar, banco ou cópia). Depois solta a cópia da
        /// memória: as senhas não ficam em texto aberto na RAM enquanto você navega.
        /// </summary>
        public static void RefreshIfChanged()
        {
            try
            {
                var now = EngineStamp();
                string last = null;
                try { if (File.Exists(StampFile)) last = File.ReadAllText(StampFile); } catch { }
                if (now == last) return;
                Refresh();
            }
            catch (Exception ex) { Log.Write("Senhas (segundo plano): " + ex.Message); }
            finally { lock (Gate) if (!ScreenOpen) _mirror = null; }
        }

        /// <summary>A tela Senhas está aberta (a cópia fica na memória enquanto ela estiver).</summary>
        public static bool ScreenOpen;

        /// <summary>Tela fechada: solta a cópia da memória.</summary>
        public static void Release() { lock (Gate) { ScreenOpen = false; _mirror = null; } }

        /// <summary>
        /// Lê as senhas do motor e atualiza a cópia. Devolve true se a leitura funcionou. Sem senhas salvas (arquivo
        /// ainda não existe), também é sucesso.
        /// </summary>
        public static bool Refresh()
        {
            string stamp = null;
            try { stamp = EngineStamp(); } catch { }
            List<SavedLogin> fresh;
            string why = null;
            try { fresh = ReadEngine(); }
            catch (Exception ex) { fresh = null; why = ex.Message; }
            lock (Gate)
            {
                var m = Load();
                if (fresh != null)
                {
                    var pending = PendingDeletes();
                    m.Logins = fresh.Where(l => !pending.Any(p => Same(p, l))).ToList();
                    m.Updated = DateTime.Now;
                    m.FailingSince = null;
                    m.FailReason = "";
                }
                else
                {
                    if (m.FailingSince == null) m.FailingSince = DateTime.Now;
                    m.FailReason = why ?? "";
                    Log.Write("Senhas do motor ilegíveis (a cópia continua): " + why);
                }
                SaveMirror();
            }
            // Marca a leitura boa: a manutenção não relê enquanto o arquivo do motor não mudar.
            if (fresh != null && stamp != null)
                try { File.WriteAllText(StampFile, stamp); } catch { }
            return fresh != null;
        }

        static List<SavedLogin> ReadEngine()
        {
            var list = new List<SavedLogin>();
            if (!File.Exists(LoginData)) return list;
            var key = MasterKey();
            // Lê uma cópia: o motor mantém o arquivo aberto.
            var tmp = Path.Combine(Path.GetTempPath(), "pluma-senhas-" + Guid.NewGuid().ToString("N"));
            try
            {
                // Cópia que aceita o arquivo aberto pelo motor (File.Copy recusaria com o cofre sendo gravado).
                ShareCopy(LoginData, tmp);
                if (File.Exists(LoginData + "-wal")) ShareCopy(LoginData + "-wal", tmp + "-wal");
                using (var db = Db.Open(tmp, false))
                using (var st = db.Prepare("SELECT origin_url, signon_realm, username_value, password_value, date_created, date_last_used FROM logins WHERE blacklisted_by_user = 0"))
                {
                    int failed = 0;
                    while (st.Step())
                    {
                        var blob = st.Blob(3);
                        string pass;
                        try { pass = Decrypt(blob, key); }
                        catch { failed++; continue; }
                        var origin = st.Text(0) ?? "";
                        var realm = st.Text(1) ?? "";
                        list.Add(new SavedLogin
                        {
                            Origin = origin, Realm = realm, User = st.Text(2) ?? "", Password = pass,
                            Site = SiteOf(origin, realm), Created = st.Long(4), LastUsed = st.Long(5),
                        });
                    }
                    // Nenhuma das senhas abriu: a proteção mudou (melhor manter a cópia do que trocá-la por nada).
                    if (failed > 0 && list.Count == 0) throw new InvalidDataException(L.T("o motor passou a proteger as senhas de outro jeito"));
                    if (failed > 0) Log.Write("Senhas: " + failed + " não puderam ser abertas");
                }
            }
            finally
            {
                if (key != null) Array.Clear(key, 0, key.Length); // a chave do cofre não fica solta na memória
                foreach (var f in new[] { tmp, tmp + "-wal", tmp + "-shm", tmp + "-journal" })
                    try { if (File.Exists(f)) File.Delete(f); } catch { }
            }
            return list.OrderBy(l => l.Site, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.User).ToList();
        }

        static string SiteOf(string origin, string realm)
        {
            var host = Url.Host(origin.Length > 0 ? origin : realm);
            if (host.Length == 0) return realm.Length > 0 ? realm : origin;
            return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host.Substring(4) : host;
        }

        /// <summary>Chave das senhas (no arquivo "Local State", protegida pela conta do Windows).</summary>
        static byte[] MasterKey()
        {
            if (!File.Exists(LocalState)) return null;
            var state = Json.S.DeserializeObject(ShareRead(LocalState)) as Dictionary<string, object>;
            var os = state != null && state.TryGetValue("os_crypt", out var o) ? o as Dictionary<string, object> : null;
            var enc = os != null && os.TryGetValue("encrypted_key", out var e) ? e as string : null;
            if (string.IsNullOrEmpty(enc)) return null;
            var raw = Convert.FromBase64String(enc);
            if (raw.Length < 5 || Encoding.ASCII.GetString(raw, 0, 5) != "DPAPI") throw new InvalidDataException(L.T("chave do motor num formato novo"));
            return ProtectedData.Unprotect(raw.Skip(5).ToArray(), null, DataProtectionScope.CurrentUser);
        }

        /// <summary>"v10"/"v11" + AES-256-GCM (formato do Chromium desde 2020); sem prefixo, DPAPI direto (antigo).</summary>
        public static string Decrypt(byte[] blob, byte[] key)
        {
            if (blob == null || blob.Length == 0) return "";
            if (blob.Length > 3 && blob[0] == 'v' && blob[1] == '1' && (blob[2] == '0' || blob[2] == '1'))
            {
                if (key == null) throw new InvalidDataException(L.T("sem chave"));
                const int nonceLen = 12, tagLen = 16;
                if (blob.Length < 3 + nonceLen + tagLen) throw new InvalidDataException(L.T("senha curta demais"));
                var nonce = new byte[nonceLen];
                Buffer.BlockCopy(blob, 3, nonce, 0, nonceLen);
                int ctLen = blob.Length - 3 - nonceLen - tagLen;
                var ct = new byte[ctLen];
                Buffer.BlockCopy(blob, 3 + nonceLen, ct, 0, ctLen);
                var tag = new byte[tagLen];
                Buffer.BlockCopy(blob, blob.Length - tagLen, tag, 0, tagLen);
                return Encoding.UTF8.GetString(AesGcm.Decrypt(key, nonce, ct, tag));
            }
            if (blob[0] == 'v') throw new InvalidDataException(L.T("formato de senha desconhecido (") + Encoding.ASCII.GetString(blob, 0, Math.Min(3, blob.Length)) + ")");
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser));
        }

        // ------------------------------------------------------------------ Apagar (vale na próxima abertura)

        sealed class DeleteItem { public string Origin { get; set; } public string Realm { get; set; } public string User { get; set; } }

        static bool Same(DeleteItem d, SavedLogin l) => d.Origin == l.Origin && d.Realm == l.Realm && d.User == l.User;

        static List<DeleteItem> PendingDeletes()
        {
            var q = new List<DeleteItem>();
            void Add(string json) { var l = Json.S.Deserialize<List<DeleteItem>>(json); if (l != null) q.AddRange(l); }
            try { if (File.Exists(OldQueue)) Add(File.ReadAllText(OldQueue)); } catch { }
            try { if (File.Exists(DeleteQueue)) Add(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(DeleteQueue), Entropy, DataProtectionScope.CurrentUser))); } catch { }
            return q;
        }

        /// <summary>Sai da tela e da cópia na hora; do motor, na próxima abertura (ele trava o arquivo enquanto roda).</summary>
        public static void Delete(SavedLogin l)
        {
            lock (Gate)
            {
                var q = PendingDeletes();
                q.Add(new DeleteItem { Origin = l.Origin, Realm = l.Realm, User = l.User });
                // Protegida pela conta do Windows, como a cópia das senhas: diz em que sites você tinha conta, e com que nome.
                try
                {
                    AtomicFile.Write(DeleteQueue, ProtectedData.Protect(Encoding.UTF8.GetBytes(Json.S.Serialize(q)), Entropy, DataProtectionScope.CurrentUser));
                    File.Delete(OldQueue);
                }
                catch (Exception ex) { Log.Write("Apagar senha: " + ex.Message); }
                var m = Load();
                m.Logins.RemoveAll(x => x.Origin == l.Origin && x.Realm == l.Realm && x.User == l.User);
                SaveMirror();
            }
        }

        /// <summary>Na abertura, antes do motor: apaga do arquivo dele as senhas pedidas. Nada a fazer = 1 teste de arquivo.</summary>
        /// <summary>Há senhas apagadas esperando o motor fechar? (Só pergunta pelos arquivos; ver EngineBoot.)</summary>
        public static bool HasQueue(string root) => File.Exists(root + "\\senhas-apagar.bin") || File.Exists(root + "\\senhas-apagar.json");

        public static void ApplyDeletesOnStartup()
        {
            // O trabalho fica num método à parte: sem nada a apagar, a abertura nem compila o código do banco.
            if (File.Exists(DeleteQueue) || File.Exists(OldQueue)) ApplyDeletes();
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void ApplyDeletes()
        {
            try
            {
                var q = PendingDeletes();
                if (q.Count > 0 && File.Exists(LoginData))
                    using (var db = Db.Open(LoginData, false))
                    {
                        db.Exec("PRAGMA foreign_keys = ON"); // anotações e alertas da senha saem junto
                        db.Exec("PRAGMA secure_delete = ON"); // e o que saiu não continua legível dentro do arquivo
                        using (var st = db.Prepare("DELETE FROM logins WHERE origin_url = ? AND signon_realm = ? AND username_value = ?"))
                            foreach (var d in q)
                            {
                                st.Reset();
                                st.Bind(1, d.Origin ?? "").Bind(2, d.Realm ?? "").Bind(3, d.User ?? "");
                                st.Step();
                            }
                        // Refaz o arquivo (é pequeno): restos em páginas já divididas o "secure_delete" não alcança.
                        try { db.Exec("VACUUM"); db.Exec("PRAGMA wal_checkpoint(TRUNCATE)"); } catch (Exception ex) { Log.Write("Apagar senhas (arquivo): " + ex.Message); }
                    }
                File.Delete(DeleteQueue);
                File.Delete(OldQueue);
                Log.Write("Senhas apagadas do motor: " + q.Count);
            }
            catch (Exception ex) { Log.Write("Apagar senhas do motor: " + ex.Message); }
        }

        // ------------------------------------------------------------------ Exportar

        /// <summary>CSV no formato do Chrome e do Edge (name,url,username,password,note): o Bitwarden e o Edge importam.</summary>
        public static void Export(string path, IEnumerable<SavedLogin> logins)
        {
            string Q(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
            var sb = new StringBuilder("name,url,username,password,note\r\n");
            foreach (var l in logins)
                sb.Append(Q(l.Site)).Append(',').Append(Q(l.Origin.Length > 0 ? l.Origin : l.Realm)).Append(',')
                  .Append(Q(l.User)).Append(',').Append(Q(l.Password)).Append(",\r\n");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
    }

    /// <summary>
    /// AES-GCM só para abrir (o .NET Framework 4.8 não tem): contador AES + GHASH para conferir a etiqueta. Uma
    /// senha errada ou um arquivo adulterado dá erro em vez de texto sem sentido.
    /// </summary>
    static class AesGcm
    {
        public static byte[] Decrypt(byte[] key, byte[] nonce, byte[] ct, byte[] tag)
        {
            using (var aes = new AesManaged { Key = key, Mode = CipherMode.ECB, Padding = PaddingMode.None })
            using (var enc = aes.CreateEncryptor())
            {
                byte[] Block(byte[] b) { var o = new byte[16]; enc.TransformBlock(b, 0, 16, o, 0); return o; }
                var h = Block(new byte[16]);
                var j0 = new byte[16];
                if (nonce.Length == 12) { Buffer.BlockCopy(nonce, 0, j0, 0, 12); j0[15] = 1; }
                else j0 = GHash(h, new byte[0], nonce);

                // Etiqueta: GHASH(texto cifrado) xor E(J0).
                var s = GHash(h, new byte[0], ct);
                var ej0 = Block(j0);
                int diff = 0;
                for (int i = 0; i < 16; i++) diff |= (s[i] ^ ej0[i]) ^ tag[i];
                if (diff != 0) throw new CryptographicException("etiqueta não confere");

                var outp = new byte[ct.Length];
                var ctr = (byte[])j0.Clone();
                for (int off = 0; off < ct.Length; off += 16)
                {
                    Inc32(ctr);
                    var ks = Block(ctr);
                    int n = Math.Min(16, ct.Length - off);
                    for (int i = 0; i < n; i++) outp[off + i] = (byte)(ct[off + i] ^ ks[i]);
                }
                return outp;
            }
        }

        static void Inc32(byte[] c)
        {
            for (int i = 15; i >= 12; i--) if (++c[i] != 0) break;
        }

        static byte[] GHash(byte[] h, byte[] aad, byte[] data)
        {
            var y = new byte[16];
            void Absorb(byte[] src)
            {
                for (int off = 0; off < src.Length; off += 16)
                {
                    int n = Math.Min(16, src.Length - off);
                    for (int i = 0; i < n; i++) y[i] ^= src[off + i];
                    y = Mul(y, h);
                }
            }
            Absorb(aad);
            Absorb(data);
            var len = new byte[16];
            ulong a = (ulong)aad.Length * 8, d = (ulong)data.Length * 8;
            for (int i = 0; i < 8; i++) { len[7 - i] = (byte)(a >> (8 * i)); len[15 - i] = (byte)(d >> (8 * i)); }
            for (int i = 0; i < 16; i++) y[i] ^= len[i];
            return Mul(y, h);
        }

        /// <summary>Multiplicação em GF(2^128) com o polinômio do GCM.</summary>
        static byte[] Mul(byte[] x, byte[] y)
        {
            var z = new byte[16];
            var v = (byte[])y.Clone();
            for (int i = 0; i < 128; i++)
            {
                if ((x[i >> 3] & (0x80 >> (i & 7))) != 0)
                    for (int k = 0; k < 16; k++) z[k] ^= v[k];
                bool lsb = (v[15] & 1) != 0;
                for (int k = 15; k > 0; k--) v[k] = (byte)((v[k] >> 1) | (v[k - 1] << 7));
                v[0] >>= 1;
                if (lsb) v[0] ^= 0xe1;
            }
            return z;
        }
    }
}
