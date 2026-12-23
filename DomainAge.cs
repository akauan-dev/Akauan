// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace Pluma
{
    /// <summary>
    /// Idade de um site: a data em que o domínio foi registrado, consultada no registro oficial pelo RDAP (o
    /// sucessor do "whois"): o Registro.br para os ".br" e, para os outros, o servidor que o índice público da IANA
    /// aponta para cada terminação (.com, .shop, .store...). Só o nome do site é enviado, e só em página de loja
    /// ou na hora de pagar. A resposta fica guardada (data conhecida: 6 meses; sem resposta: tenta de novo em 7 dias).
    /// </summary>
    static class DomainAge
    {
        sealed class Entry
        {
            public int C { get; set; }   // criação, aaaammdd (0 = não se sabe)
            public int At { get; set; }  // dia da consulta, aaaammdd
        }

        const string BrRdap = "https://rdap.registro.br/";
        const string IanaBootstrap = "https://data.iana.org/rdap/dns.json";
        static string CacheFile => Path.Combine(Paths.Root, "idade-sites.json");
        static string ServersFile => Path.Combine(Paths.Root, "rdap-servidores.json");
        static readonly object Gate = new object();
        static Dictionary<string, Entry> _cache;
        static Dictionary<string, string> _servers; // terminação -> servidor RDAP
        static DateTime _serversAt;
        static readonly Dictionary<string, Task<DateTime?>> Pending = new Dictionary<string, Task<DateTime?>>();

        static readonly HttpClient Http = CreateHttp();
        static HttpClient CreateHttp()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 4L * 1024 * 1024 };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Akauan (navegador; consulta de data de registro)");
            h.DefaultRequestHeaders.Accept.ParseAdd("application/rdap+json, application/json");
            return h;
        }

        /// <summary>
        /// O domínio que alguém registrou. Nos ".br" são sempre as três últimas partes (loja.com.br, loja.ind.br,
        /// loja.app.br...), que é como o Registro.br funciona; nos outros, a regra geral do Akauan.
        /// </summary>
        public static string DomainOf(string host)
        {
            host = (host ?? "").Trim().TrimEnd('.').ToLowerInvariant();
            if (host.StartsWith("www.")) host = host.Substring(4);
            if (host.Length == 0 || host.IndexOf('.') < 0 || System.Net.IPAddress.TryParse(host, out _)) return "";
            if (Url.OnPlatform(host)) return ""; // página dentro de uma hospedagem: a idade da hospedagem não é a dela
            var parts = host.Split('.');
            if (parts[parts.Length - 1] == "br") return parts.Length >= 3 ? string.Join(".", parts.Skip(parts.Length - 3)) : host;
            return Url.Registrable(host);
        }

        /// <summary>Data de registro do domínio (null: não se sabe). Consulta a internet só se não estiver guardada.</summary>
        public static Task<DateTime?> CreatedAsync(string domain)
        {
            if (string.IsNullOrEmpty(domain)) return Task.FromResult<DateTime?>(null);
            lock (Gate)
            {
                LoadCache();
                int today = PriceBook.Ymd(DateTime.Today);
                if (_cache.TryGetValue(domain, out var e))
                {
                    double age = (DateTime.Today - PriceBook.FromYmd(e.At)).TotalDays;
                    if (e.C > 0 && age < 180) return Task.FromResult<DateTime?>(PriceBook.FromYmd(e.C));
                    if (e.C == 0 && age < 7) return Task.FromResult<DateTime?>(null);
                }
                if (Pending.TryGetValue(domain, out var running)) return running; // já perguntando (página e cartão ao mesmo tempo)
                var t = LookupAsync(domain);
                Pending[domain] = t;
                return t;
            }
        }

        static async Task<DateTime?> LookupAsync(string domain)
        {
            DateTime? created = null;
            bool answered = false;
            try
            {
                var server = await ServerForAsync(domain).ConfigureAwait(false);
                if (server != null)
                {
                    string ascii = new IdnMapping().GetAscii(domain);
                    using (var resp = await Http.GetAsync(server + "domain/" + ascii).ConfigureAwait(false))
                    {
                        // Só servidores https (ParseBootstrap) e só respostas que continuaram em https depois de um
                        // redirecionamento (como nas listas, FilterEngine): uma resposta por http poderia "envelhecer" uma loja falsa.
                        if (resp.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("redirecionada para endereço sem https");
                        if (resp.IsSuccessStatusCode)
                        {
                            created = ParseCreated(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                            answered = true;
                        }
                        else if ((int)resp.StatusCode == 404) answered = true; // o registro não conhece: não há data
                    }
                }
            }
            catch (Exception ex) { Log.Write("Idade do site " + domain + ": " + ex.Message); }
            lock (Gate)
            {
                Pending.Remove(domain);
                // Sem resposta (internet fora, servidor ocupado): não guarda, tenta de novo na próxima vez.
                if (answered)
                {
                    _cache[domain] = new Entry { C = created.HasValue ? PriceBook.Ymd(created.Value) : 0, At = PriceBook.Ymd(DateTime.Today) };
                    SaveCache();
                }
            }
            return created;
        }

        /// <summary>Lê a data de registro na resposta do RDAP: o evento "registration".</summary>
        public static DateTime? ParseCreated(string json)
        {
            try
            {
                if (!(Json.S.DeserializeObject(json) is Dictionary<string, object> d)) return null;
                if (!(d.TryGetValue("events", out var ev) && ev is System.Collections.IEnumerable list)) return null;
                foreach (var o in list)
                {
                    if (!(o is Dictionary<string, object> e)) continue;
                    if (!(e.TryGetValue("eventAction", out var a) && a is string act && act.Equals("registration", StringComparison.OrdinalIgnoreCase))) continue;
                    if (e.TryGetValue("eventDate", out var dt) && dt is string s &&
                        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
                        return when.UtcDateTime.Date;
                }
            }
            catch { }
            return null;
        }

        // ------------------------------------------------------------------ Qual servidor responde por cada terminação

        static async Task<string> ServerForAsync(string domain)
        {
            var labels = domain.Split('.');
            if (labels[labels.Length - 1] == "br") return BrRdap;
            await EnsureServersAsync().ConfigureAwait(false);
            lock (Gate)
            {
                if (_servers == null) return null;
                // A terminação mais longa que o índice conhece (ex.: "co.uk" antes de "uk").
                for (int i = 1; i < labels.Length; i++)
                {
                    var tail = string.Join(".", labels.Skip(i));
                    if (_servers.TryGetValue(tail, out var s)) return s;
                }
            }
            return null;
        }

        static async Task EnsureServersAsync()
        {
            lock (Gate)
            {
                if (_servers != null && (DateTime.Now - _serversAt).TotalDays < 30) return;
                if (_servers == null)
                {
                    try
                    {
                        if (File.Exists(ServersFile))
                        {
                            _servers = ParseBootstrap(File.ReadAllText(ServersFile));
                            _serversAt = File.GetLastWriteTime(ServersFile);
                            if (_servers != null && (DateTime.Now - _serversAt).TotalDays < 30) return;
                        }
                    }
                    catch { }
                }
            }
            try
            {
                var json = await Http.GetStringAsync(IanaBootstrap).ConfigureAwait(false);
                var parsed = ParseBootstrap(json);
                if (parsed == null || parsed.Count == 0) return;
                lock (Gate)
                {
                    _servers = parsed;
                    _serversAt = DateTime.Now;
                    try { Directory.CreateDirectory(Paths.Root); File.WriteAllText(ServersFile, json); } catch { }
                }
            }
            catch (Exception ex) { Log.Write("Índice de servidores RDAP: " + ex.Message); }
        }

        /// <summary>O índice da IANA: "services": [ [ ["com","net"], ["https://.../"] ], ... ].</summary>
        public static Dictionary<string, string> ParseBootstrap(string json)
        {
            try
            {
                if (!(Json.S.DeserializeObject(json) is Dictionary<string, object> d)) return null;
                if (!(d.TryGetValue("services", out var sv) && sv is object[] services)) return null;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var o in services)
                {
                    if (!(o is object[] pair) || pair.Length < 2 || !(pair[0] is object[] tlds) || !(pair[1] is object[] urls)) continue;
                    // Só HTTPS: por HTTP, alguém no caminho poderia "envelhecer" uma loja falsa e calar o alerta.
                    var url = urls.OfType<string>().FirstOrDefault(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
                    if (url == null) continue;
                    if (!url.EndsWith("/")) url += "/";
                    foreach (var t in tlds.OfType<string>()) map[t.ToLowerInvariant()] = url;
                }
                return map;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ Guardar

        static void LoadCache()
        {
            if (_cache != null) return;
            try { if (File.Exists(CacheFile)) _cache = Json.S.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(CacheFile)); }
            catch { }
            if (_cache == null) _cache = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            else _cache = new Dictionary<string, Entry>(_cache, StringComparer.OrdinalIgnoreCase);
            // Sites não consultados há um ano saem (o arquivo não cresce para sempre).
            var old = _cache.Where(p => (DateTime.Today - PriceBook.FromYmd(p.Value.At)).TotalDays > 365).Select(p => p.Key).ToList();
            foreach (var k in old) _cache.Remove(k);
        }

        static void SaveCache()
        {
            try
            {
                Directory.CreateDirectory(Paths.Root);
                AtomicFile.Write(CacheFile, Json.S.Serialize(_cache));
            }
            catch (Exception ex) { Log.Write("Gravar idade dos sites: " + ex.Message); }
        }

        /// <summary>Apaga o que foi guardado (junto com o histórico: é um registro dos sites de compra que você abriu).</summary>
        public static void Clear()
        {
            lock (Gate)
            {
                _cache = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
                try { if (File.Exists(CacheFile)) File.Delete(CacheFile); } catch { }
            }
        }
    }
}
