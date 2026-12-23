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

        // ------------------------------------------------------------------ Dados das regras, encolhidos
        //
        // O script vai inteiro para cada página e cada quadro de outro site, e o motor o copia e lê antes de mostrar qualquer
        // coisa. Como texto ("site<tab>N" e as regras em JSON), as listas do uBlock davam 1,4 MB, que atrasavam cada página em
        // uns 18 ms e gastavam 6 MB nela, para quase nunca servir: poucos sites têm regra. Agora são uns 370 KB:
        //   linha 0: os sites, em 93 gavetas pela primeira das 5 letras do código deles (Code). Cada um ocupa 7 letras: as
        //            outras 4 do código e o número do conjunto de regras em 3 (Digit);
        //   linha 1: quantos sites há em cada gaveta; linha 2: quantos conjuntos há em cada bloco (separados por vírgula);
        //   depois: os blocos, um por linha, comprimidos (deflate, base64), com um conjunto por linha dentro.
        // Dois sites com o mesmo código é possível, mas raro: 1 chance em 150 mil por endereço consultado, e a consequência
        // seria uma defesa que não acha nada para fazer.

        const int Base = 93, BlockSize = 20 * 1024;

        /// <summary>Algarismo de 0 a 92 numa letra de "!" a "~", sem o "*" (os dados ficam num comentário).</summary>
        static char Digit(int n) => (char)(n + 33 < '*' ? n + 33 : n + 34);
        static int Value(char c) => c > '*' ? c - 34 : c - 33;

        static string Code(string host)
        {
            unchecked
            {
                uint h = 0x811c9dc5;
                foreach (char c in host) h = (h ^ c) * 0x01000193;
                h ^= h >> 16; h *= 0x85ebca6b; h ^= h >> 13; h *= 0xc2b2ae35; h ^= h >> 16;
                var r = new char[5];
                for (int i = 0; i < 5; i++) { r[i] = Digit((int)(h % Base)); h /= Base; }
                return new string(r);
            }
        }

        /// <summary>Junta tudo no formato acima. "sites": o conjunto de regras (JSON, uma linha) de cada site.</summary>
        public static string Pack(IEnumerable<KeyValuePair<string, string>> sites)
        {
            // Em ordem alfabética, conjuntos parecidos ficam lado a lado e comprimem melhor.
            var groups = sites.GroupBy(x => x.Value, x => x.Key, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
            if (groups.Count == 0) return "";
            var drawers = new List<string>[Base];
            for (int i = 0; i < Base; i++) drawers[i] = new List<string>();
            StringBuilder sizes = new StringBuilder(), blocks = new StringBuilder(), block = new StringBuilder();
            int inBlock = 0, id = 0;
            void Close()
            {
                if (inBlock == 0) return;
                sizes.Append(sizes.Length > 0 ? "," : "").Append(inBlock);
                using (var ms = new MemoryStream())
                {
                    var raw = Encoding.ASCII.GetBytes(block.ToString());
                    using (var z = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(raw, 0, raw.Length);
                    blocks.Append('\n').Append(Convert.ToBase64String(ms.ToArray()));
                }
                block.Clear(); inBlock = 0;
            }
            foreach (var g in groups)
            {
                var num = new string(new[] { Digit(id / (Base * Base)), Digit(id / Base % Base), Digit(id % Base) });
                foreach (var host in g) { var c = Code(host); drawers[Value(c[0])].Add(c.Substring(1) + num); }
                id++;
                foreach (char c in g.Key) { if (c > 0x7E) block.Append("\\u").Append(((int)c).ToString("x4")); else block.Append(c); } // (o JSON desfaz)
                block.Append('\n');
                inBlock++;
                if (block.Length > BlockSize) Close();
            }
            Close();
            foreach (var d in drawers) d.Sort(StringComparer.Ordinal);
            return string.Concat(drawers.SelectMany(d => d)) + "\n" + string.Join(",", drawers.Select(d => d.Count)) + "\n" + sizes + blocks;
        }

        /// <summary>As regras de um site (JSON), ou null. O mesmo caminho do scriptlets.js; aqui, só para o diagnóstico.</summary>
        public static string Find(string data, string host)
        {
            int n0 = data.IndexOf('\n'), n1 = data.IndexOf('\n', n0 + 1), n2 = data.IndexOf('\n', n1 + 1);
            if (n0 < 7 || n1 < 0 || n2 < 0) return null;
            var code = Code(host);
            var counts = data.Substring(n0 + 1, n1 - n0 - 1).Split(',').Select(x => int.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToList();
            int at = counts.Take(Value(code[0])).Sum() * 7, stop = at + counts[Value(code[0])] * 7;
            while (at < stop && string.CompareOrdinal(data, at, code, 1, 4) != 0) at += 7;
            if (at >= stop) return null;
            int id = (Value(data[at + 4]) * Base + Value(data[at + 5])) * Base + Value(data[at + 6]);
            int from = n2 + 1;
            foreach (var s in data.Substring(n1 + 1, n2 - n1 - 1).Split(','))
            {
                int end = data.IndexOf('\n', from), k = int.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
                if (end < 0) end = data.Length;
                if (id < k)
                    using (var z = new System.IO.Compression.DeflateStream(new MemoryStream(Convert.FromBase64String(data.Substring(from, end - from))), System.IO.Compression.CompressionMode.Decompress))
                    using (var r = new StreamReader(z, Encoding.ASCII)) return r.ReadToEnd().Split('\n')[id];
                id -= k; from = end + 1;
            }
            return null;
        }

        /// <summary>Última montagem recusou os dados (o Diagnóstico mostra: as regras existem, mas não foram para as páginas).</summary>
        public static bool LastFailed { get; private set; }

        /// <summary>Script pronto para ir junto com o agente. Vazio quando não há regra.</summary>
        public static string Script(string data, IEnumerable<string> offSites)
        {
            LastFailed = false;
            if (string.IsNullOrEmpty(data)) return "";
            // O modelo já está em Latin-1 e os dados são ASCII sem "*": só a lista de sites desligados (pequena) passa pela
            // conversão.
            var tpl = Template.Replace("/*PLUMA_SL_OFF*/[]", ScriptText.Latin1(Json.Of(offSites.ToList())));
            const string mark = "/*PLUMA_SL_DATA*/";
            int at = tpl.IndexOf(mark, StringComparison.Ordinal);
            if (at < 0) return "";
            foreach (char c in data) if (c > 0x7E || c == '*') { LastFailed = true; break; }
            if (LastFailed) { Log.Write("Regras +js em formato inesperado: ficam para a próxima atualização das listas"); return ""; }
            var sb = new StringBuilder(tpl.Length + data.Length + 16);
            sb.Append(tpl, 0, at).Append("/*").Append(data);
            sb.Append("*/").Append(tpl, at + mark.Length, tpl.Length - at - mark.Length);
            return sb.ToString();
        }
    }
}
