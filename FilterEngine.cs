// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Pluma
{
    /// <summary>Uma lista de filtros (mesmo formato usado pelo uBlock Origin).</summary>
    sealed class FilterList
    {
        public string Id;
        public string Category; // ads | trackers | annoyances | regional | malware | ubo
        public string[] Urls;
        /// <summary>De quanto em quanto tempo conferir se mudou (a fila de folga olha a cada 6 horas).</summary>
        public int MaxAgeHours = 7 * 24;
        /// <summary>Lista do uBlock: "!#if/!#else/!#endif" avaliados (ListDirectives) e "!#include" seguidos.</summary>
        public bool Ubo;
        public FilterList(string id, string category, params string[] urls) { Id = id; Category = category; Urls = urls; }

        /// <summary>Os três endereços de uma lista do projeto uAssets (o do GitHub e os dois espelhos do uBlock).</summary>
        public static string[] UAssets(string file) => new[]
        {
            "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/" + file,
            "https://ublockorigin.github.io/uAssets/filters/" + file,
            "https://ublockorigin.pages.dev/filters/" + file,
        };
    }

    /// <summary>Resultado imutável do processamento das listas. Trocado de uma vez só quando as listas mudam.</summary>
    sealed class FilterSet
    {
        public FilterSet(int blockedCapacity = 0)
        {
            _blocked = new HashSet<string>(Math.Max(0, blockedCapacity), StringComparer.Ordinal);
        }

        volatile HashSet<string> _blocked;
        /// <summary>
        /// Domínios bloqueados. Lidos do cache só quando alguém precisa deles (veja DomainsLoaded): com o bloqueio
        /// feito pelo motor, o Akauan não consulta esta lista, e ela custava uns 75 ms e 30 MB a cada abertura.
        /// </summary>
        public HashSet<string> Blocked => _blocked;
        /// <summary>false: a lista de domínios ficou no disco (FilterEngine.EnsureDomains a carrega).</summary>
        public volatile bool DomainsLoaded = true;
        /// <summary>Quantos domínios há no cache, para mostrar o total sem carregar a lista.</summary>
        internal int DomainCountHint;
        /// <summary>Assinatura do cache de onde este conjunto veio (para buscar os domínios depois).</summary>
        internal string CacheSignature;

        internal void SetBlocked(HashSet<string> domains, List<string> urlRules)
        {
            UrlRules = urlRules ?? new List<string>();
            _blocked = domains;
            DomainsLoaded = true;
        }

        /// <summary>
        /// Regras de endereço ("||servidor.com/library/*.mp4", "/zoneload/"), no texto original. Ficam no disco junto
        /// com os domínios: só são lidas quando o bloqueio do Akauan (ou as regras do motor) precisam delas.
        /// </summary>
        public List<string> UrlRules = new List<string>();
        /// <summary>Regras de janela ($popup): sempre na memória (poucas), para barrar pop-ups de propaganda.</summary>
        public List<string> PopupRules = new List<string>();
        /// <summary>Regras desligadas por "$badfilter" (só durante a interpretação).</summary>
        internal HashSet<string> BadFilters;
        /// <summary>Lendo uma lista de que as regras dos serviços de StoreServices ficam de fora (só durante a interpretação).</summary>
        internal bool SkipServices;

        volatile UrlMatchers _url;
        internal int UrlBuildStarted;
        readonly object _urlGate = new object();

        /// <summary>As regras de endereço prontas para consulta (montadas na primeira vez; null: ainda não).</summary>
        internal UrlMatchers Matchers => _url;

        internal UrlMatchers BuildUrl()
        {
            if (_url != null || !DomainsLoaded) return _url;
            lock (_urlGate)
            {
                if (_url != null) return _url;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var block = new List<UrlRule>();
                var except = new List<UrlRule>();
                foreach (var t in UrlRules)
                {
                    var r = UrlMatcher.Parse(t);
                    if (r == null) continue;
                    if (r.Exception) except.Add(r); else block.Add(r);
                }
                var popup = PopupRules.Select(UrlMatcher.Parse).Where(r => r != null && !r.Exception).ToList();
                _url = new UrlMatchers
                {
                    Block = UrlMatcher.Build(block),
                    Except = UrlMatcher.Build(except),
                    Popup = UrlMatcher.Build(popup),
                };
                Log.Write("Listas: " + block.Count + " regras de endereço e " + except.Count + " exceções prontas em " + sw.ElapsedMilliseconds +
                          " ms (" + _url.Block.LooseCount + " sem índice)");
                return _url;
            }
        }

        /// <summary>Só as regras de pop-up (pequenas: montadas sem esperar o resto).</summary>
        internal UrlMatcher PopupMatcher()
        {
            var u = _url;
            if (u != null) return u.Popup;
            if (_popup == null) _popup = UrlMatcher.Build(PopupRules.Select(UrlMatcher.Parse).Where(r => r != null && !r.Exception));
            return _popup;
        }
        volatile UrlMatcher _popup;
        public HashSet<string> Allowed { get; internal set; } = new HashSet<string>(StringComparer.Ordinal);
        public HashSet<string> PageAllowed { get; internal set; } = new HashSet<string>(StringComparer.Ordinal);
        // Os seletores de cada site, num texto só, um por linha. Uma lista para cada site e cada classe, quase sempre de um item,
        // era metade da memória das regras. As listas existem só durante a interpretação (Finish).
        public Dictionary<string, string> Cosmetic = new Dictionary<string, string>(StringComparer.Ordinal);
        internal Dictionary<string, List<string>> CosmeticLists = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        // Regras genéricas ("##.anuncio"), indexadas pela classe ou id que aparece no início do seletor.
        // Só são enviadas à página quando ela realmente tem aquela classe ou id (mesma técnica do uBlock).
        public Dictionary<string, string> Generic = new Dictionary<string, string>(StringComparer.Ordinal);
        internal Dictionary<string, List<string>> GenericLists = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        /// <summary>Interpretação terminada: as listas viram um texto por chave.</summary>
        internal void Finish()
        {
            Dictionary<string, string> Join(Dictionary<string, List<string>> from)
            {
                var d = new Dictionary<string, string>(from.Count, StringComparer.Ordinal);
                // (".anuncio" na chave ".anuncio", o caso comum: o mesmo texto, sem cópia.)
                foreach (var kv in from) d[kv.Key] = kv.Value.Count == 1 ? (kv.Value[0] == kv.Key ? kv.Key : kv.Value[0]) : string.Join("\n", kv.Value);
                return d;
            }
            Cosmetic = Join(CosmeticLists); Generic = Join(GenericLists);
            CosmeticLists = GenericLists = null;
        }
        public HashSet<string> GenericExceptions { get; internal set; } = new HashSet<string>(StringComparer.Ordinal);
        public Dictionary<string, HashSet<string>> SiteExceptions { get; internal set; } = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        public HashSet<string> GenericHideSites { get; internal set; } = new HashSet<string>(StringComparer.Ordinal);
        public HashSet<string> ElemHideSites { get; internal set; } = new HashSet<string>(StringComparer.Ordinal);
        // Regras "+js(...)" por site, no texto original (lidas de novo só ao montar o script).
        public Dictionary<string, List<string>> Scriptlets = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        // Dados prontos para o script das páginas (montados uma vez por conjunto de listas).
        internal string ScriptletData;
        internal int ScriptletRuleCount;
        /// <summary>Impressão digital dos arquivos de listas que geraram este conjunto (null: só a lista fixa).</summary>
        public string Signature;
        /// <summary>Só a parte que vai para o motor (FilterEngine.NetSignatureOf). Fica no cache.</summary>
        public string NetSignature;
    }

    sealed class UrlMatchers { public UrlMatcher Block, Except, Popup; }

    /// <summary>
    /// Versão da Loja: as regras que as listas trazem para estes serviços de vídeo (esconder elementos, "+js" e
    /// endereços) ficam de fora. Continuam valendo neles as listas de rastreadores e de sites perigosos e as regras
    /// gerais, que não são feitas para um serviço específico. Fora da Loja, nada muda.
    /// </summary>
    static class StoreServices
    {
        static readonly HashSet<string> Hosts = new HashSet<string>(StringComparer.Ordinal)
        {
            "youtube.com", "youtube-nocookie.com", "youtubekids.com", "youtu.be", "youtubei.googleapis.com", "googlevideo.com", "ytimg.com",
            "netflix.com", "netflix.net", "nflxvideo.net", "nflxext.com", "nflxso.net", "nflximg.com", "nflximg.net",
        };

        /// <summary>A lista perde as regras desses serviços? (As de rastreadores e de sites perigosos ficam inteiras.)</summary>
        public static bool AppliesTo(FilterList list) => Packaged.Yes && list.Category != "trackers" && list.Category != "malware";

        /// <summary>"youtube.com", "m.youtube.com" ou "youtube.*".</summary>
        public static bool Is(string host)
        {
            var h = host.EndsWith(".*", StringComparison.Ordinal) ? host.Substring(0, host.Length - 1) + "com" : host;
            while (true)
            {
                if (Hosts.Contains(h)) return true;
                int dot = h.IndexOf('.');
                if (dot < 0) return false;
                h = h.Substring(dot + 1);
            }
        }

        static readonly string[] Prefixes = { "||", "|", "*", "https", "http", "://", "." };
        static readonly char[] HostEnd = { '/', '^', '$', '?', ':', '|' };

        /// <summary>
        /// A regra de endereço sem esses serviços: a mesma, se não os cita; sem eles em "domain=", se vale também para
        /// outros sites; null, se é só para eles (ou para o endereço deles, sem dizer em que site). Exceções ("@@") não passam por aqui: só liberam.
        /// </summary>
        public static string Trim(string line)
        {
            if (line.IndexOf("youtu", StringComparison.OrdinalIgnoreCase) < 0 && line.IndexOf("netflix", StringComparison.OrdinalIgnoreCase) < 0 &&
                line.IndexOf("nflx", StringComparison.OrdinalIgnoreCase) < 0 && line.IndexOf("googlevideo", StringComparison.OrdinalIgnoreCase) < 0 &&
                line.IndexOf("ytimg", StringComparison.OrdinalIgnoreCase) < 0) return line;
            int at = 0;
            foreach (var x in Prefixes)
                if (string.CompareOrdinal(line, at, x, 0, x.Length) == 0) at += x.Length;
            int end = line.IndexOfAny(HostEnd, at);
            bool own = Is(line.Substring(at, (end < 0 ? line.Length : end) - at).ToLowerInvariant());

            int dollar = line.LastIndexOf('$');
            if (dollar < 0) return own ? null : line;
            var opts = line.Substring(dollar + 1).Split(',');
            for (int i = 0; i < opts.Length; i++)
            {
                int eq = opts[i].IndexOf('=');
                if (eq < 0 || (opts[i].Substring(0, eq) != "domain" && opts[i].Substring(0, eq) != "from")) continue;
                var all = opts[i].Substring(eq + 1).Split('|');
                if (all.Any(d => d.Length > 0 && d[0] != '~' && !Is(d.Trim().ToLowerInvariant()))) own = false; // vídeo de propaganda em outro site
                var keep = all.Where(d => d.StartsWith("~", StringComparison.Ordinal) || !Is(d.Trim().ToLowerInvariant())).ToArray();
                if (keep.Length == all.Length) continue;
                // Só sobraram negações ("~site"): sem os sites, a regra passaria a valer para a internet toda.
                if (keep.All(d => d.StartsWith("~", StringComparison.Ordinal))) return null;
                opts[i] = opts[i].Substring(0, eq + 1) + string.Join("|", keep);
            }
            return own ? null : line.Substring(0, dollar + 1) + string.Join(",", opts);
        }
    }

    /// <summary>
    /// "!#if condição / !#else / !#endif" das listas do uBlock, avaliados como o uBlock completo num Chromium de
    /// computador: sem eles, entrariam regras feitas para o Firefox, o Safari, o celular ou o uBlock Lite (que gastam
    /// espaço no teto de regras do motor e podem esconder coisas erradas). Condição desconhecida vale falso.
    /// </summary>
    sealed class ListDirectives
    {
        public const string Begin = "!#pluma-arquivo-incluido", End = "!#pluma-fim-do-incluido";

        static readonly HashSet<string> TrueTokens = new HashSet<string>(StringComparer.Ordinal)
        { "true", "env_chromium", "env_edge", "ext_ublock", "cap_user_stylesheet" };

        readonly List<bool> _stack = new List<bool>();   // a condição de cada bloco aberto
        readonly List<int> _frames = new List<int>();    // altura da pilha no começo de cada arquivo incluído
        int _off;                                        // quantos blocos abertos estão desligados

        /// <summary>A linha vale (deve ser lida)? As próprias diretivas nunca valem.</summary>
        public bool Accept(string raw)
        {
            if (raw.Length < 2 || raw[0] != '!' || raw[1] != '#') return _off == 0;
            var line = raw.Trim();
            if (line.StartsWith("!#if ", StringComparison.Ordinal)) { Push(Eval(line.Substring(5))); return false; }
            if (line == "!#else") { if (_stack.Count > Floor) { Pop(out bool c); Push(!c); } return false; }
            if (line == "!#endif") { if (_stack.Count > Floor) Pop(out _); return false; }
            if (line == Begin) { _frames.Add(_stack.Count); return false; }
            if (line == End)
            {
                int floor = Floor;
                while (_stack.Count > floor) Pop(out _); // "!#if" que o arquivo deixou aberto
                if (_frames.Count > 0) _frames.RemoveAt(_frames.Count - 1);
                return false;
            }
            return _off == 0;
        }

        int Floor => _frames.Count > 0 ? _frames[_frames.Count - 1] : 0;
        void Push(bool c) { _stack.Add(c); if (!c) _off++; }
        void Pop(out bool c) { c = _stack[_stack.Count - 1]; _stack.RemoveAt(_stack.Count - 1); if (!c) _off--; }

        // Expressão: nomes, !, &&, || e parênteses.
        public static bool Eval(string expr)
        {
            int i = 0;
            try { bool v = Or(expr, ref i); return v; } catch { return false; }
        }

        static void Skip(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static bool Or(string s, ref int i)
        {
            bool v = And(s, ref i);
            while (true)
            {
                Skip(s, ref i);
                if (i + 1 < s.Length && s[i] == '|' && s[i + 1] == '|') { i += 2; v = And(s, ref i) | v; }
                else return v;
            }
        }

        static bool And(string s, ref int i)
        {
            bool v = Unary(s, ref i);
            while (true)
            {
                Skip(s, ref i);
                if (i + 1 < s.Length && s[i] == '&' && s[i + 1] == '&') { i += 2; v = Unary(s, ref i) & v; }
                else return v;
            }
        }

        static bool Unary(string s, ref int i)
        {
            Skip(s, ref i);
            if (i < s.Length && s[i] == '!') { i++; return !Unary(s, ref i); }
            if (i < s.Length && s[i] == '(')
            {
                i++;
                bool v = Or(s, ref i);
                Skip(s, ref i);
                if (i < s.Length && s[i] == ')') i++;
                return v;
            }
            int start = i;
            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
            if (i == start) throw new FormatException();
            return TrueTokens.Contains(s.Substring(start, i - start));
        }
    }

    /// <summary>
    /// Ao lado de cada lista baixada (lista.txt → lista.meta): de onde veio, a versão que o servidor informou e quando
    /// foi conferida pela última vez. Fica fora da assinatura do cache: conferir sem mudança não obriga a reinterpretar.
    /// </summary>
    sealed class ListMeta
    {
        public string Url, ETag, Modified;
        public DateTime Checked = DateTime.MinValue;

        static string PathFor(string listFile) => Path.ChangeExtension(listFile, ".meta");

        public static ListMeta Read(string listFile)
        {
            var m = new ListMeta();
            try
            {
                var p = PathFor(listFile);
                if (!File.Exists(p)) return m;
                foreach (var line in File.ReadAllLines(p, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    var k = line.Substring(0, eq);
                    var v = line.Substring(eq + 1).Trim();
                    if (v.Length == 0) continue;
                    if (k == "url") m.Url = v;
                    else if (k == "etag") m.ETag = v;
                    else if (k == "modificada") m.Modified = v;
                    else if (k == "conferida" && long.TryParse(v, out long t) && t > 0 && t < DateTime.MaxValue.Ticks)
                        m.Checked = new DateTime(t, DateTimeKind.Local);
                }
                // Data no futuro (relógio do Windows estava errado): vale como nunca conferida.
                if (m.Checked > DateTime.Now.AddDays(1)) m.Checked = DateTime.MinValue;
            }
            catch { }
            return m;
        }

        public static void Write(string listFile, ListMeta m)
        {
            try
            {
                string Clean(string v) => (v ?? "").Replace("\r", "").Replace("\n", "");
                MainForm.WriteAtomic(PathFor(listFile),
                    "url=" + Clean(m.Url) + "\netag=" + Clean(m.ETag) + "\nmodificada=" + Clean(m.Modified) +
                    "\nconferida=" + (m.Checked > DateTime.MinValue ? m.Checked.Ticks.ToString() : "") + "\n");
            }
            catch (Exception ex) { Log.Write("Lista (conferência): " + ex.Message); }
        }
    }

    sealed class FilterEngine
    {
        // A ordem importa no teto de regras do motor (EngineBlock.MaxRules): dentro de cada tipo de regra, as
        // primeiras listas ficam. Os desbloqueios e os consertos rápidos do uBlock vêm antes de tudo; as regras
        // gerais do uBlock, por último.
        public static readonly FilterList[] AllLists =
        {
            // Listas do uBlock Origin (projeto uAssets, GPLv3): regras para sites que as outras não cobrem.
            new FilterList("ubo-unbreak", "ubo", FilterList.UAssets("unbreak.txt")) { Ubo = true, MaxAgeHours = 5 * 24 },
            new FilterList("ubo-quick-fixes", "ubo", FilterList.UAssets("quick-fixes.txt")) { Ubo = true, MaxAgeHours = 24 },
            new FilterList("easylist", "ads",
                "https://easylist.to/easylist/easylist.txt",
                "https://secure.fanboy.co.nz/easylist.txt"),
            new FilterList("adguard-dns", "ads",
                "https://adguardteam.github.io/AdGuardSDNSFilter/Filters/filter.txt"),
            new FilterList("easyprivacy", "trackers",
                "https://easylist.to/easylist/easyprivacy.txt",
                "https://secure.fanboy.co.nz/easyprivacy.txt"),
            // Rastreadores disfarçados de subdomínio do próprio site (o Brave descobre pelo DNS; aqui, pela lista pronta).
            new FilterList("adguard-cname", "trackers",
                "https://raw.githubusercontent.com/AdguardTeam/cname-trackers/master/data/combined_disguised_trackers.txt",
                "https://cdn.jsdelivr.net/gh/AdguardTeam/cname-trackers@master/data/combined_disguised_trackers.txt"),
            new FilterList("fanboy-annoyance", "annoyances",
                "https://secure.fanboy.co.nz/fanboy-annoyance.txt"),
            new FilterList("adguard-pt-es", "regional",
                "https://filters.adtidy.org/extension/ublock/filters/9.txt"),
            // Mineradores de criptomoeda (ideia do Firefox): scripts que deixam a CPU em 100% enquanto a aba está aberta.
            new FilterList("nocoin", "malware",
                "https://raw.githubusercontent.com/hoshsadiq/adblock-nocoin-list/master/nocoin.txt",
                "https://cdn.jsdelivr.net/gh/hoshsadiq/adblock-nocoin-list@master/nocoin.txt"),
            // filters.txt só lista os arquivos de cada ano (filters-2020 ... filters-2026 e outros): "!#include".
            new FilterList("ubo-filters", "ubo", FilterList.UAssets("filters.txt")) { Ubo = true, MaxAgeHours = 5 * 24 },
            // Por último: quase todas as regras de endereço dela (cem mil endereços de malware, um por arquivo) não cabem
            // no teto do motor, e o corte pega as últimas da fila. Antes, ela vinha antes das listas do uBlock e as
            // empurrava para fora. Os domínios dela vão inteiros; os endereços, até onde couber (o filtro do Akauan
            // usa todos quando o motor não bloqueia, e o SmartScreen do motor confere os downloads).
            new FilterList("urlhaus", "malware",
                "https://malware-filter.gitlab.io/malware-filter/urlhaus-filter-online.txt",
                "https://curbengh.github.io/malware-filter/urlhaus-filter-online.txt"),
        };

        // Domínios de anúncio mais comuns: valem desde o primeiro segundo, antes das listas baixarem.
        static readonly string[] Starter =
        {
            "doubleclick.net", "googlesyndication.com", "googleadservices.com", "adservice.google.com",
            // "Podemos exibir anúncios para você?": aviso de bloqueador do Google (Funding Choices), usado pelo G1 e outros.
            "fundingchoicesmessages.google.com",
            "google-analytics.com", "googletagmanager.com", "googletagservices.com", "adnxs.com",
            "criteo.com", "criteo.net", "taboola.com", "outbrain.com", "amazon-adsystem.com",
            "scorecardresearch.com", "quantserve.com", "rubiconproject.com", "pubmatic.com",
            "openx.net", "casalemedia.com", "adsrvr.org", "moatads.com", "hotjar.com",
            "facebook.net", "connect.facebook.net", "ads-twitter.com", "analytics.twitter.com",
            "bat.bing.com", "clarity.ms", "smartadserver.com", "teads.tv", "sharethrough.com",
            "yieldmo.com", "3lift.com", "media.net", "zedo.com", "mgid.com", "revcontent.com",
            // Players de vídeo-propaganda de sites de notícias e finanças (o vídeo que flutua no canto e toca sozinho);
            // nem sempre estão nas listas, e pesam muito (ex.: STN Video no Investing).
            "sendtonews.com", "connatix.com", "primis.tech", "aniview.com", "vidazoo.com",
        };

        // Scripts de redes sociais que só servem para montar embeds pesados.
        public static readonly string[] EmbedScriptHosts = { "platform.twitter.com", "platform.x.com" };

        volatile FilterSet _set;
        HttpClient _http;
        readonly object _httpGate = new object();

        /// <summary>Criado na primeira conferência das listas, não na abertura (carrega a pilha de rede do .NET).</summary>
        HttpClient Http
        {
            get
            {
                lock (_httpGate)
                {
                    if (_http == null)
                    {
                        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = 40L * 1024 * 1024 };
                        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Akauan/1.0");
                    }
                    return _http;
                }
            }
        }
        int _updating;

        public event Action Changed;
        /// <summary>Listas já interpretadas (só leitura).</summary>
        public FilterSet Current => _set;
        public static IEnumerable<string> StarterDomains => Starter;

        /// <summary>
        /// Regras do próprio Akauan, junto com a categoria Anúncios, para sites que as listas baixadas não cobrem.
        /// São as mesmas do uBlock Origin (projeto uAssets, filters-2024 e resource-abuse); mudá-las exige subir
        /// FilterCache.ParserVersion, para o cache das listas ser refeito.
        /// </summary>
        static readonly string[] OwnRules =
        {
            // Netflix, plano com anúncios: tira os intervalos comerciais da resposta que o player recebe
            // (uAssets, issue 24914). Sem a lista de anúncios, o player toca o episódio direto.
            "netflix.com##+js(json-prune, result.adverts)",
            // ... e o anúncio que aparece quando você pausa (uAssets, issue 29689).
            "netflix.com##+js(json-prune, data.pinotPausedPlaybackPage)",
            // Registros de uso que o player manda sem parar (uAssets, lista de abuso de recursos).
            "netflix.com##+js(no-fetch-if, logs.netflix.com)",
        };
        readonly TaskCompletionSource<bool> _ready = new TaskCompletionSource<bool>();
        /// <summary>Concluída quando as listas salvas terminam de carregar na abertura (com ou sem sucesso).</summary>
        public Task Ready => _ready.Task;
        DateTime _lastUpdate;
        List<string> _metaFiles; // .meta ainda não lidos: só quando alguém pergunta a data (Configurações, Sobre)
        /// <summary>Quando as listas foram baixadas ou conferidas pela última vez.</summary>
        public DateTime LastUpdate
        {
            get
            {
                var files = Interlocked.Exchange(ref _metaFiles, null);
                if (files != null)
                {
                    var newest = _lastUpdate;
                    foreach (var f in files) { var m = ListMeta.Read(f); if (m.Checked > newest) newest = m.Checked; }
                    _lastUpdate = newest;
                }
                return _lastUpdate;
            }
            private set { _metaFiles = null; _lastUpdate = value; }
        }
        public int DomainCount
        {
            get
            {
                var set = _set;
                return set == null ? 0 : set.DomainsLoaded ? set.Blocked.Count : set.DomainCountHint;
            }
        }

        /// <summary>
        /// Na abertura, deixar a lista de domínios no disco (o motor bloqueia sozinho e não precisa dela). Quem
        /// liga o filtro do Akauan chama EnsureDomains antes.
        /// </summary>
        public bool DeferDomains;
        Config _cfg;
        readonly object _domainsGate = new object();

        /// <summary>
        /// Garante a lista de domínios na memória (o bloqueio do Akauan vai filtrar, ou as regras do motor vão ser
        /// refeitas). Rápido quando já está carregada. Pode ser chamado de qualquer thread.
        /// </summary>
        public void EnsureDomains()
        {
            var set = _set;
            if (set == null || set.DomainsLoaded) return;
            lock (_domainsGate)
            {
                if (set.DomainsLoaded || set != _set) return;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var domains = FilterCache.TryLoadDomains(set.CacheSignature, out var urlRules);
                if (domains != null)
                {
                    set.SetBlocked(domains, urlRules);
                    Log.Write("Listas: domínios carregados sob demanda em " + sw.ElapsedMilliseconds + " ms");
                    return;
                }
            }
            // Cache sumiu ou estragou: interpreta as listas de novo (e refaz o cache), sem adiar nada.
            LoadFromDisk(_cfg, false);
        }

        public Task EnsureDomainsAsync()
        {
            var set = _set;
            return set == null || set.DomainsLoaded ? Task.CompletedTask : Task.Run(() => EnsureDomains());
        }

        public FilterEngine()
        {
            var s = new FilterSet();
            foreach (var d in Starter) s.Blocked.Add(d);
            _set = s;
        }

        // ------------------------------------------------------------------ Carga

        /// <summary>
        /// Carrega o que está salvo e agenda a conferência das listas na fila de folga (Idle.cs): antes, ela rodava
        /// 15 s depois de abrir, com prioridade normal, bem quando você começava a usar o Akauan.
        /// </summary>
        public void Start(Config cfg)
        {
            _cfg = cfg;
            Task.Run(() => LoadFromDisk(cfg, DeferDomains));
            ScheduleCheck(60 * 1000);
        }

        public void Reload(Config cfg) { _cfg = cfg; Task.Run(() => LoadFromDisk(cfg, false)); }

        public enum UpdateResult { Changed, Unchanged, Failed }

        /// <summary>
        /// Conferência automática (a cada 6 horas, se passaram 7 dias desde a última): espera 2 minutos sem você
        /// mexer no computador (ou o Akauan minimizado/escondido) e roda em segundo plano, devagar.
        /// </summary>
        void ScheduleCheck(int delayMs, bool next = false)
        {
            if (!next && Idle.Pending("listas")) return; // (next: a própria conferência agenda a seguinte)
            Idle.Enqueue("listas", () =>
            {
                try
                {
                    if (Interlocked.Exchange(ref _updating, 1) == 1) return;
                    try
                    {
                        var cfg = _cfg;
                        if (cfg != null && DownloadStaleAsync(cfg, false).GetAwaiter().GetResult() == UpdateResult.Changed)
                            LoadFromDisk(cfg, false); // na fila: em ritmo lento (Idle.Pace)
                    }
                    finally { Interlocked.Exchange(ref _updating, 0); }
                }
                finally { ScheduleCheck(6 * 3600 * 1000, true); }
            }, delayMs, 120 * 1000);
        }

        static readonly System.Text.RegularExpressions.Regex IncludeName =
            new System.Text.RegularExpressions.Regex(@"^[A-Za-z0-9][A-Za-z0-9._-]*\.txt$");

        /// <summary>
        /// Troca cada "!#include arquivo.txt" pelo conteúdo do arquivo, baixado da mesma pasta (como o uBlock: nunca
        /// de outro lugar). O conteúdo vem entre marcas que fecham os "!#if" que ele deixar abertos. Se um incluído
        /// falhar, a lista inteira falha (não grava uma lista pela metade).
        /// </summary>
        async Task<string> ExpandIncludesAsync(string text, string baseUrl, int depth)
        {
            if (text.IndexOf("!#include", StringComparison.Ordinal) < 0) return text;
            var sb = new StringBuilder(text.Length * 4);
            using (var r = new StringReader(text))
            {
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    var t = line.Trim();
                    if (!t.StartsWith("!#include ", StringComparison.Ordinal)) { sb.Append(line).Append('\n'); continue; }
                    var name = t.Substring(10).Trim();
                    if (depth >= 2 || !IncludeName.IsMatch(name)) { sb.Append('!').Append(line).Append('\n'); continue; } // vira comentário
                    string part;
                    using (var resp = await Http.GetAsync(baseUrl + name).ConfigureAwait(false))
                    {
                        if (resp.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("redirecionada para endereço sem https");
                        resp.EnsureSuccessStatusCode();
                        part = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                    part = await ExpandIncludesAsync(part, baseUrl, depth + 1).ConfigureAwait(false);
                    sb.Append(ListDirectives.Begin).Append('\n').Append(part).Append('\n').Append(ListDirectives.End).Append('\n');
                    if (sb.Length > 30 * 1024 * 1024) throw new InvalidOperationException("lista grande demais");
                }
            }
            return sb.ToString();
        }

        /// <summary>Atualizar agora (menu ou configurações): na hora, sem esperar a folga.</summary>
        public async Task<UpdateResult> UpdateIfStaleAsync(Config cfg, bool force)
        {
            if (Interlocked.Exchange(ref _updating, 1) == 1) return UpdateResult.Failed;
            try
            {
                var r = await DownloadStaleAsync(cfg, force).ConfigureAwait(false);
                if (r == UpdateResult.Changed) LoadFromDisk(cfg, false);
                return r;
            }
            finally { Interlocked.Exchange(ref _updating, 0); }
        }

        /// <summary>
        /// Baixa as listas vencidas (7 dias desde a última conferência). Antes de baixar, pergunta ao servidor se a
        /// lista mudou (ETag/Last-Modified): sem mudança, nada é baixado, nem reinterpretado, nem remontado no motor.
        /// </summary>
        async Task<UpdateResult> DownloadStaleAsync(Config cfg, bool force)
        {
            Directory.CreateDirectory(Paths.Lists);
            bool changed = false, failed = false, asked = false;
            foreach (var list in Enabled(cfg))
            {
                var file = Path.Combine(Paths.Lists, list.Id + ".txt");
                bool exists = File.Exists(file);
                var meta = ListMeta.Read(file);
                var checkedAt = meta.Checked > DateTime.MinValue ? meta.Checked : exists ? File.GetLastWriteTime(file) : DateTime.MinValue;
                bool stale = !exists || (DateTime.Now - checkedAt).TotalHours >= list.MaxAgeHours;
                if (!force && !stale) continue;
                asked = true;
                bool done = false;
                foreach (var url in list.Urls)
                {
                    try
                    {
                        string text, etag, modified;
                        using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                        {
                            // Mesma lista, do mesmo endereço: só quer o arquivo se ele mudou. (Lista com "!#include":
                            // o arquivo principal quase nunca muda, os incluídos sim; baixa tudo e compara.)
                            bool includes = list.Id == "ubo-filters";
                            if (exists && meta.Url == url && !includes)
                            {
                                if (!string.IsNullOrEmpty(meta.ETag)) req.Headers.TryAddWithoutValidation("If-None-Match", meta.ETag);
                                if (!string.IsNullOrEmpty(meta.Modified)) req.Headers.TryAddWithoutValidation("If-Modified-Since", meta.Modified);
                            }
                            using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                            {
                                // Redirecionada para um endereço sem criptografia: alguém no meio do caminho poderia trocar a lista.
                                if (resp.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("redirecionada para endereço sem https");
                                if (resp.StatusCode == System.Net.HttpStatusCode.NotModified && exists && meta.Url == url && !includes)
                                {
                                    meta.Checked = DateTime.Now;
                                    ListMeta.Write(file, meta);
                                    done = true;
                                    break; // não mudou: o arquivo e o cache continuam valendo
                                }
                                resp.EnsureSuccessStatusCode();
                                text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                                etag = includes ? null : resp.Headers.ETag?.ToString();
                                modified = includes ? null : resp.Content.Headers.LastModified?.ToString("R");
                            }
                            if (includes) text = await ExpandIncludesAsync(text, url.Substring(0, url.LastIndexOf('/') + 1), 0).ConfigureAwait(false);
                        }
                        if (text.Length < 1000) continue; // resposta suspeita (página de erro)
                        // Servidor sem ETag, mas o conteúdo é o mesmo: não regrava (a assinatura das listas não muda).
                        bool same = false;
                        if (exists) { try { same = File.ReadAllText(file, Encoding.UTF8) == text; } catch { } }
                        if (!same)
                        {
                            AtomicFile.Write(file, text, Encoding.UTF8);
                            changed = true;
                        }
                        ListMeta.Write(file, new ListMeta { Url = url, ETag = etag, Modified = modified, Checked = DateTime.Now });
                        done = true;
                        break;
                    }
                    catch (Exception ex) { Log.Write("Falha ao baixar " + url + ": " + ex.Message); }
                }
                if (!done) failed = true;
            }
            if (asked && !changed && !failed) LastUpdate = DateTime.Now; // conferidas: continuam em dia
            return changed ? UpdateResult.Changed : failed ? UpdateResult.Failed : UpdateResult.Unchanged;
        }

        static IEnumerable<FilterList> Enabled(Config cfg)
        {
            foreach (var l in AllLists)
            {
                bool on = l.Category == "ads" ? cfg.ListAds
                        : l.Category == "trackers" ? cfg.ListTrackers
                        : l.Category == "annoyances" ? cfg.ListAnnoyances
                        : l.Category == "regional" ? cfg.ListRegional
                        : l.Category == "ubo" ? cfg.ListUBlock
                        : cfg.ListMalware;
                if (on) yield return l;
            }
        }

        /// <summary>Quanto tempo levou a última carga das listas, e de onde veio (para o "Sobre").</summary>
        public string LastLoadInfo { get; private set; } = "";

        /// <summary>
        /// Assinatura só da parte das listas que vai para o motor (domínios, exceções e regras de endereço). Se uma
        /// lista mudou só em regras de esconder elementos ou scriptlets (a "quick-fixes" do uBlock, quase todo dia), ela
        /// não muda, e as regras do motor nem são remontadas. Soma de hashes: não depende da ordem dos itens.
        /// </summary>
        static string NetSignatureOf(FilterSet set)
        {
            ulong Fnv(string x, ulong salt)
            {
                ulong h = 14695981039346656037UL ^ salt;
                foreach (char c in x) { h ^= c; h *= 1099511628211UL; }
                return h;
            }
            ulong Sum(IEnumerable<string> items, ulong salt, out int count)
            {
                ulong acc = 0; count = 0;
                foreach (var x in items) { acc += Fnv(x, salt); count++; }
                return acc;
            }
            var a = Sum(set.Blocked, 1, out int na);
            var b = Sum(set.Allowed, 2, out int nb);
            var c = Sum(set.PageAllowed, 3, out int nc);
            var d = Sum(set.UrlRules, 4, out int nd);
            return "rede " + na + "/" + nb + "/" + nc + "/" + nd + " " + a.ToString("x16") + b.ToString("x16") + c.ToString("x16") + d.ToString("x16");
        }

        /// <summary>Assinatura das listas no disco, conhecida logo no começo da carga (antes de o resultado ficar pronto).</summary>
        public string PendingSignature { get; private set; }
        readonly TaskCompletionSource<bool> _signatureKnown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>As regras +js destas listas, lidas antes do resto (null: não há cópia delas; vêm com as listas).</summary>
        public string EarlyScriptlets { get; private set; }
        /// <summary>
        /// Abertura com o bloqueio já dentro do motor: ler as listas inteiras (uns 0,3 s de um núcleo, com muita memória
        /// pedida) espera a janela aparecer e a primeira página ser pedida, para não disputar com elas. As regras +js e a assinatura,
        /// de que ela precisa antes, são lidas já; as de esconder anúncios chegam enquanto ela é baixada. Null: não espera.
        /// (Até a 1.5.155 esperava a página terminar, e numa página rápida o anúncio aparecia antes de ser escondido.)
        /// </summary>
        public Task<bool> HoldUntil; // resultado: a página está esperando pelas listas?
        /// <summary>Terminado quando PendingSignature já diz de que listas se trata (poucos ms depois de Start).</summary>
        public Task SignatureKnown => _signatureKnown.Task;

        void LoadFromDisk(Config cfg, bool deferDomains)
        {
            bool lowered = false;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var files = Enabled(cfg).Select(l => Path.Combine(Paths.Lists, l.Id + ".txt")).ToList();
                var signature = FilterCache.Signature(files, out var newest);
                PendingSignature = files.Any(File.Exists) ? signature : null;
                if (PendingSignature != null) EarlyScriptlets = FilterCache.ReadScripts(signature);
                _signatureKnown.TrySetResult(true);
                var hold = HoldUntil;
                HoldUntil = null; // (só a carga da abertura)
                if (hold != null && deferDomains && EarlyScriptlets != null)
                {
                    Task.WaitAny(new Task[] { hold }, 600);
                    if (!(hold.IsCompleted && hold.Result))
                    {
                        // Ninguém espera por elas: a janela e a página passam na frente (importa com dois núcleos).
                        lowered = true;
                        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                    }
                }
                // Nenhuma lista mudou desde a última vez: lê o resultado pronto em vez de reinterpretar o texto.
                var set = FilterCache.TryLoad(signature, !deferDomains);
                bool fromCache = set != null;
                if (set == null)
                {
                    // Interpretar o texto é o trabalho mais pesado do Akauan (uns 2 s de um núcleo). Na fila de folga, vai
                    // em ritmo lento; na abertura (cache ausente ou leitor novo), com prioridade abaixo do normal, para
                    // a janela e as páginas passarem na frente.
                    if (!Idle.OnIdleThread && Thread.CurrentThread.Priority == ThreadPriority.Normal)
                    {
                        lowered = true;
                        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                    }
                    set = new FilterSet(160000);
                    foreach (var d in Starter) set.Blocked.Add(d);
                    var enabled = Enabled(cfg).ToList();
                    for (int fi = 0; fi < files.Count; fi++)
                    {
                        var file = files[fi];
                        if (!File.Exists(file)) continue;
                        var dir = enabled[fi].Ubo ? new ListDirectives() : null;
                        set.SkipServices = StoreServices.AppliesTo(enabled[fi]);
                        using (var r = new StreamReader(file, Encoding.UTF8, false, 1 << 16))
                        {
                            string line;
                            int n = 0;
                            while ((line = r.ReadLine()) != null)
                            {
                                if ((++n & 63) == 0) Idle.Pace();
                                if (dir != null && !dir.Accept(line)) continue; // bloco de outro navegador ou do celular
                                ParseLine(line, set);
                            }
                        }
                    }
                    // As próprias só sem as listas do uBlock, que já trazem as mesmas regras (e as mantêm em dia).
                    // Regras próprias para um serviço específico: fora da versão da Loja (e as equivalentes das listas
                    // também: ver StoreServices).
                    set.SkipServices = false;
                    if (cfg.ListAds && !cfg.ListUBlock && !Packaged.Yes) foreach (var line in OwnRules) ParseLine(line, set);
                    // "$badfilter": a lista desliga uma regra de outra lista.
                    if (set.BadFilters != null)
                    {
                        set.UrlRules.RemoveAll(set.BadFilters.Contains);
                        set.PopupRules.RemoveAll(set.BadFilters.Contains);
                        // Domínio inteiro ("||ads.com^", "||ads.com^$3p"): sai da lista de domínios.
                        foreach (var b in set.BadFilters)
                        {
                            if (!b.StartsWith("||", StringComparison.Ordinal)) continue;
                            int c = b.IndexOf('^');
                            if (c < 3) continue;
                            var tail = b.Substring(c + 1);
                            if (tail.Length == 0 || (tail[0] == '$' && tail.Substring(1).Split(',').All(o => NetOptionsOk.Contains(o))))
                                set.Blocked.Remove(b.Substring(2, c - 2).ToLowerInvariant());
                        }
                        set.BadFilters = null;
                    }
                    set.UrlRules = set.UrlRules.Distinct(StringComparer.Ordinal).ToList();
                    set.PopupRules = set.PopupRules.Distinct(StringComparer.Ordinal).ToList();
                    // Exceções vencem bloqueios exatos.
                    foreach (var a in set.Allowed) set.Blocked.Remove(a);
                    PruneCovered(set.Blocked);
                    set.Finish();
                    BuildScriptletData(set); // vai junto no cache: a abertura seguinte não refaz
                    // As regras +js cruas (23 mil sites com as listas do uBlock) não servem mais: tudo está nos dados
                    // prontos. Fora da memória e do cache.
                    set.Scriptlets = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                    set.NetSignature = NetSignatureOf(set);
                }
                set.Signature = files.Any(File.Exists) ? signature : null;
                _set = set;
                // As conferidas sem mudança (.meta) ficam para quando alguém pedir a data: 11 leituras a menos na abertura.
                if (newest > _lastUpdate) _lastUpdate = newest;
                _metaFiles = files;
                LastLoadInfo = (fromCache ? L.T("lidas do cache em ") : L.T("interpretadas em ")) + sw.ElapsedMilliseconds + " ms" +
                               (set.DomainsLoaded ? "" : L.T("; domínios só quando o bloqueio do Akauan precisar"));
                Startup.Mark("listas " + (fromCache ? "(cache)" : "(texto)"));
                lock (_cssCache) _cssCache.Clear();
                _ready.TrySetResult(true);
                Changed?.Invoke();
                // Guarda o resultado para a próxima abertura (depois de liberar as páginas: não atrasa nada).
                if (!fromCache && files.Any(File.Exists)) FilterCache.Save(set, signature);
                if (PendingSignature != null && EarlyScriptlets != set.ScriptletData) FilterCache.SaveScripts(signature, EarlyScriptlets = set.ScriptletData ?? "");
            }
            catch (Exception ex) { Log.Write("Falha ao processar listas: " + ex); }
            finally
            {
                if (lowered) try { Thread.CurrentThread.Priority = ThreadPriority.Normal; } catch { }
                _ready.TrySetResult(false);
            }
        }

        // ------------------------------------------------------------------ Interpretação das regras

        static readonly string[] UnsupportedCosmetic =
        {
            ":-abp-", ":has-text(", ":upward(", ":xpath(", ":matches-css", ":remove(", ":style(",
            ":min-text-length(", ":watch-attr(", ":others(", ":matches-path(", ":matches-attr(",
            ":matches-prop(", ":remove-attr(", ":remove-class(", ":contains(", ":nth-ancestor(",
        };

        static readonly HashSet<string> NetOptionsOk = new HashSet<string>(StringComparer.Ordinal)
        {
            "third-party", "3p", "important", "all",
        };

        static void ParseLine(string raw, FilterSet set)
        {
            var line = raw.Trim();
            if (line.Length < 4 || line[0] == '!' || line[0] == '[') return;
            if (line[0] == '#' && !line.StartsWith("##", StringComparison.Ordinal) && !line.StartsWith("#@#", StringComparison.Ordinal)) return; // comentário de arquivo hosts

            // Regras cosméticas (esconder elementos).
            int hh = line.IndexOf("##", StringComparison.Ordinal);
            if (hh >= 0)
            {
                ParseCosmetic(line, hh, set);
                return;
            }
            int ex = line.IndexOf("#@#", StringComparison.Ordinal);
            if (ex >= 0)
            {
                ParseCosmeticException(line, ex, set);
                return;
            }
            if (line.IndexOf("#?#", StringComparison.Ordinal) >= 0 ||
                line.IndexOf("#$#", StringComparison.Ordinal) >= 0 || line.IndexOf("#%#", StringComparison.Ordinal) >= 0) return;

            // Formato hosts: "0.0.0.0 dominio".
            if (line.StartsWith("0.0.0.0 ", StringComparison.Ordinal) || line.StartsWith("127.0.0.1 ", StringComparison.Ordinal))
            {
                var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && IsDomain(parts[1]) && parts[1] != "localhost" &&
                    !(set.SkipServices && StoreServices.Is(parts[1].ToLowerInvariant()))) set.Blocked.Add(parts[1].ToLowerInvariant());
                return;
            }

            // "$badfilter": desliga a mesma regra (sem esta opção), venha de que lista vier.
            int dl = line.IndexOf("badfilter", StringComparison.Ordinal) > 0 ? line.LastIndexOf('$') : -1;
            if (dl > 0)
            {
                var bopts = line.Substring(dl + 1).Split(',');
                if (Array.IndexOf(bopts, "badfilter") >= 0)
                {
                    // Em qualquer posição ("$badfilter,third-party"): a regra desligada é a mesma sem essa opção.
                    var others = bopts.Where(o => o != "badfilter").ToArray();
                    var orig = line.Substring(0, dl) + (others.Length > 0 ? "$" + string.Join(",", others) : "");
                    if (orig.Length > 0)
                    {
                        if (set.BadFilters == null) set.BadFilters = new HashSet<string>(StringComparer.Ordinal);
                        set.BadFilters.Add(orig);
                        // Versão da Loja: a regra desligada pode ter sido guardada sem os serviços de StoreServices.
                        var trimmed = Packaged.Yes ? StoreServices.Trim(orig) : null;
                        if (trimmed != null) set.BadFilters.Add(trimmed);
                    }
                    return;
                }
            }

            string full = line;
            bool exception = line.StartsWith("@@", StringComparison.Ordinal);
            if (exception) line = line.Substring(2);
            else if (set.SkipServices)
            {
                full = line = StoreServices.Trim(line);
                if (line == null) return;
            }
            int caret = line.StartsWith("||", StringComparison.Ordinal) ? line.IndexOf('^') : -1;
            var dom = caret >= 3 ? line.Substring(2, caret - 2).ToLowerInvariant() : "";
            if (caret < 3 || !IsDomain(dom)) { AddUrlRule(full, set); return; } // regra com caminho ou curinga
            var rest = line.Substring(caret + 1);
            if (rest.Length == 0)
            {
                (exception ? set.Allowed : set.Blocked).Add(dom);
                return;
            }
            if (rest[0] != '$') { AddUrlRule(full, set); return; } // regra com caminho
            var opts = rest.Substring(1).Split(',');
            if (exception)
            {
                // @@||site^$document = bloqueio desativado nesse site.
                if (opts.Length == 1 && (opts[0] == "document" || opts[0] == "doc")) set.PageAllowed.Add(dom);
                // @@||site^$generichide / $elemhide = regras de ocultação desligadas nesse site (evita quebrar a página).
                else if (opts.All(o => o == "generichide" || o == "ghide")) set.GenericHideSites.Add(dom);
                else if (opts.All(o => o == "elemhide" || o == "ehide")) set.ElemHideSites.Add(dom);
                else if (opts.All(o => NetOptionsOk.Contains(o))) set.Allowed.Add(dom);
                else AddUrlRule(full, set); // exceção com tipo ou site ($script,domain=...)
                return;
            }
            if (opts.All(o => NetOptionsOk.Contains(o))) set.Blocked.Add(dom);
            else AddUrlRule(full, set); // domínio com tipo ou site ($script,domain=...), ou $popup
        }

        /// <summary>Guarda a regra de endereço se o Akauan sabe aplicá-la (a interpretação de verdade é feita depois).</summary>
        static void AddUrlRule(string line, FilterSet set)
        {
            var r = UrlMatcher.Parse(line);
            if (r == null) return;
            if ((r.Types & ReqType.AllRequests) != 0) set.UrlRules.Add(line);
            if ((r.Types & ReqType.Popup) != 0 && !r.Exception) set.PopupRules.Add(line);
        }

        static bool SupportedSelector(string sel)
        {
            if (sel.Length == 0 || sel[0] == '+' || sel[0] == '^' || sel[0] == '@' || sel.IndexOf('{') >= 0 || sel.IndexOf('}') >= 0 ||
                sel.IndexOf("/*", StringComparison.Ordinal) >= 0 || sel.Length > 2000) return false;
            foreach (var bad in UnsupportedCosmetic)
                if (sel.IndexOf(bad, StringComparison.Ordinal) >= 0) return false;
            return true;
        }


        /// <summary>Classe ou id que o elemento precisa ter para a regra genérica valer (".anuncio", "#banner").</summary>
        public static string GenericKey(string sel)
        {
            // Mesmo resultado da expressão ^[a-zA-Z0-9*]*([.#])([A-Za-z0-9_-]+), sem o custo da Regex
            // (roda para cada regra genérica das listas).
            int i = 0, n = sel.Length;
            while (i < n && (IsAsciiAlnum(sel[i]) || sel[i] == '*')) i++;
            if (i >= n || (sel[i] != '.' && sel[i] != '#')) return null;
            int start = i + 1, j = start;
            while (j < n && (IsAsciiAlnum(sel[j]) || sel[j] == '_' || sel[j] == '-')) j++;
            return j > start ? sel.Substring(i, j - i) : null;
        }

        static bool IsAsciiAlnum(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');

        public static string GenericKeyRegex(string sel) // referência, só para os testes (criada só aqui, não na abertura)
        {
            var m = System.Text.RegularExpressions.Regex.Match(sel, @"^[a-zA-Z0-9*]*([.#])([A-Za-z0-9_-]+)");
            return m.Success ? m.Groups[1].Value + m.Groups[2].Value : null;
        }

        static void ParseCosmeticException(string line, int ex, FilterSet set)
        {
            var sel = line.Substring(ex + 3).Trim();
            if (sel.Length == 0) return;
            var domains = line.Substring(0, ex);
            if (domains.Length == 0) { set.GenericExceptions.Add(sel); return; }
            foreach (var d0 in domains.Split(','))
            {
                var d = d0.Trim().ToLowerInvariant();
                if (d.Length == 0 || d[0] == '~') continue;
                if (!set.SiteExceptions.TryGetValue(d, out var hs)) set.SiteExceptions[d] = hs = new HashSet<string>(StringComparer.Ordinal);
                hs.Add(sel);
            }
        }

        /// <summary>
        /// "site.com,~sub.site.com##regra": vale no site, menos naquela parte. Vira uma exceção só dali. (As negações que não
        /// são parte de nenhum dos sites, como "site.com,~google.com", não mudam nada.)
        /// </summary>
        static void KeepOut(string domains, string sel, FilterSet set)
        {
            if (domains.IndexOf('~') < 0) return;
            var all = domains.Split(',').Select(d => d.Trim().ToLowerInvariant()).Where(d => d.Length > 1).ToList();
            foreach (var d in all.Where(d => d[0] == '~').Select(d => d.Substring(1)))
            {
                var labels = d.Split('.');
                if (!all.Any(p => p[0] != '~' && (d.EndsWith("." + p, StringComparison.Ordinal) ||
                        (p.EndsWith(".*", StringComparison.Ordinal) && Array.IndexOf(labels, p.Substring(0, p.Length - 2)) is int i && i >= 0 && i < labels.Length - 1)))) continue;
                if (!set.SiteExceptions.TryGetValue(d, out var hs)) set.SiteExceptions[d] = hs = new HashSet<string>(StringComparer.Ordinal);
                hs.Add(sel);
            }
        }

        static void ParseCosmetic(string line, int hh, FilterSet set)
        {
            var sel = line.Substring(hh + 2).Trim();
            if (sel.StartsWith("+js(", StringComparison.Ordinal))
            {
                ParseScriptlet(line.Substring(0, hh), sel, set);
                return;
            }
            if (!SupportedSelector(sel)) return;
            if (hh == 0)
            {
                // Genérica: guardada pelo índice; seletores sem classe/id no início ficam de fora
                // (seriam testados contra todos os elementos de toda página).
                var key = GenericKey(sel);
                if (key == null) return;
                if (!set.GenericLists.TryGetValue(key, out var gl)) set.GenericLists[key] = gl = new List<string>();
                if (gl.Count < 200 && !gl.Contains(sel)) gl.Add(sel); // a mesma regra costuma vir em mais de uma lista
                return;
            }
            var domains = line.Substring(0, hh);
            if (domains.EndsWith("#", StringComparison.Ordinal)) return; // "#@#" e afins
            KeepOut(domains, sel, set);
            foreach (var d0 in domains.Split(','))
            {
                var d = d0.Trim().ToLowerInvariant();
                if (d.Length == 0 || d[0] == '~' || d.IndexOf('/') >= 0 || (set.SkipServices && StoreServices.Is(d))) continue;
                if (!set.CosmeticLists.TryGetValue(d, out var list)) set.CosmeticLists[d] = list = new List<string>();
                if (list.Count < 2000 && !list.Contains(sel)) list.Add(sel);
            }
        }

        static void ParseScriptlet(string domains, string sel, FilterSet set)
        {
            // Sem site (valeria em toda a internet): fora, por segurança e por CPU. Defesa desconhecida: fora.
            if (domains.Length == 0 || domains.EndsWith("#", StringComparison.Ordinal) || !Scriptlets.TryParse(sel, out _)) return;
            KeepOut(domains, sel, set);
            foreach (var d0 in domains.Split(','))
            {
                var d = d0.Trim().ToLowerInvariant();
                if (d.Length == 0 || d[0] == '~' || d.IndexOf('/') >= 0 || (set.SkipServices && StoreServices.Is(d))) continue;
                if (!set.Scriptlets.TryGetValue(d, out var list)) set.Scriptlets[d] = list = new List<string>();
                if (list.Count < 100 && !list.Contains(sel)) list.Add(sel);
            }
        }

        /// <summary>
        /// Tira domínios que já estão cobertos por um domínio-pai também bloqueado ("x.rastreio.com" quando
        /// "rastreio.com" já está). O resultado do bloqueio é o mesmo, com menos memória e menos regras no motor.
        /// </summary>
        internal static int PruneCovered(HashSet<string> blocked)
        {
            var drop = new List<string>();
            foreach (var d in blocked)
            {
                int dot = d.IndexOf('.');
                while (dot >= 0)
                {
                    int next = d.IndexOf('.', dot + 1);
                    if (next < 0) break; // não sobe até o domínio de topo (".com")
                    if (blocked.Contains(d.Substring(dot + 1))) { drop.Add(d); break; }
                    dot = next;
                }
            }
            foreach (var d in drop) blocked.Remove(d);
            return drop.Count;
        }

        /// <summary>Monta, uma vez, os dados das regras +js para o script das páginas (já sem as exceções).</summary>
        /// <summary>
        /// Monta, uma vez, os dados das regras +js para o script das páginas (já sem as exceções). Formato compacto,
        /// lido por scriptlets.js sem interpretar a tabela inteira:
        ///   "\nsite\tN" para cada site, depois "\n#N\t[regras em JSON]" para cada conjunto de regras diferente.
        /// Muitos sites usam o mesmo conjunto (as listas do uBlock têm milhares de sites de vídeo pirata com as
        /// mesmas regras): cada conjunto vai uma vez só. Com as listas do uBlock, são uns 23 mil sites.
        /// </summary>
        internal static void BuildScriptletData(FilterSet set)
        {
            var packed = new List<KeyValuePair<string, string>>();
            long size = 0;
            var one = new StringBuilder();
            int count = 0;
            // Exceção feita só para uma parte de um site com regra ("sub.site.com#@#+js(...)"): vai como uma regra "!", e o
            // script tira a do site de cima.
            var undo = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var kv in set.SiteExceptions)
            {
                var js = kv.Value.Where(x => x.StartsWith("+js(", StringComparison.Ordinal)).ToList();
                if (js.Count == 0) continue;
                var above = Above(kv.Key).Where(set.Scriptlets.ContainsKey).SelectMany(k => set.Scriptlets[k]).ToList();
                js = js.Where(x => x == "+js()" ? above.Count > 0 : above.Contains(x)).ToList();
                if (js.Count > 0) undo[kv.Key] = js;
            }
            var keys = set.Scriptlets.Keys.Union(undo.Keys).ToList();
            keys.Sort(StringComparer.Ordinal);
            foreach (var key in keys)
            {
                if (!set.Scriptlets.TryGetValue(key, out var values)) values = new List<string>();
                undo.TryGetValue(key, out var not);
                if (key.IndexOf('\t') >= 0 || key.IndexOf('\n') >= 0 || key.StartsWith("#", StringComparison.Ordinal)) continue;
                // Endereço com acento escrito como tal: o site sempre chega ao script em ASCII ("xn--..."), então essa
                // regra nunca valeria (e o texto deixaria de ser só ASCII). Fica de fora.
                if (key.Any(ch => ch > 0x7E)) continue;
                if (IsPageAllowed(key, set)) continue;
                var ex = Excepted(set, key);
                if (ex.Contains("+js()")) { if (not == null) continue; values = new List<string>(); not = new List<string> { "+js()" }; } // "#@#+js()": todas desligadas nesse site
                one.Clear();
                int n = 0;
                foreach (var raw in values)
                {
                    if (ex.Contains(raw) || !Scriptlets.TryParse(raw, out var rule)) continue;
                    one.Append(n++ == 0 ? "[[" : ",[");
                    for (int i = 0; i < rule.Count; i++) { if (i > 0) one.Append(','); JsonString(one, rule[i]); }
                    one.Append(']');
                }
                foreach (var raw in not ?? new List<string>())
                {
                    var rule = new List<string>();
                    if (raw != "+js()" && !Scriptlets.TryParse(raw, out rule)) continue;
                    one.Append(n++ == 0 ? "[[\"!\"" : ",[\"!\"");
                    foreach (var a in rule) { one.Append(','); JsonString(one, a); }
                    one.Append(']');
                }
                if (n == 0) continue;
                one.Append(']');
                var text = one.ToString();
                packed.Add(new KeyValuePair<string, string>(key, text));
                size += text.Length;
                count += n;
            }
            if (size > 64 * 1024 * 1024) { Log.Write("Regras +js grandes demais: ignoradas"); packed.Clear(); count = 0; }
            var data = Scriptlets.Pack(packed);
            set.ScriptletData = data;
            set.ScriptletRuleCount = count;
        }

        /// <summary>Os endereços acima de um: "a.b.com" dá "a.*", "b.com", "b.*", "com" (as chaves que o scriptlets.js consulta).</summary>
        static IEnumerable<string> Above(string host)
        {
            for (string h = host; ;)
            {
                int dot = h.IndexOf('.');
                if (dot < 0) yield break;
                yield return h.Substring(0, dot) + ".*";
                h = h.Substring(dot + 1);
                yield return h;
            }
        }

        /// <summary>Texto como string JSON (sem quebras de linha nem tabulações cruas: o formato acima depende disso).</summary>
        static void JsonString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c < 0x20 || c == '\u2028' || c == '\u2029') sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            sb.Append('"');
        }

        /// <summary>Quantas regras +js valem para este endereço (para o diagnóstico).</summary>
        public int ScriptletCount(string host)
        {
            var data = _set?.ScriptletData;
            if (string.IsNullOrEmpty(data) || string.IsNullOrEmpty(host)) return 0;
            var ids = new List<string>();
            var labels = host.Split('.');
            for (int i = 0; i < labels.Length; i++)
            {
                foreach (var k in i < labels.Length - 1 ? new[] { string.Join(".", labels, i, labels.Length - i), labels[i] + ".*" } : new[] { labels[i] })
                {
                    var part = Scriptlets.Find(data, k);
                    if (part != null && !ids.Contains(part)) ids.Add(part);
                }
            }
            var rules = new List<object[]>();
            foreach (var part in ids)
            {
                try { if (Json.S.DeserializeObject(part) is object[] a) rules.AddRange(a.OfType<object[]>().Where(r => r.Length > 0)); } catch { }
            }
            // As exceções ("!") não são regras: tiram as iguais a elas, ou todas (como no scriptlets.js).
            var not = rules.Where(r => r[0] as string == "!").ToList();
            if (not.Any(r => r.Length == 1)) return 0;
            return rules.Count(r => r[0] as string != "!" && !not.Any(x => x.Skip(1).SequenceEqual(r)));
        }

        static bool IsDomain(string d)
        {
            if (d.Length < 3 || d.Length > 253 || d[0] == '.' || d[0] == '-' || d.IndexOf('.') < 0) return false;
            foreach (var c in d)
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || (c >= 'A' && c <= 'Z'))) return false;
            return true;
        }

        // ------------------------------------------------------------------ Consultas

        /// <summary>Decide se uma requisição deve ser bloqueada. Roda em toda requisição: precisa ser barato.</summary>
        // Os domínios da lista fixa do Akauan (anúncios e rastreadores grandes) não podem ser liberados por
        // exceções das listas baixadas: uma exceção feita para um site específico, ou para bloqueio por DNS,
        // não pode abrir a porta para os anúncios do Google em todos os sites.
        static readonly HashSet<string> StarterSet = new HashSet<string>(Starter, StringComparer.Ordinal);

        static string FindSuffix(HashSet<string> hs, string host, bool toTld = false)
        {
            if (hs.Count == 0 || string.IsNullOrEmpty(host)) return null;
            string h = host;
            while (true)
            {
                if (hs.Contains(h)) return h;
                int dot = h.IndexOf('.');
                if (dot < 0 || (!toTld && h.IndexOf('.', dot + 1) < 0)) return null;
                h = h.Substring(dot + 1);
            }
        }

        public bool ShouldBlock(string reqHost, string pageHost, bool isDocument, bool embedsOnDemand)
        {
            if (reqHost.Length == 0 || reqHost == pageHost) return false;
            var set = _set;
            if (!set.DomainsLoaded) _ = EnsureDomainsAsync(); // rede de segurança: a lista fixa vale enquanto isso
            if (IsPageAllowed(pageHost, set)) return false;
            if (isDocument && Url.Registrable(reqHost) == Url.Registrable(pageHost)) return false;
            if (FindSuffix(StarterSet, reqHost) != null) return true;

            bool blocked = false;
            string h = reqHost;
            while (true)
            {
                if (set.Allowed.Contains(h)) return false;
                if (!blocked && set.Blocked.Contains(h)) blocked = true;
                int dot = h.IndexOf('.');
                if (dot < 0 || h.IndexOf('.', dot + 1) < 0) break; // não sobe até o domínio de topo
                h = h.Substring(dot + 1);
            }
            if (blocked) return true;

            if (embedsOnDemand)
            {
                var pr = Url.Registrable(pageHost);
                foreach (var e in EmbedScriptHosts)
                    if (reqHost == e && pr != "twitter.com" && pr != "x.com") return true;
            }
            return false;
        }

        /// <summary>
        /// Decide o pedido com tudo o que as listas sabem: domínios inteiros e regras de endereço (que valem também
        /// para o próprio site, como "/zoneload/"). rule: a regra de endereço que decidiu (para o diagnóstico).
        /// </summary>
        public bool Decide(string url, string reqHost, string pageHost, ReqType type, bool isDocument, bool embedsOnDemand, out string rule)
        {
            rule = null;
            bool domain = ShouldBlock(reqHost, pageHost, isDocument, embedsOnDemand);
            var set = _set;
            var m = set.Matchers;
            if (m == null)
            {
                // Primeira consulta depois de carregar: monta as regras em segundo plano (até lá, só domínios).
                if (set.DomainsLoaded && Interlocked.Exchange(ref set.UrlBuildStarted, 1) == 0) Task.Run(() => set.BuildUrl());
                return domain;
            }
            if (reqHost.Length == 0 || pageHost.Length == 0 || IsPageAllowed(pageHost, set)) return domain;
            int party = reqHost == pageHost ? 1 : 0; // 0: só descobre se é de outro site quando alguma regra perguntar
            if (domain)
            {
                if (FindSuffix(StarterSet, reqHost) != null) return true; // a lista fixa vence as exceções (como no motor)
                var ex = m.Except.Find(url, reqHost, pageHost, type, ref party);
                if (ex == null) return true;
                rule = L.T("exceção ") + ex.Text;
                return false;
            }
            var b = m.Block.Find(url, reqHost, pageHost, type, ref party);
            if (b == null) return false;
            if (!b.Important && m.Except.Find(url, reqHost, pageHost, type, ref party) != null) return false;
            rule = b.Text;
            return true;
        }

        /// <summary>Janela nova (pop-up) para este endereço é propaganda conhecida? Devolve a regra, ou null.</summary>
        public string PopupRule(string url, string pageHost)
        {
            var set = _set;
            if (set.PopupRules.Count == 0 || string.IsNullOrEmpty(url) || IsPageAllowed(pageHost ?? "", set)) return null;
            var host = Url.Host(url);
            if (host.Length == 0) return null;
            int party = 0;
            return set.PopupMatcher().Find(url, host, pageHost ?? "", ReqType.Popup, ref party)?.Text;
        }

        /// <summary>Regras de endereço em uso (0 enquanto não foram lidas do disco).</summary>
        public int UrlRuleCount { get { var set = _set; return set?.Matchers != null ? set.Matchers.Block.Count + set.Matchers.Except.Count : 0; } }

        /// <summary>Por que este pedido foi (ou não) bloqueado nesta página. Para o diagnóstico.</summary>
        public string Explain(string reqHost, string pageHost)
        {
            EnsureDomains();
            var set = _set;
            var pa = FindSuffix(set.PageAllowed, pageHost, true);
            if (pa != null) return L.T("liberado: a página inteira foi liberada por uma regra das listas (") + pa + ")";
            var st = FindSuffix(StarterSet, reqHost);
            if (st != null) return L.T("bloqueado (lista fixa do Akauan: ") + st + ")";
            var al = FindSuffix(set.Allowed, reqHost);
            if (al != null) return L.T("LIBERADO por exceção das listas (") + al + ")";
            var bl = FindSuffix(set.Blocked, reqHost);
            if (bl != null) return L.T("bloqueado (") + bl + ")";
            return L.T("não está nas listas");
        }

        /// <summary>Situação do site nas listas. Para o diagnóstico.</summary>
        public string PageInfo(string host)
        {
            var set = _set;
            var parts = new List<string>();
            var pa = FindSuffix(set.PageAllowed, host, true);
            if (pa != null) parts.Add(L.T("página liberada por regra $document (") + pa + ")");
            if (InSites(set.GenericHideSites, host)) parts.Add(L.T("regras genéricas de ocultação desligadas ($generichide)"));
            if (InSites(set.ElemHideSites, host)) parts.Add(L.T("todas as regras de ocultação desligadas ($elemhide)"));
            return parts.Count == 0 ? L.T("nenhuma exceção para este site") : string.Join("; ", parts);
        }

        static bool IsPageAllowed(string host, FilterSet set)
        {
            if (set.PageAllowed.Count == 0) return false;
            string h = host;
            while (true)
            {
                if (set.PageAllowed.Contains(h)) return true;
                int dot = h.IndexOf('.');
                if (dot < 0) return false;
                h = h.Substring(dot + 1);
            }
        }

        readonly Dictionary<string, string> _cssCache = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>CSS com as regras cosméticas específicas do site.</summary>
        public string CosmeticCss(string host)
        {
            if (string.IsNullOrEmpty(host)) return "";
            lock (_cssCache)
            {
                if (_cssCache.TryGetValue(host, out var cached)) return cached;
            }
            var set = _set;
            var sb = new StringBuilder();
            if (InSites(set.ElemHideSites, host)) return "";
            var seen = Excepted(set, host);
            foreach (var b in AlwaysOn) seen.Add(b); // evita duplicar
            if (!InSites(set.GenericHideSites, host))
                foreach (var b in AlwaysOn) sb.Append(b).Append("{display:none!important}\n");
            string h = host;
            while (true)
            {
                Append(set, h, sb, seen);
                int dot = h.IndexOf('.');
                if (dot > 0) Append(set, h.Substring(0, dot) + ".*", sb, seen); // regras do tipo "google.*"
                if (dot < 0) break;
                h = h.Substring(dot + 1);
            }
            var css = sb.ToString();
            lock (_cssCache)
            {
                // Listas trocadas enquanto esta conta era feita: o resultado é das antigas e não fica guardado.
                if (!ReferenceEquals(_set, set)) return css;
                if (_cssCache.Count > 500) _cssCache.Clear();
                _cssCache[host] = css;
            }
            return css;
        }

        // Poucas regras sem classe/id no início, mas que pegam espaços de anúncio do Google em quase todo site.
        static readonly string[] AlwaysOn =
        {
            "[id^=\"div-gpt-ad\"]", "[id^=\"google_ads_iframe\"]", "[id^=\"gpt-ad-\"]", "ins.adsbygoogle",
            // Espaços que o próprio site marca como anúncio para leitores de tela (UOL e outros).
            "[aria-label=\"publicidade\" i]", "[aria-label=\"anúncio\" i]", "[aria-label=\"anuncio\" i]",
            "[aria-label=\"advertisement\" i]", "[aria-label=\"publicidad\" i]",
            // Aviso de bloqueador do Google ("Podemos exibir anúncios para você?"), inclusive o desenhado pela
            // própria página quando o script do Google é bloqueado. (O de consentimento de cookies é outro: fica.)
            ".fc-ab-root",
        };

        static bool InSites(HashSet<string> sites, string host)
        {
            if (sites.Count == 0 || string.IsNullOrEmpty(host)) return false;
            string h = host;
            while (true)
            {
                if (sites.Contains(h)) return true;
                int dot = h.IndexOf('.');
                if (dot < 0) return false;
                h = h.Substring(dot + 1);
            }
        }

        /// <summary>Seletores que não devem ser aplicados neste site (regras de exceção "#@#").</summary>
        static HashSet<string> Excepted(FilterSet set, string host)
        {
            var hs = new HashSet<string>(set.GenericExceptions, StringComparer.Ordinal);
            string h = host;
            while (true)
            {
                if (set.SiteExceptions.TryGetValue(h, out var e)) hs.UnionWith(e);
                int dot = h.IndexOf('.');
                if (dot < 0) break;
                h = h.Substring(dot + 1);
            }
            return hs;
        }

        /// <summary>
        /// CSS das regras genéricas que se aplicam às classes e ids que a página informou ter.
        /// Chamado algumas vezes por página, com poucas dezenas de nomes por vez.
        /// </summary>
        /// <summary>O site aceita as regras genéricas (classes e ids)? ($generichide ou $elemhide desligam.)</summary>
        public bool AllowsGeneric(string host)
        {
            var set = _set;
            // (Sem olhar se as regras genéricas já carregaram: elas podem chegar depois de a página abrir.)
            return !InSites(set.GenericHideSites, host) && !InSites(set.ElemHideSites, host);
        }

        public string GenericCss(string host, IEnumerable<string> tokens)
        {
            var set = _set;
            if (set.Generic.Count == 0 || InSites(set.GenericHideSites, host) || InSites(set.ElemHideSites, host)) return "";
            // Exceções: as gerais direto do conjunto das listas (sem copiá-lo a cada lote) e as do site, que quase
            // nunca existem, numa lista curta montada só se alguma classe tiver regra.
            List<HashSet<string>> siteEx = null;
            bool exReady = false;
            var sb = new StringBuilder();
            foreach (var t in tokens)
            {
                if (t == null || !set.Generic.TryGetValue(t, out var sels)) continue;
                if (!exReady)
                {
                    exReady = true;
                    for (string h = host; ;)
                    {
                        if (set.SiteExceptions.TryGetValue(h, out var e)) (siteEx ?? (siteEx = new List<HashSet<string>>())).Add(e);
                        int dot = h.IndexOf('.');
                        if (dot < 0) break;
                        h = h.Substring(dot + 1);
                    }
                }
                foreach (var sel in sels.IndexOf('\n') < 0 ? new[] { sels } : sels.Split('\n'))
                {
                    if (set.GenericExceptions.Contains(sel)) continue;
                    if (siteEx != null && siteEx.Any(x => x.Contains(sel))) continue;
                    sb.Append(sel).Append("{display:none!important}\n");
                }
            }
            return sb.ToString();
        }

        static void Append(FilterSet set, string key, StringBuilder sb, HashSet<string> seen)
        {
            if (!set.Cosmetic.TryGetValue(key, out var sels)) return;
            foreach (var s in sels.Split('\n'))
            {
                if (!seen.Add(s)) continue;
                // Uma regra por seletor: se um for inválido, só ele é ignorado.
                sb.Append(s).Append("{display:none!important}\n");
            }
        }
    }
}
