// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace Pluma
{
    /// <summary>
    /// Limpeza de links (ideias do Brave):
    ///  - pula redirecionamentos de rastreio (google.com/url?q=…, l.facebook.com/l.php?u=…): vai direto ao destino,
    ///    mais rápido e sem avisar o rastreador do clique;
    ///  - tira do endereço parâmetros que só servem para rastrear (utm_*, fbclid, gclid…).
    /// Roda só quando uma navegação começa: custo zero no resto do tempo.
    /// </summary>
    static class LinkCleaner
    {
        // Parâmetros que identificam você ou a campanha de onde veio o clique. Nenhum site precisa deles para funcionar.
        static readonly HashSet<string> Params = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "fbclid", "gclid", "gclsrc", "dclid", "gbraid", "wbraid", "msclkid", "yclid", "twclid", "ttclid",
            "igshid", "igsh", "mc_eid", "mc_cid", "_hsenc", "_hsmi", "__hssc", "__hstc", "__hsfp", "hsCtaTracking",
            "mkt_tok", "oly_anon_id", "oly_enc_id", "vero_id", "vero_conv", "_openstat", "ck_subscriber_id",
            "ml_subscriber", "ml_subscriber_hash", "rb_clickid", "s_cid", "wickedid", "_gl", "epik", "srsltid",
        };

        /// <summary>Para o script das páginas: tira do endereço, na chegada, o que não deu para tirar no caminho.</summary>
        public static List<string> ParamNames => Params.Select(p => p.ToLowerInvariant()).ToList();

        static bool IsTracking(string name) =>
            Params.Contains(name) || name.StartsWith("utm_", StringComparison.OrdinalIgnoreCase);

        /// <summary>Endereço limpo, ou null se não há nada a mudar.</summary>
        public static string Clean(string url)
        {
            if (!Url.IsWeb(url) || url.Length > 8192) return null;
            string cur = url;
            for (int i = 0; i < 3; i++) // um redirecionamento pode embrulhar outro
            {
                var next = Unwrap(cur);
                if (next == null) break;
                cur = next;
            }
            cur = StripParams(cur) ?? cur;
            return cur == url ? null : cur;
        }

        // ------------------------------------------------------------------ Redirecionamentos

        /// <summary>Destino real de um link de redirecionamento conhecido, ou null.</summary>
        public static string Unwrap(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
            var host = u.Host.ToLowerInvariant();
            var path = u.AbsolutePath;
            string param = null;

            if (IsGoogle(host) && path == "/url") param = Get(u, "q") ?? Get(u, "url");
            else if ((host == "www.youtube.com" || host == "youtube.com" || host == "m.youtube.com") && path == "/redirect") param = Get(u, "q");
            else if ((host == "l.facebook.com" || host == "lm.facebook.com" || host == "l.messenger.com") && path == "/l.php") param = Get(u, "u");
            else if ((host == "l.instagram.com" || host == "l.threads.net" || host == "l.threads.com") && path == "/") param = Get(u, "u");
            else if (host == "out.reddit.com") param = Get(u, "url");
            else if (host == "www.linkedin.com" && (path == "/redir/redirect" || path == "/safety/go")) param = Get(u, "url");
            else if ((host == "vk.com" || host == "m.vk.com") && path == "/away.php") param = Get(u, "to");
            else if (host == "slack-redir.net" && path == "/link") param = Get(u, "url");
            else if ((host == "duckduckgo.com" || host == "html.duckduckgo.com") && path == "/l/") param = Get(u, "uddg");
            else if (host == "t.umblr.com" && path == "/redirect") param = Get(u, "z");
            else if (host == "www.bing.com" && path == "/ck/a") param = BingTarget(Get(u, "u"));

            if (param == null) return null;
            param = param.Trim();
            // Só destinos web completos e bem formados. Qualquer outra coisa: segue o caminho normal.
            if (!Url.IsWeb(param) || param.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0) return null;
            if (!Uri.TryCreate(param, UriKind.Absolute, out var target) || target.Host.Length == 0) return null;
            return param;
        }

        static bool IsGoogle(string host)
        {
            // google.com, www.google.com.br, google.co.uk...
            var h = host.StartsWith("www.", StringComparison.Ordinal) ? host.Substring(4) : host;
            if (!h.StartsWith("google.", StringComparison.Ordinal)) return false;
            var tld = h.Substring(7);
            return tld == "com" || tld.StartsWith("com.", StringComparison.Ordinal) || tld.StartsWith("co.", StringComparison.Ordinal) ||
                   (tld.Length == 2 && tld.IndexOf('.') < 0);
        }

        static string BingTarget(string v)
        {
            // "a1" + endereço em base64 (variante para URLs).
            if (v == null || !v.StartsWith("a1", StringComparison.Ordinal) || v.Length > 6000) return null;
            var b = v.Substring(2).Replace('-', '+').Replace('_', '/');
            switch (b.Length % 4) { case 2: b += "=="; break; case 3: b += "="; break; case 1: return null; }
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(b)); }
            catch { return null; }
        }

        static string Get(Uri u, string name)
        {
            var q = u.Query;
            if (q.Length < 2) return null;
            foreach (var pair in q.Substring(1).Split('&'))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                if (pair.Substring(0, eq) == name) return WebUtility.UrlDecode(pair.Substring(eq + 1));
            }
            return null;
        }

        // ------------------------------------------------------------------ Parâmetros

        /// <summary>Endereço sem os parâmetros de rastreio, ou null se não havia nenhum.</summary>
        public static string StripParams(string url)
        {
            int q = url.IndexOf('?');
            if (q < 0) return null;
            int hash = url.IndexOf('#', q);
            var query = hash < 0 ? url.Substring(q + 1) : url.Substring(q + 1, hash - q - 1);
            var fragment = hash < 0 ? "" : url.Substring(hash);
            if (query.Length == 0) return null;
            var kept = new List<string>();
            bool removed = false;
            foreach (var pair in query.Split('&'))
            {
                int eq = pair.IndexOf('=');
                string name;
                try { name = Uri.UnescapeDataString(eq < 0 ? pair : pair.Substring(0, eq)); }
                catch { name = pair; }
                if (IsTracking(name)) { removed = true; continue; }
                kept.Add(pair);
            }
            if (!removed) return null;
            var baseUrl = url.Substring(0, q);
            return baseUrl + (kept.Count > 0 ? "?" + string.Join("&", kept) : "") + fragment;
        }
    }
}
