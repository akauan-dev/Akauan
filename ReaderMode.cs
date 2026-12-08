// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;

namespace Pluma
{
    /// <summary>
    /// Modo leitura (ideia do Firefox e do Safari): a notícia vira uma página limpa, só com título,
    /// texto e fotos. A página de leitura proíbe qualquer script (nem os do site, nem anúncios, nem
    /// vídeos embutidos), então a CPU fica praticamente parada enquanto você lê.
    /// A extração usa o Readability, o mesmo código do modo leitura do Firefox.
    /// </summary>
    static class ReaderMode
    {
        static string _template;

        static string Template
        {
            get
            {
                if (_template != null) return _template;
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Pluma.leitura.js"))
                using (var r = new StreamReader(s))
                    return _template = r.ReadToEnd();
            }
        }

        /// <summary>Script que extrai o texto principal (com as palavras filtradas já aplicadas).</summary>
        public static string Script(IEnumerable<string> filteredWords) =>
            Template.Replace("/*PLUMA_WORDS*/[]", Json.Of(WordFilter.ForAgent(filteredWords)));

        public sealed class Article
        {
            public string Title = "", Byline = "", Site = "", Content = "", Lang = "";
            public int Length, Removed;
        }

        /// <summary>Lê o resultado do script (ExecuteScriptAsync devolve o JSON entre aspas). Null se não deu.</summary>
        public static Article Parse(string scriptResult)
        {
            try
            {
                if (string.IsNullOrEmpty(scriptResult) || scriptResult == "null") return null;
                var json = scriptResult.StartsWith("\"", StringComparison.Ordinal) ? Json.S.Deserialize<string>(scriptResult) : scriptResult;
                if (!(Json.S.DeserializeObject(json) is Dictionary<string, object> d)) return null;
                if (!(d.TryGetValue("ok", out var ok) && ok is bool b && b)) return null;
                string S(string k) => d.TryGetValue(k, out var v) && v != null ? Convert.ToString(v) : "";
                int I(string k) { try { return d.TryGetValue(k, out var v) && v != null ? Convert.ToInt32(v) : 0; } catch { return 0; } }
                var a = new Article { Title = S("title"), Byline = S("byline"), Site = S("site"), Content = S("content"), Lang = S("lang"), Length = I("length"), Removed = I("removed") };
                return a.Content.Length == 0 ? null : a;
            }
            catch { return null; }
        }

        static string E(string s) => WebUtility.HtmlEncode(s ?? "");

        /// <summary>Página de leitura. Nenhum script roda nela (regra de segurança no próprio HTML).</summary>
        /// <summary>
        /// O texto extraído vai sem &lt;meta&gt; (um "refresh" mandaria a página de leitura para outro endereço), sem
        /// &lt;base&gt; e sem estilos embutidos (o &lt;style&gt; dentro de um desenho SVG escapa da limpeza do Readability).
        /// </summary>
        static readonly System.Text.RegularExpressions.Regex Strip = new System.Text.RegularExpressions.Regex(
            @"<style\b[\s\S]*?</style\s*>|<(meta|base|link)\b[^>]*>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        static string Clean(string html) => string.IsNullOrEmpty(html) ? "" : Strip.Replace(html, "");

        public static string Build(Article a, string originalUrl)
        {
            int minutes = Math.Max(1, (int)Math.Round(a.Length / 1100.0)); // ~200 palavras por minuto
            var lang = string.IsNullOrWhiteSpace(a.Lang) ? "pt-BR" : a.Lang;
            var meta = new List<string>();
            if (!string.IsNullOrWhiteSpace(a.Byline)) meta.Add(E(a.Byline.Trim()));
            meta.Add(minutes + L.T(" min de leitura"));
            // (O filtro de palavras age em silêncio: nada avisa que algo foi escondido.)
            var sb = new StringBuilder(a.Content.Length + 4096);
            sb.Append("<!doctype html><html lang=\"").Append(E(lang)).Append("\"><head><meta charset=\"utf-8\">")
              // Sem scripts, sem quadros embutidos, sem envio de formulários: só texto, imagens, vídeo e estilo.
              .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src https: http: data:; media-src https: http:; style-src 'unsafe-inline'; font-src https: data:; form-action 'none'; base-uri 'none'\">")
              .Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
              .Append("<title>").Append(E(a.Title)).Append("</title><style>").Append(Css).Append("</style></head><body><main><header>")
              .Append("<div class=\"site\">").Append(E(a.Site)).Append(L.T(" · modo leitura</div>"))
              .Append("<h1>").Append(E(a.Title)).Append("</h1>")
              .Append("<div class=\"meta\">").Append(string.Join(" · ", meta)).Append("</div></header><article>")
              .Append(Clean(a.Content))
              .Append(L.T("</article><footer>Modo leitura do Akauan · <a href=\"")).Append(E(originalUrl)).Append(L.T("\">Abrir a página original</a> · F9 volta</footer></main></body></html>"));
            return sb.ToString();
        }

        const string Css =
            ":root{color-scheme:light dark;--bg:#fbfaf7;--fg:#1d1d1f;--sub:#6e6e73;--link:#0b57d0;--rule:#e3e3e8}" +
            "@media (prefers-color-scheme:dark){:root{--bg:#1c1c1e;--fg:#e6e6e8;--sub:#9a9aa0;--link:#8ab4f8;--rule:#3a3a3c}}" +
            "html{background:var(--bg)}body{margin:0;background:var(--bg);color:var(--fg);font:20px/1.68 Georgia,'Times New Roman',serif;-webkit-font-smoothing:antialiased}" +
            "main{max-width:680px;margin:0 auto;padding:56px 22px 96px}" +
            ".site{font:600 13px/1.4 'Segoe UI',system-ui,sans-serif;color:var(--sub);text-transform:uppercase;letter-spacing:.07em}" +
            "h1{font:700 36px/1.18 'Segoe UI',system-ui,sans-serif;letter-spacing:-.01em;margin:.35em 0 .45em}" +
            ".meta{font:14px/1.5 'Segoe UI',system-ui,sans-serif;color:var(--sub);padding-bottom:20px;margin-bottom:30px;border-bottom:1px solid var(--rule)}" +
            "article h2,article h3,article h4{font-family:'Segoe UI',system-ui,sans-serif;line-height:1.3;margin:1.6em 0 .5em}" +
            "article h2{font-size:26px}article h3{font-size:22px}article p{margin:0 0 1.1em}" +
            "img,video,picture,svg{max-width:100%;height:auto;border-radius:6px}figure{margin:30px 0}" +
            "figcaption{font:14px/1.5 'Segoe UI',system-ui,sans-serif;color:var(--sub);margin-top:8px}" +
            "a{color:var(--link);text-underline-offset:2px}blockquote{margin:1.4em 0;padding:.1em 0 .1em 1.1em;border-left:3px solid var(--rule);color:var(--sub)}" +
            "pre,code{font-family:Consolas,monospace;font-size:.82em}pre{overflow:auto;padding:12px;border:1px solid var(--rule);border-radius:6px}" +
            "table{border-collapse:collapse;display:block;max-width:100%;overflow:auto;font-size:.85em}td,th{border:1px solid var(--rule);padding:6px 10px}" +
            "hr{border:0;border-top:1px solid var(--rule);margin:2em 0}ul,ol{padding-left:1.3em}li{margin:.3em 0}" +
            "footer{margin-top:56px;padding-top:18px;border-top:1px solid var(--rule);font:14px/1.5 'Segoe UI',system-ui,sans-serif;color:var(--sub)}";
    }
}
