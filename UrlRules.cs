// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;

namespace Pluma
{
    partial class MainForm
    {
        /// <summary>O vídeo vazio (gerado com o FFmpeg: 16x16, preto, 1 s, áudio mudo).</summary>
        internal const string BlankMp4Base64 = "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OHg4ZGN0PTEgY3FtPTAgZGVhZHpvbmU9MjEsMTEgZmFzdF9wc2tpcD0xIGNocm9tYV9xcF9vZmZzZXQ9LTQgdGhyZWFkcz0xIGxvb2thaGVhZF90aHJlYWRzPTEgc2xpY2VkX3RocmVhZHM9MCBucj0wIGRlY2ltYXRlPTEgaW50ZXJsYWNlZD0wIGJsdXJheV9jb21wYXQ9MCBjb25zdHJhaW5lZF9pbnRyYT0wIGJmcmFtZXM9OCBiX3B5cmFtaWQ9MiBiX2FkYXB0PTIgYl9iaWFzPTAgZGlyZWN0PTMgd2VpZ2h0Yj0xIG9wZW5fZ29wPTAgd2VpZ2h0cD0yIGtleWludD0yNTAga2V5aW50X21pbj0yIHNjZW5lY3V0PTQwIGludHJhX3JlZnJlc2g9MCByY19sb29rYWhlYWQ9NjAgcmM9Y3JmIG1idHJlZT0xIGNyZj0yMy4wIHFjb21wPTAuNjAgcXBtaW49MCBxcG1heD02OSBxcHN0ZXA9NCBpcF9yYXRpbz0xLjQwIGFxPTE6MS4yMACAAAAAEWWIgQAC+c/+99S3zLLuByOBARggBwEYIAcBGCAHARggBwAAAApBmggtiCuc//7wARggBwEYIAcBGCAHARggBw==";
    }

    /// <summary>Tipo do pedido, como as listas o chamam ($script, $image...).</summary>
    [Flags]
    enum ReqType
    {
        None = 0, Other = 1, Script = 2, Image = 4, Stylesheet = 8, Xhr = 16, Subdocument = 32, Media = 64,
        Font = 128, Websocket = 256, Ping = 512, Object = 1024, Popup = 2048,
        AllRequests = Other | Script | Image | Stylesheet | Xhr | Subdocument | Media | Font | Websocket | Ping | Object,
    }

    /// <summary>Uma regra de endereço das listas, já interpretada ("||servidor.com/library/*.mp4$media").</summary>
    sealed class UrlRule
    {
        public string Text;                 // como veio na lista (para o diagnóstico)
        public string[] Segs;               // o padrão partido nos "*"
        public bool HostAnchor, StartAnchor, EndAnchor, MatchCase, Important, Exception;
        public bool Mp4;                    // a regra é para vídeo de propaganda ($media, $mp4, troca por vídeo vazio)
        public ReqType Types;
        public int Party;                   // 0 qualquer, 1 só do próprio site, 3 só de outros sites
        public string[] OnDomains, NotDomains;
    }

    /// <summary>
    /// Regras de endereço (com caminho, curingas e opções), além dos domínios inteiros. Sem elas, anúncio entregue
    /// pelo próprio site ou por um servidor que também serve conteúdo (o vídeo de propaganda de sites grandes) passava.
    /// Cada regra fica guardada sob um pedaço do endereço que ela exige ("library", "zoneload"); para cada pedido
    /// o Akauan olha só as regras dos pedaços que o endereço tem, como o uBlock faz. São poucas comparações por pedido.
    /// </summary>
    sealed class UrlMatcher
    {
        readonly Dictionary<int, UrlRule[]> _byToken = new Dictionary<int, UrlRule[]>();
        readonly Dictionary<string, UrlRule[]> _byDomain = new Dictionary<string, UrlRule[]>(StringComparer.Ordinal);
        UrlRule[] _loose = new UrlRule[0];  // sem pedaço nem domínio: testadas sempre (poucas)
        // Um bit por pedaço que tem regra (8 KB): 9 em cada 10 pedaços de um endereço são descartados aqui,
        // sem consultar o dicionário.
        readonly ulong[] _bits = new ulong[1024];
        string _pageOf;                     // última página consultada...
        UrlRule[] _pageRules;               // ...e as regras presas ao site dela (quase sempre nenhuma)
        public int Count { get; private set; }
        public int LooseCount => _loose.Length;

        // ------------------------------------------------------------------ Interpretação

        static readonly Dictionary<string, ReqType> TypeNames = new Dictionary<string, ReqType>(StringComparer.Ordinal)
        {
            { "script", ReqType.Script }, { "image", ReqType.Image }, { "stylesheet", ReqType.Stylesheet }, { "css", ReqType.Stylesheet },
            { "xmlhttprequest", ReqType.Xhr }, { "xhr", ReqType.Xhr }, { "subdocument", ReqType.Subdocument }, { "frame", ReqType.Subdocument },
            { "media", ReqType.Media }, { "font", ReqType.Font }, { "websocket", ReqType.Websocket }, { "ping", ReqType.Ping },
            { "beacon", ReqType.Ping }, { "object", ReqType.Object }, { "object-subrequest", ReqType.Object }, { "other", ReqType.Other },
            { "popup", ReqType.Popup }, { "popunder", ReqType.Popup },
        };

        /// <summary>
        /// Trocas por "nada" que o Akauan imita (script vazio, imagem transparente, vídeo vazio). Regras que trocam por
        /// um substituto que finge ser a biblioteca do anúncio (o do Google IMA, por exemplo) ficam de fora: sem o
        /// substituto, o player de vídeo do site travaria esperando.
        /// </summary>
        static readonly HashSet<string> NoopResources = new HashSet<string>(StringComparer.Ordinal)
        {
            "noopjs", "noop.js", "noopmp3-0.1s", "noop-0.1s.mp3", "noopmp4-1s", "noop-1s.mp4", "1x1.gif", "1x1-transparent.gif",
            "2x2.png", "2x2-transparent.png", "3x2.png", "3x2-transparent.png", "32x32.png", "32x32-transparent.png",
            "noopframe", "noop.html", "nooptext", "noop.txt", "noopcss", "noop.css", "empty", "none",
            "abp-resource:blank-js", "abp-resource:blank-mp4", "abp-resource:blank-mp3", "abp-resource:blank-text",
            "abp-resource:blank-css", "abp-resource:blank-html", "abp-resource:1x1-transparent-gif",
            "abp-resource:2x2-transparent-png", "abp-resource:3x2-transparent-png", "abp-resource:32x32-transparent-png",
        };

        /// <summary>
        /// Interpreta uma regra de rede. null: regra que o Akauan não entende (melhor deixar passar do que bloquear
        /// errado: regex, troca de cabeçalhos, $csp, $removeparam, $denyallow e companhia).
        /// </summary>
        public static UrlRule Parse(string line)
        {
            if (string.IsNullOrEmpty(line)) return null;
            var r = new UrlRule { Text = line };
            if (line.StartsWith("@@", StringComparison.Ordinal)) { r.Exception = true; line = line.Substring(2); }
            string pattern = line, opts = null;
            int dollar = line.LastIndexOf('$');
            if (dollar >= 0)
            {
                pattern = line.Substring(0, dollar);
                opts = line.Substring(dollar + 1);
            }
            bool literalRegex = false;
            if (pattern.Length > 1 && pattern[0] == '/' && pattern[pattern.Length - 1] == '/')
            {
                // Expressão regular. As que são só um texto ("/zoneload/", "/\/ads\//") viram texto comum;
                // as de verdade ficam de fora (caras de testar a cada pedido, e raras nas listas).
                var body = pattern.Substring(1, pattern.Length - 2).Replace("\\/", "/").Replace("\\.", ".").Replace("\\-", "-");
                if (body.Length < 3 || body.IndexOfAny(new[] { '[', ']', '(', ')', '{', '}', '*', '+', '?', '|', '^', '$', '\\' }) >= 0) return null;
                pattern = body;
                literalRegex = true;
            }
            ReqType pos = ReqType.None, neg = ReqType.None;
            if (opts != null)
            {
                foreach (var raw in opts.Split(','))
                {
                    var o = raw.Trim();
                    if (o.Length == 0) continue;
                    bool not = o[0] == '~';
                    var name = not ? o.Substring(1) : o;
                    int eq = name.IndexOf('=');
                    var key = eq >= 0 ? name.Substring(0, eq) : name;
                    var val = eq >= 0 ? name.Substring(eq + 1) : "";
                    if (TypeNames.TryGetValue(key, out var t)) { if (not) neg |= t; else { pos |= t; if (t == ReqType.Media) r.Mp4 = true; } continue; }
                    switch (key)
                    {
                        case "third-party": case "3p": r.Party = not ? 1 : 3; continue;
                        case "first-party": case "1p": r.Party = not ? 3 : 1; continue;
                        case "match-case": r.MatchCase = true; continue;
                        case "important": r.Important = true; continue;
                        case "all": pos |= ReqType.AllRequests | ReqType.Popup; continue;
                        case "domain": case "from":
                            if (not || val.Length == 0) return null;
                            var on = new List<string>(); var off = new List<string>();
                            foreach (var d in val.Split('|'))
                            {
                                var dd = d.Trim().ToLowerInvariant();
                                if (dd.Length == 0) continue;
                                if (dd[0] == '~') { if (dd.Length > 1) off.Add(dd.Substring(1)); }
                                else on.Add(dd);
                            }
                            if (on.Count == 0 && off.Count == 0) return null;
                            r.OnDomains = on.Count > 0 ? on.ToArray() : null;
                            r.NotDomains = off.Count > 0 ? off.ToArray() : null;
                            continue;
                        case "redirect-rule": return null; // só redireciona o que outra regra já bloqueou
                        case "empty": if (not) return null; continue;
                        case "mp4": if (not) return null; pos |= ReqType.Media; r.Mp4 = true; continue;
                        case "redirect": case "rewrite":
                        {
                            int colon = val.StartsWith("abp-resource:", StringComparison.Ordinal) ? -1 : val.LastIndexOf(':');
                            if (not || !NoopResources.Contains(colon > 0 ? val.Substring(0, colon) : val)) return null;
                            if (val.IndexOf("mp4", StringComparison.Ordinal) >= 0) r.Mp4 = true;
                            continue;
                        }
                    }
                    return null; // opção desconhecida ou que muda outra coisa ($csp, $removeparam, $document...)
                }
            }
            r.Types = pos != ReqType.None ? pos & ~neg : neg != ReqType.None ? ReqType.AllRequests & ~neg : ReqType.AllRequests;
            if (r.Types == ReqType.None) return null;

            // Padrão: âncoras e curingas.
            var p = pattern;
            if (literalRegex) { /* texto em qualquer lugar do endereço: sem âncoras */ }
            else if (p.StartsWith("||", StringComparison.Ordinal)) { r.HostAnchor = true; p = p.Substring(2); }
            else if (p.StartsWith("|", StringComparison.Ordinal)) { r.StartAnchor = true; p = p.Substring(1); }
            if (!literalRegex && p.EndsWith("|", StringComparison.Ordinal)) { r.EndAnchor = true; p = p.Substring(0, p.Length - 1); }
            if (p.StartsWith("*", StringComparison.Ordinal)) { r.HostAnchor = r.StartAnchor = false; p = p.TrimStart('*'); }
            if (p.EndsWith("*", StringComparison.Ordinal)) { r.EndAnchor = false; p = p.TrimEnd('*'); }
            if (p.IndexOf('|') >= 0 || p.IndexOf(' ') >= 0) return null;
            if (!r.MatchCase) p = p.ToLowerInvariant();
            r.Segs = p.Length == 0 ? new string[0] : p.Split(new[] { '*' }, StringSplitOptions.RemoveEmptyEntries);
            // Sem padrão e sem domínio: valeria para tudo (o que só faz sentido com $domain).
            if (r.Segs.Length == 0 && r.OnDomains == null && !r.Exception) return null;
            if (r.HostAnchor && r.Segs.Length == 0) return null;
            return r;
        }

        // ------------------------------------------------------------------ Índice

        static bool TokenChar(char c) => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '%' || (c >= 'A' && c <= 'Z');

        static int Hash(string s, int start, int end)
        {
            unchecked
            {
                int h = (int)2166136261;
                for (int i = start; i < end; i++)
                {
                    char c = s[i];
                    if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                    h = (h ^ c) * 16777619;
                }
                return h;
            }
        }

        /// <summary>Pedaços do padrão que com certeza aparecem inteiros no endereço (candidatos a índice).</summary>
        static IEnumerable<(int hash, int len)> Tokens(UrlRule r)
        {
            for (int si = 0; si < r.Segs.Length; si++)
            {
                var s = r.Segs[si];
                int i = 0;
                while (i < s.Length)
                {
                    if (!TokenChar(s[i])) { i++; continue; }
                    int a = i;
                    while (i < s.Length && TokenChar(s[i])) i++;
                    int b = i;
                    // Começo: precisa de um separador antes, ou da âncora (||, |) no começo do padrão.
                    bool okStart = a > 0 || (si == 0 && (r.HostAnchor || r.StartAnchor));
                    // Fim: separador depois, ou a âncora de fim.
                    bool okEnd = b < s.Length || (si == r.Segs.Length - 1 && r.EndAnchor);
                    if (okStart && okEnd) yield return (Hash(s, a, b), b - a);
                }
            }
        }

        static readonly HashSet<int> Weak = new HashSet<int>(new[] { "http", "https", "www", "com", "js", "net", "org", "br", "gif", "png", "jpg", "jpeg", "webp", "css", "min", "api", "v1", "v2", "v3", "id", "php", "html", "json", "images", "image", "img", "static", "cdn", "assets", "content", "search", "watch", "media", "video", "videos", "js2", "lib", "dist", "src", "data", "true", "false", "en", "pt" }.Select(w => Hash(w, 0, w.Length)));

        public static UrlMatcher Build(IEnumerable<UrlRule> rules)
        {
            var m = new UrlMatcher();
            var list = rules.Where(r => r != null).ToList();
            var freq = new Dictionary<int, int>();
            var cands = new List<(int hash, int len)>[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                cands[i] = Tokens(list[i]).ToList();
                foreach (var t in cands[i]) { freq.TryGetValue(t.hash, out int f); freq[t.hash] = f + 1; }
            }
            var tok = new Dictionary<int, List<UrlRule>>();
            var dom = new Dictionary<string, List<UrlRule>>(StringComparer.Ordinal);
            var loose = new List<UrlRule>();
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (cands[i].Count > 0)
                {
                    // O pedaço mais raro: menos regras para testar em cada pedido que o tiver.
                    // (Pedaço de uma letra só, como o "b" de "/b/s/beacon", só quando não há outro.)
                    var best = cands[i].OrderBy(t => (t.len < 2 ? 2000000 : 0) + (Weak.Contains(t.hash) ? 1000000 : 0) + freq[t.hash]).ThenByDescending(t => t.len).First();
                    if (!tok.TryGetValue(best.hash, out var l)) tok[best.hash] = l = new List<UrlRule>();
                    l.Add(r);
                }
                else if (r.OnDomains != null)
                {
                    foreach (var d in r.OnDomains)
                    {
                        if (!dom.TryGetValue(d, out var l)) dom[d] = l = new List<UrlRule>();
                        l.Add(r);
                    }
                }
                else loose.Add(r);
            }
            foreach (var kv in tok)
            {
                m._byToken[kv.Key] = kv.Value.ToArray();
                m._bits[(kv.Key & 0xFFFF) >> 6] |= 1UL << (kv.Key & 63);
            }
            foreach (var kv in dom) m._byDomain[kv.Key] = kv.Value.ToArray();
            m._loose = loose.ToArray();
            m.Count = list.Count;
            return m;
        }

        // ------------------------------------------------------------------ Consulta

        /// <summary>
        /// A primeira regra que vale para o pedido (null: nenhuma). party: 0 = ainda não se sabe se o pedido é de
        /// outro site (só é calculado se alguma regra perguntar); volta preenchido para a consulta seguinte.
        /// Nada é alocado para a grande maioria dos pedidos (os que não têm nenhuma regra candidata).
        /// </summary>
        public UrlRule Find(string url, string reqHost, string pageHost, ReqType type, ref int party)
        {
            if (Count == 0) return null;
            int hs = url.IndexOf("://", StringComparison.Ordinal);
            if (hs < 0) return null;
            hs += 3;
            int he = hs;
            while (he < url.Length) { char c = url[he]; if (c == '/' || c == '?' || c == '#' || c == ':') break; he++; }

            var q = new Query { Url = url, Hs = hs, He = he, ReqHost = reqHost, PageHost = pageHost, Type = type, Party = party };
            UrlRule hit = null;
            // Pedaços do endereço.
            int i = 0, tokens = 0, len = url.Length;
            var bits = _bits;
            while (i < len && tokens < 96 && hit == null)
            {
                if (!TokenChar(url[i])) { i++; continue; }
                int h;
                unchecked
                {
                    h = (int)2166136261;
                    for (; i < len; i++)
                    {
                        char c = url[i];
                        if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                        else if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '%')) break;
                        h = (h ^ c) * 16777619;
                    }
                }
                tokens++;
                if ((bits[(h & 0xFFFF) >> 6] & (1UL << (h & 63))) == 0) continue;
                if (!_byToken.TryGetValue(h, out var bucket)) continue;
                foreach (var r in bucket) if (Applies(r, ref q)) { hit = r; break; }
            }
            // Regras presas a um site (sem pedaço próprio): as do site da página, guardadas da consulta anterior.
            if (hit == null && _byDomain.Count > 0 && pageHost.Length > 0)
            {
                var rules = _pageRules;
                if (!ReferenceEquals(_pageOf, pageHost))
                {
                    List<UrlRule> l = null;
                    for (string h = pageHost; ;)
                    {
                        if (_byDomain.TryGetValue(h, out var bucket)) (l ?? (l = new List<UrlRule>())).AddRange(bucket);
                        int dot = h.IndexOf('.');
                        // "$domain=google.*" e "www.google.*": valem para google.com, google.com.br...
                        foreach (var w in FilterEngine.Wild(h)) if (_byDomain.TryGetValue(w, out var wild)) (l ?? (l = new List<UrlRule>())).AddRange(wild);
                        if (dot < 0) break;
                        h = h.Substring(dot + 1);
                    }
                    rules = l?.ToArray();
                    _pageRules = rules;
                    _pageOf = pageHost;
                }
                if (rules != null) foreach (var r in rules) if (Applies(r, ref q)) { hit = r; break; }
            }
            if (hit == null) foreach (var r in _loose) if (Applies(r, ref q)) { hit = r; break; }
            party = q.Party;
            return hit;
        }

        /// <summary>O pedido em consulta. O endereço em minúsculas só é criado se alguma regra chegar a compará-lo.</summary>
        struct Query
        {
            public string Url, Lower, ReqHost, PageHost;
            public int Hs, He, Party;
            public ReqType Type;
        }

        static bool Applies(UrlRule r, ref Query q)
        {
            if ((r.Types & q.Type) == 0) return false;
            if (r.Party != 0)
            {
                if (q.Party == 0)
                    q.Party = q.ReqHost == q.PageHost || Pluma.Url.Registrable(q.ReqHost) == Pluma.Url.Registrable(q.PageHost) ? 1 : 3;
                if (r.Party != q.Party) return false;
            }
            if (r.OnDomains != null && !AnyDomain(r.OnDomains, q.PageHost)) return false;
            if (r.NotDomains != null && AnyDomain(r.NotDomains, q.PageHost)) return false;
            if (r.MatchCase) return Matches(r, q.Url, q.Hs, q.He);
            return Matches(r, q.Lower ?? (q.Lower = Lower(q.Url)), q.Hs, q.He);
        }

        /// <summary>O endereço em minúsculas; o próprio texto, sem copiar, se já não tem maiúsculas (o caso comum).</summary>
        static string Lower(string url)
        {
            for (int i = 0; i < url.Length; i++) { char c = url[i]; if ((c >= 'A' && c <= 'Z') || c > 127) return url.ToLowerInvariant(); }
            return url;
        }

        /// <summary>No máximo um ponto (sem alocar nada: roda a cada pedido de rede).</summary>
        static bool AtMostOneDot(string s)
        {
            int a = s.IndexOf('.');
            return a < 0 || s.IndexOf('.', a + 1) < 0;
        }

        /// <summary>O site da página é um destes (ou subdomínio)? "exemplo.*" vale para qualquer final.</summary>
        static bool AnyDomain(string[] list, string host)
        {
            foreach (var d in list)
            {
                if (d.EndsWith(".*", StringComparison.Ordinal))
                {
                    var b = d.Substring(0, d.Length - 1); // "exemplo."
                    string h = host;
                    while (true)
                    {
                        if (h.StartsWith(b, StringComparison.Ordinal))
                        {
                            var rest = h.Substring(b.Length);
                            if (rest.Length > 0 && AtMostOneDot(rest)) return true;
                        }
                        int dot = h.IndexOf('.');
                        if (dot < 0) break;
                        h = h.Substring(dot + 1);
                    }
                    continue;
                }
                if (host.Length == d.Length ? host == d
                    : host.Length > d.Length && host.EndsWith(d, StringComparison.Ordinal) && host[host.Length - d.Length - 1] == '.')
                    return true;
            }
            return false;
        }

        public static bool Matches(UrlRule r, string url, int hs, int he)
        {
            var segs = r.Segs;
            if (segs.Length == 0) return true;
            if (r.HostAnchor)
            {
                for (int c = hs; c < he; c++)
                    if ((c == hs || url[c - 1] == '.') && From(r, url, c, true)) return true;
                return false;
            }
            return From(r, url, 0, r.StartAnchor);
        }

        static bool From(UrlRule r, string url, int start, bool anchored)
        {
            var segs = r.Segs;
            int pos = start, n = segs.Length;
            for (int i = 0; i < n; i++)
            {
                bool last = i == n - 1;
                if (i == 0 && anchored)
                {
                    int end = At(url, pos, segs[0]);
                    if (end < 0) return false;
                    if (last && r.EndAnchor) return end == url.Length;
                    pos = end;
                }
                else if (last && r.EndAnchor)
                {
                    for (int s = pos; s <= url.Length; s++)
                        if (At(url, s, segs[i]) == url.Length) return true;
                    return false;
                }
                else
                {
                    int end = Find(url, pos, segs[i]);
                    if (end < 0) return false;
                    pos = end;
                }
            }
            return true;
        }

        /// <summary>O pedaço casa a partir de pos? Devolve onde terminou, ou -1. "^" é separador ou o fim do endereço.</summary>
        static int At(string url, int pos, string seg)
        {
            int p = pos;
            for (int k = 0; k < seg.Length; k++)
            {
                char c = seg[k];
                if (c == '^')
                {
                    if (p == url.Length) continue; // fim do endereço vale como separador
                    if (!Separator(url[p])) return -1;
                    p++;
                    continue;
                }
                if (p >= url.Length || url[p] != c) return -1;
                p++;
            }
            return p;
        }

        static int Find(string url, int from, string seg)
        {
            // Pedaço sem "^": a procura de texto do próprio .NET, bem mais rápida que letra a letra.
            if (seg.IndexOf('^') < 0)
            {
                if (from >= url.Length) return -1;
                int at = url.IndexOf(seg, from, StringComparison.Ordinal);
                return at < 0 ? -1 : at + seg.Length;
            }
            // Atalho: o primeiro caractere comum do pedaço precisa aparecer.
            char first = seg[0];
            for (int s = from; s <= url.Length; s++)
            {
                if (first != '^' && (s >= url.Length || url[s] != first)) continue;
                int e = At(url, s, seg);
                if (e >= 0) return e;
            }
            return -1;
        }

        static bool Separator(char c) =>
            !((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.' || c == '%');
    }
}
