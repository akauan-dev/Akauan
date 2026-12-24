// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace Pluma
{
    /// <summary>
    /// Listas de bloqueio já interpretadas, salvas em listas\compilado.bin. Na abertura, se nenhuma lista
    /// mudou desde a última vez, o Akauan lê este arquivo em vez de reinterpretar centenas de milhares de
    /// linhas de texto. Qualquer mudança (lista baixada de novo, lista ligada/desligada, versão nova do
    /// Akauan) invalida o arquivo, que é refeito em segundo plano.
    /// Formato próprio e simples (contagens e textos): ler o arquivo nunca executa nada.
    /// </summary>
    static class FilterCache
    {
        const string Magic = "PLUMA-FILTROS";
        /// <summary>
        /// Versão da forma de interpretar as listas. Só muda quando o Akauan passa a ler as regras de outro jeito
        /// (regra nova aceita, limpeza diferente). Antes o cache dependia da versão do Akauan inteiro e era
        /// refeito a cada atualização: a primeira abertura depois de atualizar levava cerca de 1,5 s a mais.
        /// </summary>
        public const int ParserVersion = 8; // 8: regras +js encolhidas (Scriptlets.Pack) · 7: "site.com,~sub.site.com" · 2: regras de endereço (caminho, curingas, opções) e de pop-up · 3: $badfilter em qualquer posição · 4: regras próprias (Netflix) · 5: listas do uBlock (!#if, !#include) e assinatura da rede · 6: sites das regras +js em ordem (busca binária)
        // 2: regras repetidas removidas · 3: regras +js e domínios redundantes enxugados · 4: dados +js prontos
        // 5: domínios no fim do arquivo, lidos à parte só quando necessários · 6: regras de endereço e de pop-up
        const int Format = 9; // 7: assinatura só da parte de rede · 8: sem as regras +js cruas (só os dados prontos) · 9: seletores num texto por chave
        const int MaxCount = 5000000; // arquivo corrompido não pode pedir memória sem fim

        public static string FilePath => Path.Combine(Paths.Lists, "compilado.bin");

        /// <summary>"Impressão digital" das listas: versão do Akauan + nome, tamanho e data de cada arquivo.</summary>
        public static string Signature(IEnumerable<string> files, out DateTime newest)
        {
            newest = DateTime.MinValue;
            var sb = new StringBuilder();
            sb.Append("leitor ").Append(ParserVersion).Append('|').Append(Format);
            if (Packaged.Yes) sb.Append("|loja"); // a versão da Loja lê as listas sem as regras de StoreServices
            foreach (var f in files)
            {
                sb.Append('|').Append(Path.GetFileName(f)).Append(':');
                var fi = new FileInfo(f);
                if (!fi.Exists) { sb.Append('-'); continue; }
                sb.Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks);
                if (fi.LastWriteTime > newest) newest = fi.LastWriteTime;
            }
            return sb.ToString();
        }

        /// <summary>
        /// As regras das listas para os scripts dos sites (+js), já prontas, num arquivo só delas. São a única parte das
        /// listas de que a primeira página precisa (vão no script dela), e lê-las sozinhas leva 1 ou 2 ms; o arquivo
        /// inteiro, umas dez vezes maior, continua sendo lido em paralelo.
        /// </summary>
        static string ScriptsPath => Path.Combine(Paths.Lists, "scripts.txt");

        public static string ReadScripts(string signature)
        {
            try
            {
                if (!File.Exists(ScriptsPath)) return null;
                var t = File.ReadAllText(ScriptsPath, Encoding.UTF8);
                int e = t.IndexOf('\n');
                return e == signature.Length && string.CompareOrdinal(t, 0, signature, 0, e) == 0 ? t.Substring(e + 1) : null;
            }
            catch { return null; }
        }

        public static void SaveScripts(string signature, string data)
        {
            try
            {
                AtomicFile.Write(ScriptsPath, signature + "\n" + data);
            }
            catch (Exception ex) { Log.Write("Guardar os scripts das listas: " + ex.Message); }
        }

        /// <summary>
        /// Lê o cache. withDomains = false: deixa a lista de domínios (a maior parte do arquivo) no disco;
        /// TryLoadDomains a busca depois, se precisar.
        /// </summary>
        public static FilterSet TryLoad(string signature, bool withDomains)
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                using (var r = new BinaryReader(fs, Encoding.UTF8))
                {
                    if (r.ReadString() != Magic || r.ReadInt32() != Format || r.ReadString() != signature) return null;
                    r.ReadInt64(); // onde começam os domínios (logo depois do resto, na leitura em sequência)
                    int blocked = Count(r);
                    var set = new FilterSet(withDomains ? blocked : 0);
                    set.DomainCountHint = blocked;
                    set.CacheSignature = signature;
                    // Cada conjunto já nasce do tamanho certo: sem refazer a tabela várias vezes durante a leitura.
                    set.Allowed = ReadNewSet(r);
                    set.PageAllowed = ReadNewSet(r);
                    set.Cosmetic = ReadTexts(r);
                    set.Generic = ReadTexts(r);
                    set.GenericExceptions = ReadNewSet(r);
                    int n = Count(r);
                    var siteExceptions = new Dictionary<string, HashSet<string>>(n, StringComparer.Ordinal);
                    for (int i = 0; i < n; i++)
                    {
                        var key = r.ReadString();
                        siteExceptions[key] = ReadNewSet(r);
                    }
                    set.SiteExceptions = siteExceptions;
                    set.GenericHideSites = ReadNewSet(r);
                    set.ElemHideSites = ReadNewSet(r);
                    set.ScriptletData = r.ReadString();
                    set.ScriptletRuleCount = r.ReadInt32();
                    set.PopupRules = ReadList(r);
                    set.NetSignature = r.ReadString();
                    if (r.ReadString() != Magic) return null; // arquivo cortado no meio
                    if (withDomains)
                    {
                        if (!ReadDomains(r, set.Blocked, out var urlRules)) return null;
                        set.UrlRules = urlRules;
                    }
                    else set.DomainsLoaded = false;
                    return set;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Cache das listas ilegível (será refeito): " + ex.Message);
                return null;
            }
        }

        /// <summary>Só a lista de domínios do cache (null se o cache mudou, sumiu ou está incompleto).</summary>
        public static HashSet<string> TryLoadDomains(string signature, out List<string> urlRules)
        {
            urlRules = null;
            if (signature == null) return null;
            try
            {
                using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                using (var r = new BinaryReader(fs, Encoding.UTF8))
                {
                    if (r.ReadString() != Magic || r.ReadInt32() != Format || r.ReadString() != signature) return null;
                    long at = r.ReadInt64();
                    int count = Count(r);
                    if (at <= 0 || at >= fs.Length) return null;
                    fs.Position = at;
                    var hs = new HashSet<string>(count, StringComparer.Ordinal);
                    return ReadDomains(r, hs, out urlRules) ? hs : null;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Domínios do cache ilegíveis: " + ex.Message);
                return null;
            }
        }

        static bool ReadDomains(BinaryReader r, HashSet<string> into, out List<string> urlRules)
        {
            ReadSet(r, into);
            urlRules = ReadList(r);
            return r.ReadString() == Magic;
        }

        static List<string> ReadList(BinaryReader r)
        {
            int n = Count(r);
            var l = new List<string>(n);
            for (int i = 0; i < n; i++) l.Add(r.ReadString());
            return l;
        }

        static void WriteList(BinaryWriter w, List<string> l)
        {
            w.Write(l.Count);
            foreach (var s in l) w.Write(s);
        }

        public static void Save(FilterSet set, string signature)
        {
            var tmp = FilePath + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                using (var w = new BinaryWriter(fs, Encoding.UTF8))
                {
                    w.Write(Magic); w.Write(Format); w.Write(signature);
                    long offsetAt = fs.Position;
                    w.Write(0L); // preenchido no fim
                    w.Write(set.Blocked.Count);
                    WriteSet(w, set.Allowed);
                    WriteSet(w, set.PageAllowed);
                    WriteTexts(w, set.Cosmetic);
                    WriteTexts(w, set.Generic);
                    WriteSet(w, set.GenericExceptions);
                    w.Write(set.SiteExceptions.Count);
                    foreach (var kv in set.SiteExceptions) { w.Write(kv.Key); WriteSet(w, kv.Value); }
                    WriteSet(w, set.GenericHideSites);
                    WriteSet(w, set.ElemHideSites);
                    w.Write(set.ScriptletData ?? "");
                    w.Write(set.ScriptletRuleCount);
                    WriteList(w, set.PopupRules);
                    w.Write(set.NetSignature ?? "");
                    w.Write(Magic);
                    w.Flush();
                    long domainsAt = fs.Position;
                    WriteSet(w, set.Blocked);
                    WriteList(w, set.UrlRules);
                    w.Write(Magic);
                    w.Flush();
                    fs.Position = offsetAt;
                    w.Write(domainsAt);
                }
                AtomicFile.Commit(tmp, FilePath);
            }
            catch (Exception ex)
            {
                Log.Write("Não foi possível salvar o cache das listas: " + ex.Message);
                try { File.Delete(tmp); } catch { }
            }
        }

        static int Count(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > MaxCount) throw new InvalidDataException("contagem inválida");
            return n;
        }

        static void ReadSet(BinaryReader r, HashSet<string> hs) => ReadInto(r, hs, Count(r));

        static HashSet<string> ReadNewSet(BinaryReader r)
        {
            int n = Count(r);
            var hs = new HashSet<string>(n, StringComparer.Ordinal);
            ReadInto(r, hs, n);
            return hs;
        }

        static void ReadInto(BinaryReader r, HashSet<string> hs, int n)
        {
            for (int i = 0; i < n; i++) hs.Add(r.ReadString());
        }

        static Dictionary<string, string> ReadTexts(BinaryReader r)
        {
            int n = Count(r);
            var d = new Dictionary<string, string>(n, StringComparer.Ordinal);
            for (int i = 0; i < n; i++)
            {
                var key = r.ReadString();
                d[key] = r.ReadBoolean() ? key : r.ReadString();
            }
            return d;
        }

        static void WriteSet(BinaryWriter w, HashSet<string> hs)
        {
            w.Write(hs.Count);
            foreach (var s in hs) w.Write(s);
        }

        static void WriteTexts(BinaryWriter w, Dictionary<string, string> d)
        {
            w.Write(d.Count);
            foreach (var kv in d)
            {
                w.Write(kv.Key);
                bool same = kv.Value == kv.Key;
                w.Write(same);
                if (!same) w.Write(kv.Value);
            }
        }
    }
}
