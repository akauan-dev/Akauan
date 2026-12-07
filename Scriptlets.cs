// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Pluma
{
    /// <summary>
    /// Regras "+js(...)" das listas (ideia do Brave e do uBlock Origin): pequenas defesas que rodam antes
    /// dos scripts do site e desarmam detectores de bloqueador e avisos por dentro. O código das defesas é
    /// fixo (scriptlets.js); das listas vêm só o nome da defesa e os parâmetros, como dados.
    /// </summary>
    static class Scriptlets
    {
        // Nome usado nas listas (e apelidos) → nome no scriptlets.js. Fora daqui: ignorada.
        static readonly Dictionary<string, string> Names = Build(
            "set-constant: set",
            "abort-on-property-read: aopr",
            "abort-on-property-write: aopw",
            "abort-current-script: acs abort-current-inline-script acis",
            "abort-on-stack-trace: aost",
            "no-setTimeout-if: nostif prevent-setTimeout setTimeout-defuser std",
            "no-setInterval-if: nosiif prevent-setInterval setInterval-defuser sid",
            "adjust-setTimeout: nano-setTimeout-booster nano-stb",
            "adjust-setInterval: nano-setInterval-booster nano-sib",
            "no-requestAnimationFrame-if: norafif prevent-requestAnimationFrame",
            "addEventListener-defuser: aeld prevent-addEventListener",
            "no-window-open-if: nowoif prevent-window-open window.open-defuser",
            "prevent-fetch: no-fetch-if",
            "no-xhr-if: prevent-xhr",
            "json-prune",
            "json-prune-fetch-response",
            "json-prune-xhr-response",
            "set-cookie",
            "set-local-storage-item",
            "set-session-storage-item",
            "remove-attr: ra",
            "remove-class: rc",
            "set-attr",
            "remove-node-text: rmnt",
            "noeval-if: prevent-eval-if",
            "prevent-refresh: refresh-defuser");

        static Dictionary<string, string> Build(params string[] lines)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var l in lines)
            {
                var p = l.Split(':');
                var main = p[0].Trim();
                d[main] = main;
                if (p.Length > 1)
                    foreach (var a in p[1].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) d[a] = main;
            }
            return d;
        }

        public const int MaxArgs = 8;
        const int MaxArgLength = 1000;

        /// <summary>Lê "+js(nome, arg1, arg2)". Falso se a defesa não existe no Akauan ou a regra é estranha.</summary>
        public static bool TryParse(string sel, out List<string> rule)
        {
            rule = null;
            if (sel == null || !sel.StartsWith("+js(", StringComparison.Ordinal) || !sel.EndsWith(")", StringComparison.Ordinal)) return false;
            var body = sel.Substring(4, sel.Length - 5);
            var parts = SplitArgs(body);
            if (parts == null || parts.Count == 0 || parts.Count > MaxArgs + 1) return false;
            var name = parts[0];
            if (name.EndsWith(".js", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 3);
            // "trusted-*" só valem em listas de confiança do próprio uBlock: aqui, nunca.
            if (!Names.TryGetValue(name, out var canonical)) return false;
            foreach (var a in parts) if (a.Length > MaxArgLength) return false;
            parts[0] = canonical;
            rule = parts;
            return true;
        }

        /// <summary>Separa os argumentos por vírgula (aceita "\," e argumentos entre aspas).</summary>
        static List<string> SplitArgs(string s)
        {
            var list = new List<string>();
            int i = 0, n = s.Length;
            while (true)
            {
                while (i < n && s[i] == ' ') i++;
                var sb = new StringBuilder();
                if (i < n && (s[i] == '"' || s[i] == '\'' || s[i] == '`'))
                {
                    char q = s[i++];
                    bool closed = false;
                    while (i < n)
                    {
                        char c = s[i];
                        if (c == '\\' && i + 1 < n && s[i + 1] == q) { sb.Append(q); i += 2; continue; }
                        if (c == q) { closed = true; i++; break; }
                        sb.Append(c); i++;
                    }
                    if (!closed) return null;
                    while (i < n && s[i] == ' ') i++;
                    list.Add(sb.ToString());
                    if (i >= n) break;
                    if (s[i] != ',') return null;
                    i++;
                    continue;
                }
                while (i < n)
                {
                    char c = s[i];
                    if (c == '\\' && i + 1 < n && s[i + 1] == ',') { sb.Append(','); i += 2; continue; }
                    if (c == ',') break;
                    sb.Append(c); i++;
                }
                list.Add(sb.ToString().Trim());
                if (i >= n) break;
                i++; // vírgula
            }
            return list;
        }

        static string _template;

        static string Template
        {
            get
            {
                if (_template != null) return _template;
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Pluma.scriptlets.js"))
                using (var r = new StreamReader(s))
                    return _template = ScriptText.Latin1(ScriptText.Compact(r.ReadToEnd()));
            }
        }

        /// <summary>
        /// Escreve os dados no comentário (veja o começo do scriptlets.js), numa passada só. A parte dos sites vai como
        /// está, menos as linhas que não serviriam: site com letra fora do ASCII (o endereço sempre chega ao script
        /// em ASCII, "xn--...") ou com "*/". Antes, uma linha dessas recusava a tabela inteira (um cache feito pela
        /// 1.5.55 ou 1.5.56 podia trazê-las), e as regras +js sumiam até a próxima atualização das listas. Nos
        /// conjuntos de regras, o que passa de U+007E vira \uXXXX (o JSON.parse desfaz) e "*/" vira "*\/" (o JSON lê
        /// "\/" como "/"). false: dados fora do formato.
        /// </summary>
        static bool WriteData(StringBuilder sb, string data)
        {
            int h0 = data.IndexOf('\n');
            if (h0 <= 0 || !int.TryParse(data.Substring(0, h0), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int len) ||
                len < 0 || h0 + len > data.Length) return false;
            int hend = h0 + len;
            // Sites: as linhas boas, uma a uma (o tamanho no começo é refeito se alguma ficar de fora).
            int headAt = sb.Length;
            sb.Append(len.ToString(System.Globalization.CultureInfo.InvariantCulture));
            int sitesAt = sb.Length, dropped = 0;
            for (int i = h0; i < hend; )
            {
                int e = data.IndexOf('\n', i + 1);
                if (e < 0 || e > hend) e = hend;
                bool ok = true;
                for (int k = i + 1; k < e; k++)
                {
                    char c = data[k];
                    if (c > 0x7E || (c == '/' && data[k - 1] == '*')) { ok = false; break; }
                }
                if (ok) sb.Append(data, i, e - i); else dropped++;
                i = e;
            }
            if (dropped > 0)
            {
                var fixedLen = (sb.Length - sitesAt).ToString(System.Globalization.CultureInfo.InvariantCulture);
                sb.Remove(headAt, sitesAt - headAt).Insert(headAt, fixedLen);
                Log.Write("Regras +js: " + dropped + " site(s) com endereço fora do formato ficaram de fora");
            }
            // Conjuntos de regras.
            for (int k = hend; k < data.Length; k++)
            {
                char c = data[k];
                if (c > 0x7E) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else if (c == '/' && k > hend && data[k - 1] == '*') sb.Append("\\/");
                else sb.Append(c);
            }
            return true;
        }

        /// <summary>Última montagem recusou os dados (o Diagnóstico mostra: as regras existem, mas não foram para as páginas).</summary>
        public static bool LastFailed { get; private set; }

        /// <summary>Script pronto para ir junto com o agente. Vazio quando não há regra.</summary>
        public static string Script(string data, IEnumerable<string> offSites)
        {
            LastFailed = false;
            if (string.IsNullOrEmpty(data)) return "";
            // O modelo já está em Latin-1 e os dados saem em ASCII: só a lista de sites desligados (pequena) passa pela
            // conversão. Tudo montado de uma vez, sem copiar o 1 MB de novo a cada troca.
            var tpl = Template.Replace("/*PLUMA_SL_OFF*/[]", ScriptText.Latin1(Json.Of(offSites.ToList())));
            const string mark = "/*PLUMA_SL_DATA*/";
            int at = tpl.IndexOf(mark, StringComparison.Ordinal);
            if (at < 0) return "";
            var sb = new StringBuilder(tpl.Length + data.Length + 4096);
            sb.Append(tpl, 0, at).Append("/*");
            if (!WriteData(sb, data))
            {
                LastFailed = true;
                Log.Write("Regras +js em formato inesperado: ficam para a próxima atualização das listas");
                return "";
            }
            sb.Append("*/").Append(tpl, at + mark.Length, tpl.Length - at - mark.Length);
            return sb.ToString();
        }
    }
}
