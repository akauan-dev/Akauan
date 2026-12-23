// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Pluma
{
    /// <summary>Uma extensão instalada pela pessoa (a de bloqueio do próprio Akauan não entra aqui).</summary>
    sealed class ExtRecord
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Version { get; set; } = "";
        /// <summary>"chrome" (Chrome Web Store) ou "edge" (Complementos do Edge).</summary>
        public string Store { get; set; } = "chrome";
        /// <summary>Página da janelinha do botão (action.default_popup), relativa à extensão.</summary>
        public string Popup { get; set; } = "";
        /// <summary>Página de opções, relativa à extensão.</summary>
        public string Options { get; set; } = "";
        /// <summary>Ícone do botão (PNG da extensão, relativo à pasta dela).</summary>
        public string Icon { get; set; } = "";
        /// <summary>Botão fora da barra ("Ocultar extensão"): fica no menu da peça de quebra-cabeça.</summary>
        public bool Hidden { get; set; }
        /// <summary>Instalada com o motor sem suporte a extensões: entra no motor na próxima abertura.</summary>
        public bool Pending { get; set; }
        /// <summary>Versão nova já baixada (pasta ".nova"), aplicada na próxima abertura.</summary>
        public string UpdateReady { get; set; } = "";
        /// <summary>Versão nova já baixada que pede mais acesso do que a atual: só entra se você aceitar.</summary>
        public string UpdateAsk { get; set; } = "";
        /// <summary>Versão que você recusou: não pergunta de novo (dá para mudar de ideia na janela Extensões).</summary>
        public string UpdateNo { get; set; } = "";
        public DateTime LastCheck { get; set; }
        /// <summary>Permissões opcionais que a extensão pediu durante o uso e você aceitou.</summary>
        public List<string> Granted { get; set; } = new List<string>();
        /// <summary>Versão do ajuste aplicado à pasta (ExtPatch.Version).</summary>
        public int PatchVersion { get; set; }
    }

    /// <summary>
    /// Extensões da Chrome Web Store (e dos Complementos do Edge) instaladas no motor. O motor do WebView2 só
    /// aceita extensões já descompactadas: o Akauan baixa o pacote da loja (o mesmo endereço que o Chrome usa),
    /// confere que é mesmo a extensão pedida, descompacta numa pasta própria e entrega ao motor. A chave pública
    /// do pacote vai para o manifest, para a extensão manter o mesmo identificador da loja (e os dados dela).
    /// </summary>
    static class Extensions
    {
        // Propriedade, não campo: na abertura, ApplyPendingOnStartup só testa um arquivo, e a classe não chega a se
        // preparar (antes, só olhar a pasta criava o cliente de rede e as expressões das lojas, antes do motor ligar).
        public static string Root => Path.Combine(Paths.Root, "extensoes");
        /// <summary>Existe quando não há nada pendente nas pastas (Save o apaga: a abertura seguinte confere).</summary>
        static string UpToDateFile => Path.Combine(Root, "em-dia-" + ExtPatch.Version); // ajuste novo: confere tudo de novo
        static string ListFile => Path.Combine(Root, "lista.json");
        public static string Folder(string id) => Path.Combine(Root, id);
        internal static string NewFolder(string id) => Path.Combine(Root, id + ".nova");

        static readonly Lazy<HttpClient> LazyHttp = new Lazy<HttpClient>(CreateHttp);
        static HttpClient Http => LazyHttp.Value;
        static HttpClient CreateHttp()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(90), MaxResponseContentBufferSize = 100L * 1024 * 1024 };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36 Akauan");
            return h;
        }

        // ------------------------------------------------------------------ Lista

        static List<ExtRecord> _list;
        public static List<ExtRecord> List
        {
            get
            {
                if (_list != null) return _list;
                try { _list = File.Exists(ListFile) ? Json.S.Deserialize<List<ExtRecord>>(File.ReadAllText(ListFile)) : null; }
                catch (Exception ex) { Log.Write("Lista de extensões ilegível: " + ex.Message); }
                return _list ?? (_list = new List<ExtRecord>());
            }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Root);
                try { File.Delete(UpToDateFile); } catch { } // lista mudou: a próxima abertura confere as pastas
                AtomicFile.Write(ListFile, Json.S.Serialize(List));
            }
            catch (Exception ex) { Log.Write("Salvar lista de extensões: " + ex.Message); }
        }

        public static ExtRecord Find(string id) => List.FirstOrDefault(x => x.Id == id);

        // ------------------------------------------------------------------ Endereços das lojas

        static readonly Regex ChromeDetail = new Regex(@"^https?://(chromewebstore\.google\.com/detail/(?:[^/?#]+/)?|chrome\.google\.com/webstore/detail/(?:[^/?#]+/)?)([a-p]{32})(?:[/?#]|$)", RegexOptions.IgnoreCase);
        static readonly Regex EdgeDetail = new Regex(@"^https?://microsoftedge\.microsoft\.com/addons/detail/(?:[^/?#]+/)?([a-p]{32})(?:[/?#]|$)", RegexOptions.IgnoreCase);
        static readonly Regex BareId = new Regex(@"^[a-p]{32}$");

        /// <summary>Página de uma extensão na loja (ou o próprio identificador): devolve (id, loja), ou null.</summary>
        public static (string id, string store)? Parse(string text)
        {
            var s = (text ?? "").Trim();
            if (BareId.IsMatch(s)) return (s, "chrome");
            var m = ChromeDetail.Match(s);
            if (m.Success) return (m.Groups[2].Value.ToLowerInvariant(), "chrome");
            m = EdgeDetail.Match(s);
            if (m.Success) return (m.Groups[1].Value.ToLowerInvariant(), "edge");
            return null;
        }

        /// <summary>Versão do motor no formato que as lojas pedem ("157.0.4341.42").</summary>
        public static string ProdVersion(string engineVersion)
        {
            var m = Regex.Match(engineVersion ?? "", @"\d+(\.\d+){1,3}");
            return m.Success ? m.Value : "150.0.0.0";
        }

        static string CrxUrl(string id, string store, string prod) => store == "edge"
            ? "https://edge.microsoft.com/extensionwebstorebase/v1/crx?response=redirect&prod=chromiumcrx&prodchannel=&x=id%3D" + id + "%26installsource%3Dondemand%26uc"
            : "https://clients2.google.com/service/update2/crx?response=redirect&prodversion=" + prod + "&acceptformat=crx3&x=id%3D" + id + "%26uc";

        static string UpdateCheckUrl(ExtRecord r, string prod) => r.Store == "edge"
            ? "https://edge.microsoft.com/extensionwebstorebase/v1/crx?response=updatecheck&prod=chromiumcrx&prodchannel=&x=id%3D" + r.Id + "%26v%3D" + Uri.EscapeDataString(r.Version) + "%26uc"
            : "https://clients2.google.com/service/update2/crx?response=updatecheck&prodversion=" + prod + "&acceptformat=crx3&x=id%3D" + r.Id + "%26v%3D" + Uri.EscapeDataString(r.Version) + "%26uc";

        public static string StorePage(ExtRecord r) => r.Store == "edge"
            ? "https://microsoftedge.microsoft.com/addons/detail/" + r.Id
            : "https://chromewebstore.google.com/detail/" + r.Id;

        // ------------------------------------------------------------------ Baixar e descompactar

        /// <summary>Baixa o pacote da loja e descompacta em "folder" (que é apagada antes). Devolve o registro.</summary>
        public static async Task<ExtRecord> DownloadAsync(string id, string store, string prod, string folder, List<string> granted = null)
        {
            byte[] crx;
            using (var resp = await Http.GetAsync(CrxUrl(id, store, prod)).ConfigureAwait(false))
            {
                if ((int)resp.StatusCode == 204 || (int)resp.StatusCode == 404)
                    throw new InvalidOperationException(L.T("a loja não tem essa extensão para este navegador"));
                resp.EnsureSuccessStatusCode();
                crx = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
            if (crx.Length == 0) throw new InvalidOperationException(L.T("a loja não entregou o pacote (a extensão pode ter sido retirada)"));
            return Unpack(crx, id, store, folder, granted);
        }

        /// <summary>
        /// Lê o pacote CRX (versão 2 ou 3), confere que o identificador dele é o pedido, descompacta e grava a
        /// chave pública no manifest (o motor calcula o identificador a partir dela).
        /// </summary>
        public static ExtRecord Unpack(byte[] crx, string expectedId, string store, string folder, List<string> granted = null)
        {
            if (crx.Length < 16 || crx[0] != 'C' || crx[1] != 'r' || crx[2] != '2' || crx[3] != '4')
                throw new InvalidDataException(L.T("o arquivo baixado não é um pacote de extensão"));
            int version = BitConverter.ToInt32(crx, 4);
            byte[] publicKey = null;
            int zipStart;
            if (version == 3)
            {
                int headerLen = BitConverter.ToInt32(crx, 8);
                if (headerLen < 0 || 12 + headerLen > crx.Length) throw new InvalidDataException(L.T("pacote corrompido"));
                zipStart = 12 + headerLen;
                // Assinatura: a chave da própria extensão precisa ter assinado o cabeçalho e o conteúdo inteiro.
                // Sem isso, alguém no caminho da rede poderia trocar o conteúdo e manter a chave verdadeira.
                publicKey = Crx3Verified(crx, 12, headerLen, zipStart);
                if (publicKey == null) throw new InvalidDataException(L.T("a assinatura do pacote não confere"));
            }
            // CRX2 (assinatura com SHA-1, abandonado pelo Chromium): não é mais aceito. As duas lojas entregam CRX3, e o
            // pedido à loja do Chrome agora aceita só CRX3.
            else if (version == 2) throw new InvalidDataException(L.T("pacote no formato antigo (CRX2), que não é mais aceito"));
            else throw new InvalidDataException(L.T("formato de pacote desconhecido (") + version + ")");

            if (publicKey == null) throw new InvalidDataException(L.T("o pacote não traz a chave da extensão"));
            using (var sha = SHA256.Create())
            {
                var idFromKey = IdOf(sha.ComputeHash(publicKey).Take(16).ToArray());
                if (idFromKey != expectedId) throw new InvalidDataException(L.T("o pacote não é da extensão pedida"));
            }

            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using (var ms = new MemoryStream(crx, zipStart, crx.Length - zipStart))
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                long total = 0;
                foreach (var e in zip.Entries)
                {
                    var name = e.FullName.Replace('/', Path.DirectorySeparatorChar);
                    var dest = Path.GetFullPath(Path.Combine(folder, name));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // "../" no pacote: ignora
                    if (name.EndsWith(Path.DirectorySeparatorChar.ToString())) { Directory.CreateDirectory(dest); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    // Conta os bytes que saem de verdade (o tamanho escrito no pacote pode mentir: "bomba" de zip).
                    using (var src = e.Open())
                    using (var dst = File.Create(dest))
                    {
                        var buf = new byte[81920];
                        int n;
                        while ((n = src.Read(buf, 0, buf.Length)) > 0)
                        {
                            total += n;
                            if (total > 300L * 1024 * 1024) throw new InvalidDataException(L.T("pacote grande demais"));
                            dst.Write(buf, 0, n);
                        }
                    }
                }
            }

            var manifestPath = Path.Combine(folder, "manifest.json");
            if (!File.Exists(manifestPath)) throw new InvalidDataException(L.T("o pacote não tem manifest.json"));
            var text = File.ReadAllText(manifestPath, Encoding.UTF8);
            var rec = ReadManifest(text, folder);
            rec.Id = expectedId;
            rec.Store = store;
            // Chave pública no manifest: o motor dá à extensão o mesmo identificador da loja.
            // Sempre a que assinou o pacote: um manifest com outra chave faria a extensão entrar com a identidade de outra
            // (a da ponte do Akauan, por exemplo).
            {
                var key = Convert.ToBase64String(publicKey);
                Dictionary<string, object> m = null;
                try { m = Json.S.DeserializeObject(StripComments(text)) as Dictionary<string, object>; } catch { }
                if (m == null) throw new InvalidDataException("manifest.json inválido");
                if (!(m.TryGetValue("key", out var k0) && k0 as string == key))
                {
                    m["key"] = key;
                    File.WriteAllText(manifestPath, Json.S.Serialize(m), new UTF8Encoding(false));
                }
            }
            // O pacote não pode trazer o arquivo em que o Akauan guarda o manifest da loja: o ajuste (ExtPatch.Apply) parte dele,
            // e um plantado valeria no lugar do conferido acima, com outras permissões e até a identidade da ponte.
            File.Delete(Path.Combine(folder, ExtPatch.Original));
            // A pasta "_metadata" (assinaturas da loja) confere arquivos que o Akauan acabou de mudar: sai.
            try { var meta = Path.Combine(folder, "_metadata"); if (Directory.Exists(meta)) Directory.Delete(meta, true); } catch { }
            Patch(rec, folder, granted);
            return rec;
        }

        /// <summary>Põe o tradutor de funções do Chrome na pasta (ExtPatch.cs). Sem ele, a extensão roda só com o que o motor tem.</summary>
        static void Patch(ExtRecord rec, string folder, List<string> granted)
        {
            try { ExtPatch.Apply(folder, granted); }
            catch (Exception ex) { Log.Write("Ajustar a extensão " + rec.Name + ": " + ex.Message); }
            rec.PatchVersion = ExtPatch.Version; // mesmo com erro: não tenta de novo a cada abertura
        }

        /// <summary>
        /// Última conferência antes de entregar a pasta ao motor: a chave do manifest é a da extensão instalada? É dela que sai
        /// o identificador, e com ele as permissões e a confiança do Akauan.
        /// </summary>
        public static void CheckIdentity(string folder, string id)
        {
            var m = Json.S.DeserializeObject(StripComments(File.ReadAllText(Path.Combine(folder, "manifest.json"), Encoding.UTF8))) as Dictionary<string, object>;
            string got = "";
            try { using (var sha = SHA256.Create()) got = IdOf(sha.ComputeHash(Convert.FromBase64String(m["key"] as string)).Take(16).ToArray()); } catch { }
            if (got != id || id == ExtPatch.BridgeId) throw new InvalidDataException(L.T("o pacote não é da extensão pedida"));
        }

        /// <summary>Registro de uma extensão que já está numa pasta (a do teste de compatibilidade).</summary>
        public static ExtRecord FromFolder(string folder, string id, string store)
        {
            var rec = ReadManifest(File.ReadAllText(Path.Combine(folder, "manifest.json"), Encoding.UTF8), folder);
            rec.Id = id; rec.Store = store;
            Patch(rec, folder, null);
            return rec;
        }

        /// <summary>Identificador da extensão a partir dos 16 bytes do resumo da chave ("a" a "p").</summary>
        public static string IdOf(byte[] b16)
        {
            var sb = new StringBuilder(32);
            foreach (var b in b16) { sb.Append((char)('a' + (b >> 4))); sb.Append((char)('a' + (b & 15))); }
            return sb.ToString();
        }

        /// <summary>
        /// Cabeçalho CRX3 (protobuf). Devolve a chave pública da extensão só se ela (a que dá o identificador assinado,
        /// crx_id) tiver assinado "CRX3 SignedData\0" + tamanho + cabeçalho assinado + o zip inteiro. Senão, null.
        /// </summary>
        static byte[] Crx3Verified(byte[] buf, int start, int len, int zipStart)
        {
            var proofs = new List<(byte[] key, byte[] sig, bool ec)>();
            byte[] signedData = null;
            foreach (var (field, data) in Proto(buf, start, len))
            {
                if (field == 2 || field == 3) // sha256_with_rsa / sha256_with_ecdsa: AsymmetricKeyProof { public_key = 1; signature = 2 }
                {
                    byte[] k = null, sg = null;
                    foreach (var (f2, d2) in Proto(data, 0, data.Length)) { if (f2 == 1) k = d2; else if (f2 == 2) sg = d2; }
                    if (k != null && sg != null) proofs.Add((k, sg, field == 3));
                }
                if (field == 10000) signedData = data; // SignedData { crx_id = 1 }
            }
            if (signedData == null) return null;
            byte[] crxId = null;
            foreach (var (f2, d2) in Proto(signedData, 0, signedData.Length)) if (f2 == 1) crxId = d2;
            if (crxId == null || crxId.Length != 16) return null;
            byte[] digest;
            using (var sha = SHA256.Create())
            {
                var prefix = Encoding.ASCII.GetBytes("CRX3 SignedData\0");
                var size = BitConverter.GetBytes(signedData.Length); // little-endian (Windows)
                sha.TransformBlock(prefix, 0, prefix.Length, null, 0);
                sha.TransformBlock(size, 0, 4, null, 0);
                sha.TransformBlock(signedData, 0, signedData.Length, null, 0);
                sha.TransformFinalBlock(buf, zipStart, buf.Length - zipStart);
                digest = sha.Hash;
            }
            using (var sha = SHA256.Create())
                foreach (var p in proofs)
                {
                    if (!sha.ComputeHash(p.key).Take(16).SequenceEqual(crxId)) continue; // só a chave da própria extensão
                    bool ok = p.ec ? EcVerify(p.key, digest, p.sig) : RsaVerify(p.key, digest, p.sig, HashAlgorithmName.SHA256);
                    if (ok) return p.key;
                }
            return null;
        }

        // ------------------------------------------------------------------ Chaves (DER)

        /// <summary>Um elemento DER: devolve a etiqueta e onde o conteúdo começa e termina.</summary>
        static bool Der(byte[] b, ref int p, int end, out byte tag, out int cs, out int ce)
        {
            tag = 0; cs = ce = 0;
            if (p + 2 > end) return false;
            tag = b[p++];
            int l = b[p++];
            if (l >= 0x80)
            {
                int n = l & 0x7f;
                if (n == 0 || n > 4 || p + n > end) return false;
                l = 0;
                for (int i = 0; i < n; i++) l = (l << 8) | b[p++];
                if (l < 0) return false;
            }
            if (p + l > end) return false;
            cs = p; ce = p + l; p = ce;
            return true;
        }

        /// <summary>SubjectPublicKeyInfo: devolve o conteúdo da BIT STRING (sem o byte de bits sobrando).</summary>
        static byte[] SpkiBits(byte[] spki)
        {
            int p = 0;
            if (!Der(spki, ref p, spki.Length, out var t0, out var s0, out var e0) || t0 != 0x30) return null;
            int q = s0;
            if (!Der(spki, ref q, e0, out var t1, out _, out _) || t1 != 0x30) return null; // algoritmo
            if (!Der(spki, ref q, e0, out var t2, out var s2, out var e2) || t2 != 0x03 || e2 - s2 < 2) return null;
            var bits = new byte[e2 - s2 - 1];
            Buffer.BlockCopy(spki, s2 + 1, bits, 0, bits.Length);
            return bits;
        }

        static byte[] Unsigned(byte[] b, int s, int e)
        {
            while (e - s > 1 && b[s] == 0) s++;
            var r = new byte[e - s];
            Buffer.BlockCopy(b, s, r, 0, r.Length);
            return r;
        }

        static bool RsaVerify(byte[] spki, byte[] hash, byte[] sig, HashAlgorithmName alg)
        {
            try
            {
                var bits = SpkiBits(spki);
                if (bits == null) return false;
                int p = 0;
                if (!Der(bits, ref p, bits.Length, out var t, out var s, out var e) || t != 0x30) return false;
                int q = s;
                if (!Der(bits, ref q, e, out var tn, out var sn, out var en) || tn != 0x02) return false;
                if (!Der(bits, ref q, e, out var te, out var se, out var ee) || te != 0x02) return false;
                using (var rsa = RSA.Create())
                {
                    rsa.ImportParameters(new RSAParameters { Modulus = Unsigned(bits, sn, en), Exponent = Unsigned(bits, se, ee) });
                    return rsa.VerifyHash(hash, sig, alg, RSASignaturePadding.Pkcs1);
                }
            }
            catch { return false; }
        }

        /// <summary>Chave (X, Y) e assinatura (r||s, 64 bytes) no formato que o Windows usa, a partir do DER.</summary>
        static bool EcParts(byte[] spki, byte[] derSig, out byte[] x, out byte[] y, out byte[] rs)
        {
            x = y = rs = null;
            var pt = SpkiBits(spki);
            if (pt == null || pt.Length != 65 || pt[0] != 4) return false; // só P-256 sem compressão (o que o Chrome usa)
            int p = 0;
            if (!Der(derSig, ref p, derSig.Length, out var t, out var s, out var e) || t != 0x30) return false;
            int q = s;
            if (!Der(derSig, ref q, e, out var tr, out var sr, out var er) || tr != 0x02) return false;
            if (!Der(derSig, ref q, e, out var ts, out var ss, out var es) || ts != 0x02) return false;
            var r = Unsigned(derSig, sr, er); var sv = Unsigned(derSig, ss, es);
            if (r.Length > 32 || sv.Length > 32) return false;
            rs = new byte[64];
            Buffer.BlockCopy(r, 0, rs, 32 - r.Length, r.Length);
            Buffer.BlockCopy(sv, 0, rs, 64 - sv.Length, sv.Length);
            x = new byte[32]; y = new byte[32];
            Buffer.BlockCopy(pt, 1, x, 0, 32); Buffer.BlockCopy(pt, 33, y, 0, 32);
            return true;
        }

        static bool EcVerify(byte[] spki, byte[] hash, byte[] derSig)
        {
            try
            {
                if (!EcParts(spki, derSig, out var x, out var y, out var rs)) return false;
                using (var ec = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = x, Y = y } }))
                    return ec.VerifyHash(hash, rs);
            }
            catch { return false; }
        }

        /// <summary>Campos de tamanho variável de uma mensagem protobuf (os demais são pulados).</summary>
        static IEnumerable<(int field, byte[] data)> Proto(byte[] buf, int start, int len)
        {
            int p = start, end = start + len;
            while (p < end)
            {
                ulong key = Varint(buf, ref p, end);
                int field = (int)(key >> 3), wire = (int)(key & 7);
                if (wire == 2)
                {
                    int l = (int)Varint(buf, ref p, end);
                    if (l < 0 || p + l > end) yield break;
                    var d = new byte[l];
                    Buffer.BlockCopy(buf, p, d, 0, l);
                    p += l;
                    yield return (field, d);
                }
                else if (wire == 0) Varint(buf, ref p, end);
                else if (wire == 1) p += 8;
                else if (wire == 5) p += 4;
                else yield break;
            }
        }

        static ulong Varint(byte[] buf, ref int p, int end)
        {
            ulong v = 0;
            for (int shift = 0; p < end && shift < 64; shift += 7)
            {
                byte b = buf[p++];
                v |= (ulong)(b & 0x7f) << shift;
                if ((b & 0x80) == 0) break;
            }
            return v;
        }

        /// <summary>Nome (já traduzido pela pasta _locales), versão, janelinha e página de opções.</summary>
        static ExtRecord ReadManifest(string text, string folder)
        {
            var rec = new ExtRecord();
            Dictionary<string, object> m = null;
            try { m = Json.S.DeserializeObject(StripComments(text)) as Dictionary<string, object>; } catch { }
            if (m == null) return rec;
            string S(Dictionary<string, object> d, string k) => d != null && d.TryGetValue(k, out var v) ? v as string ?? "" : "";
            rec.Version = S(m, "version");
            var name = S(m, "name");
            rec.Name = Localize(name, folder, S(m, "default_locale"));
            var action = (m.TryGetValue("action", out var a) ? a : m.TryGetValue("browser_action", out var ba) ? ba : null) as Dictionary<string, object>;
            rec.Popup = S(action, "default_popup");
            rec.Icon = PickIcon(action != null && action.TryGetValue("default_icon", out var di) ? di : null);
            if (rec.Icon.Length == 0) rec.Icon = PickIcon(m.TryGetValue("icons", out var ic) ? ic : null);
            var opt = m.TryGetValue("options_ui", out var ou) ? ou as Dictionary<string, object> : null;
            rec.Options = S(opt, "page");
            if (rec.Options.Length == 0) rec.Options = S(m, "options_page");
            return rec;
        }

        /// <summary>O ícone mais próximo de 32 px (16 na tela, com folga para telas de alta densidade).</summary>
        static string PickIcon(object icons)
        {
            if (icons is string one) return one;
            if (!(icons is Dictionary<string, object> d) || d.Count == 0) return "";
            var sized = d.Select(kv => (size: int.TryParse(kv.Key, out var n) ? n : 0, path: kv.Value as string ?? ""))
                         .Where(x => x.path.Length > 0 && !x.path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)).ToList();
            if (sized.Count == 0) return "";
            var best = sized.Where(x => x.size >= 32).OrderBy(x => x.size).FirstOrDefault();
            return best.path ?? sized.OrderByDescending(x => x.size).First().path;
        }

        /// <summary>Relê o manifest de uma extensão já instalada (ícone, janelinha e opções de versões antigas da lista).</summary>
        public static void Refresh(ExtRecord r)
        {
            try
            {
                var folder = Folder(r.Id);
                var f = Path.Combine(folder, "manifest.json");
                if (!File.Exists(f)) return;
                var fresh = ReadManifest(File.ReadAllText(f, Encoding.UTF8), folder);
                r.Icon = fresh.Icon; r.Popup = fresh.Popup; r.Options = fresh.Options;
            }
            catch { }
        }

        static string StripComments(string json) =>
            Regex.Replace(json, "(\"(?:\\\\.|[^\"\\\\])*\")|//[^\\n]*|/\\*[\\s\\S]*?\\*/", mm => mm.Groups[1].Success ? mm.Value : "");

        /// <summary>"__MSG_appName__" vira o texto da pasta _locales (português, se houver; senão o padrão).</summary>
        static string Localize(string value, string folder, string defaultLocale)
        {
            // Também no meio de um texto ("__MSG_appName__ Lite").
            if ((value ?? "").IndexOf("__MSG_", StringComparison.Ordinal) < 0) return value ?? "";
            return Regex.Replace(value, "__MSG_(\\w+)__", mm => Message(mm.Groups[1].Value, folder, defaultLocale));
        }

        static string Message(string key, string folder, string defaultLocale)
        {
            foreach (var loc in new[] { "pt_BR", "pt", defaultLocale, "en" })
            {
                if (string.IsNullOrEmpty(loc)) continue;
                var f = Path.Combine(folder, "_locales", loc, "messages.json");
                try
                {
                    if (!File.Exists(f)) continue;
                    var msgs = Json.S.DeserializeObject(StripComments(File.ReadAllText(f, Encoding.UTF8))) as Dictionary<string, object>;
                    if (msgs == null) continue;
                    var hit = msgs.FirstOrDefault(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));
                    if (hit.Value is Dictionary<string, object> d && d.TryGetValue("message", out var msg) && msg is string s && s.Length > 0) return s;
                }
                catch { }
            }
            return key;
        }

        // ------------------------------------------------------------------ Atualizações

        /// <summary>
        /// Pergunta à loja se há versão nova de cada extensão (uma vez por semana cada). A nova é baixada para a
        /// pasta ".nova" e entra na próxima abertura, antes do motor: os dados da extensão ficam.
        /// </summary>
        public static async Task<int> CheckUpdatesAsync(string prod, bool force = false)
        {
            int found = 0;
            foreach (var r in List.ToList())
            {
                if (r.Store == "akauan") continue; // a do teste, do próprio Akauan
                if (!force && DateTime.UtcNow - r.LastCheck < TimeSpan.FromDays(7)) continue;
                try
                {
                    string xml;
                    using (var resp = await Http.GetAsync(UpdateCheckUrl(r, prod)).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        xml = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                    r.LastCheck = DateTime.UtcNow;
                    var m = Regex.Match(xml, "<updatecheck[^>]*\\bversion=\"([^\"]+)\"");
                    if (!m.Success || !Newer(m.Groups[1].Value, r.Version) || m.Groups[1].Value == r.UpdateReady || m.Groups[1].Value == r.UpdateAsk) continue;
                    var nr = await DownloadAsync(r.Id, r.Store, prod, NewFolder(r.Id), r.Granted).ConfigureAwait(false);
                    // Uma extensão vendida ou invadida costuma mudar assim: a versão nova pede mais acesso. Essa espera o seu sim.
                    bool more = ExtPatch.AsksMore(ExtPatch.ReadOriginal(Folder(r.Id)), ExtPatch.ReadOriginal(NewFolder(r.Id)), r.Granted);
                    r.UpdateReady = more ? "" : nr.Version;
                    r.UpdateAsk = more ? nr.Version : "";
                    if (more) { Log.Write("Extensão " + r.Name + ": versão " + nr.Version + " pede mais acesso; espera a sua decisão"); continue; }
                    found++;
                    Log.Write("Extensão " + r.Name + ": versão " + nr.Version + " baixada (entra na próxima abertura)");
                }
                catch (Exception ex) { Log.Write("Atualizar extensão " + r.Name + ": " + ex.Message); }
            }
            Save();
            return found;
        }

        static bool Newer(string a, string b)
        {
            int[] P(string s) => (s ?? "").Split('.').Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
            var x1 = P(a); var x2 = P(b);
            for (int i = 0; i < Math.Max(x1.Length, x2.Length); i++)
            {
                int u = i < x1.Length ? x1[i] : 0, v = i < x2.Length ? x2[i] : 0;
                if (u != v) return u > v;
            }
            return false;
        }

        /// <summary>
        /// Na abertura, antes do motor: troca as pastas das extensões que têm versão nova baixada e apaga as que
        /// foram removidas (o motor as segurava abertas).
        /// </summary>
        public static void ApplyPendingOnStartup()
        {
            try
            {
                // Nada mudou desde a última conferência: nem a lista é lida (o caso de quase toda abertura).
                if (File.Exists(UpToDateFile) || !Directory.Exists(Root)) return;
                bool changed = false, clean = true;
                foreach (var r in List)
                {
                    var nova = NewFolder(r.Id);
                    if (r.UpdateReady.Length == 0 || !Directory.Exists(nova)) continue;
                    try
                    {
                        var cur = Folder(r.Id);
                        var old = cur + ".velha";
                        if (Directory.Exists(old)) Directory.Delete(old, true);
                        if (Directory.Exists(cur)) Directory.Move(cur, old);
                        Directory.Move(nova, cur);
                        try { Directory.Delete(old, true); } catch { }
                        r.Version = r.UpdateReady;
                        var fresh = ReadManifest(File.ReadAllText(Path.Combine(cur, "manifest.json"), Encoding.UTF8), cur);
                        if (fresh.Name.Length > 0) r.Name = fresh.Name;
                        r.Popup = fresh.Popup; r.Options = fresh.Options; r.Icon = fresh.Icon;
                        r.UpdateReady = "";
                        r.PatchVersion = 0; // o ajuste é conferido logo abaixo (o Akauan pode ter mudado de versão no meio)
                        // O motor desinstala uma extensão cujos arquivos mudaram depois de instalada: ela entra de
                        // novo nesta abertura (como uma pendente).
                        r.Pending = true;
                        changed = true;
                        Log.Write("Extensão " + r.Name + " atualizada para " + r.Version);
                    }
                    catch (Exception ex) { clean = false; Log.Write("Aplicar atualização de " + r.Name + ": " + ex.Message); }
                }
                // Instaladas por uma versão anterior do Akauan (ou com acesso novo concedido): o ajuste é feito aqui, antes
                // do motor abrir, e a extensão entra de novo nele com os dados que já tinha.
                foreach (var r in List)
                {
                    if (r.PatchVersion == ExtPatch.Version || !File.Exists(Path.Combine(Folder(r.Id), "manifest.json"))) continue;
                    Patch(r, Folder(r.Id), r.Granted);
                    r.Pending = true;
                    changed = true;
                    Log.Write("Extensão " + r.Name + " ajustada para esta versão do Akauan");
                }
                // Pastas sem extensão na lista (removidas com o motor aberto).
                foreach (var dir in Directory.GetDirectories(Root))
                {
                    var n = Path.GetFileName(dir);
                    var id = n.Split('.')[0];
                    if (List.Any(x => x.Id == id) && n == id) continue;
                    if (List.Any(x => x.Id == id) && n.EndsWith(".nova")) continue;
                    try { Directory.Delete(dir, true); } catch { clean = false; }
                }
                if (changed) Save();
                // Tudo aplicado: as próximas aberturas pulam esta conferência até a lista mudar de novo.
                // (Uma versão nova ainda baixando, ou uma pasta presa, fica para a próxima.)
                if (clean && !List.Any(x => x.UpdateReady.Length > 0)) File.WriteAllText(UpToDateFile, "");
            }
            catch (Exception ex) { Log.Write("Extensões na abertura: " + ex.Message); }
        }
    }
}
