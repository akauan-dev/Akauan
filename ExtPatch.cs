// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Pluma
{
    using Dict = Dictionary<string, object>;

    /// <summary>
    /// Ajusta a pasta de uma extensão antes de entregá-la ao motor: o tradutor de funções do Chrome (akauan-ext.js) passa a
    /// rodar antes do código dela, na parte de fundo e nas páginas próprias. Nada do código da extensão é alterado. O
    /// manifest da loja fica guardado ao lado, e o ajuste pode ser refeito por cima do anterior.
    /// </summary>
    static class ExtPatch
    {
        /// <summary>Muda quando o ajuste muda: as extensões já instaladas são ajustadas de novo na abertura.</summary>
        public const int Version = 28;

        public const string BridgeName = "Akauan · ponte";
        public const string BridgeId = "kodedjahfcapmhpcbldncbmmaodehlhl";
        const string BridgeKey = "MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAjINf3L3SWlTmDkF//SZIGhaK6r9fIzTso7CuLmUvnLPhRNMTWqqJsRgzwFUTjhtTcu5xYSWZJLdghkJ0PfM5d/ZQMvQs9k3ZPAxYKiAUC9AaE3lHv7qi6ey1t/3l1rOBAUEFjUqO7oHjgLVyzbgkl0HQJK3ma0Syp7Iih7p+sMVCuu76terx/Gtevo3PvGUh30nQC/ZT3ILO+2ruwQaLaNQRyT8qBGhdt5gV6jBfBoZhdHg4D9NgpoH7WVIIHm6kxCfKuH4h5SCsei/0UBqB1kJKfnQHso+5oGBJpwfU8QAiDdAQhEUnLCiXl0UqsUSRNFj/zZ9uVmzWwGs80OSdjwIDAQAB";
        public const string BridgePage = "chrome-extension://" + BridgeId + "/ponte.html";

        public const string TestId = "pmjmiiddcmpmnpeldfhofeeaeojemdgg";
        const string TestKey = "MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEA6LDnyDfbIExdkgnAecMn2pf7sOqWigJvT5d5SZSq6wWXSTA7uYemTX8SF61Zu7rUoyXM3afx601guJYGrRgGcFtOk6IAT5mZnVmkd5CGAunXG5G4CoMPLZYAe9P9/GNansR4b+PMVxDYnmfW8XJXFDvDREJd1cDkvDp2b71cCgNM6lvSYlgXP9PF3rCF4+B0j0aHC8q14pdS7z3HzSdbqE565G+In9kUXTrsFYXNxVxhLLwNxw49PygPDCuPSoEWWSq6tVqbL0kO5naN9LX4zIe5KijwF1Ti7JVvNPhdXKmWtNxsVq9+pMYpZ0WBGf3zAU8tt1U3uZOUZo6ER4JM1QIDAQAB";

        public const string Original = "manifest-da-loja.json";
        const string Shim = "akauan-ext.js", Worker = "akauan-fundo.js";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        static readonly Encoding Bytes = Encoding.GetEncoding(28591); // cada byte vira um caractere e volta igual

        /// <summary>O manifest como veio da loja.</summary>
        public static Dict ReadOriginal(string folder)
        {
            foreach (var n in new[] { Original, "manifest.json" })
                try { var f = Path.Combine(folder, n); if (File.Exists(f)) return Parse(File.ReadAllText(f, Encoding.UTF8)); } catch { }
            return new Dict();
        }

        static Dict Parse(string json) => Json.S.DeserializeObject(StripComments(json)) as Dict ?? new Dict();

        static string StripComments(string json) =>
            Regex.Replace(json, "(\"(?:\\\\.|[^\"\\\\])*\")|//[^\\n]*|/\\*[\\s\\S]*?\\*/", m => m.Groups[1].Success ? m.Value : "");

        /// <summary>Ajusta a pasta. "granted": permissões opcionais que a pessoa já concedeu.</summary>
        public static void Apply(string folder, IEnumerable<string> granted = null)
        {
            var path = Path.Combine(folder, "manifest.json");
            var original = Path.Combine(folder, Original);
            if (!File.Exists(original)) File.Copy(path, original);
            var m = Parse(File.ReadAllText(original, Encoding.UTF8));
            var perms = ExtApi.Strings(ExtApi.Get(m, "permissions"));
            var hosts = ExtApi.Strings(ExtApi.Get(m, "host_permissions"));

            // Permissões que a extensão pediu durante o uso e a pessoa aceitou.
            foreach (var g in granted ?? new string[0])
            {
                var list = g.Contains("://") || g == "<all_urls>" ? hosts : perms;
                if (!list.Contains(g)) list.Add(g);
            }

            // "activeTab" depende do clique no botão, que o motor não vê: a extensão ganha acesso às páginas, e o tradutor só
            // a deixa agir na aba em que houve o clique. O acesso do motor vale para tudo (ler sites com o seu login, cookies,
            // pedidos da rede). A rede quem segura é o próprio motor, com regras no manifest (Barrier); cookies e scripts, o
            // tradutor ("hosts": os sites que ela declarou). Só para quem injeta código ("scripting"): o resto que o
            // activeTab dá, o Akauan já atende sem abrir site nenhum.
            bool wide = hosts.Any(h => h == "<all_urls>" || h == "*://*/*" || h == "https://*/*");
            bool widened = perms.Contains("activeTab") && perms.Contains("scripting") && !wide;
            var declared = hosts.Select(ExtApi.HostOnly).ToList();
            bool ownRules = perms.Contains("declarativeNetRequest") || perms.Contains("declarativeNetRequestWithHostAccess");
            if (widened)
            {
                if (!perms.Contains("declarativeNetRequest")) perms.Add("declarativeNetRequest");
                // Regras de rede no manifest sem ter pedido a permissão: o Chrome ignora. Aqui, a permissão que o Akauan acabou
                // de pôr as ligaria, e elas entrariam sem passar por TameFiles.
                var dnr = ownRules ? ExtApi.Get(m, "declarative_net_request") as Dict ?? new Dict() : new Dict();
                if (ownRules) TameFiles(folder, dnr, declared);
                dnr["rule_resources"] = ExtApi.Items(ExtApi.Get(dnr, "rule_resources")).Where(x => ExtApi.Str(x as Dict ?? new Dict(), "id") != Rules).Concat(new object[] { new Dict { { "id", Rules }, { "enabled", true }, { "path", Rules + ".json" } } }).ToList();
                m["declarative_net_request"] = dnr;
                File.WriteAllText(Path.Combine(folder, Rules + ".json"), Barrier(OwnId(m, folder), declared, ownRules), Utf8);
            }
            if (widened) hosts.Add("<all_urls>");
            // Scripts de usuário rodam por "scripting" (ExtScripts.cs).
            bool added = perms.Contains("userScripts") && !perms.Contains("scripting");
            if (added) perms.Add("scripting");
            if ((granted != null || added || widened) && perms.Count > 0) m["permissions"] = perms;
            if (hosts.Count > 0) m["host_permissions"] = hosts;

            // Formato novo de mensagens ("structured_clone"): só conversa com quem usa o mesmo, e a ponte usa o comum. As
            // extensões funcionam com o comum também, porque o Chrome só ganhou o novo há pouco.
            m.Remove("message_serialization");

            // A ponte precisa poder falar com a extensão.
            if (ExtApi.Get(m, "externally_connectable") is Dict ec)
            {
                var ids = ExtApi.Strings(ExtApi.Get(ec, "ids"));
                if (!ids.Contains("*") && !ids.Contains(BridgeId)) ids.Add(BridgeId);
                ec["ids"] = ids;
            }

            // Parte de fundo: um arquivo ao lado do original (para os caminhos relativos dele continuarem valendo).
            if (ExtApi.Get(m, "background") is Dict bg && ExtApi.Str(bg, "service_worker").Length > 0)
            {
                var sw = ExtApi.Str(bg, "service_worker").TrimStart('/');
                if (sw.StartsWith("./")) sw = sw.Substring(2);
                int slash = sw.LastIndexOf('/');
                string dir = slash < 0 ? "" : sw.Substring(0, slash + 1), file = sw.Substring(slash + 1);
                var target = Inside(folder, dir + Worker);
                if (target != null && File.Exists(Path.Combine(folder, sw.Replace('/', Path.DirectorySeparatorChar))))
                {
                    File.WriteAllText(target, ExtApi.Str(bg, "type") == "module"
                        ? "import '/" + Shim + "';\nimport " + Json.Of("./" + file) + ";\n"
                        : "importScripts('/" + Shim + "', " + Json.Of(file) + ");\n", Utf8);
                    bg["service_worker"] = dir + Worker;
                }
            }

            File.WriteAllText(Path.Combine(folder, Shim),
                Resource("akauan-ext.js").Replace("/*AKAUAN_CFG*/{}", Json.Of(new Dict { { "bridge", BridgeId }, { "widened", widened }, { "hosts", widened ? declared : null }, { "nets", widened ? Nets(declared).sites : null }, { "netsHttp", widened && Nets(declared).http }, { "hideRules", widened && !ownRules } })), Utf8);
            foreach (var f in Directory.GetFiles(folder, "*.htm*", SearchOption.AllDirectories)) InjectPage(f);
            File.WriteAllText(path, Json.Of(m), Utf8);
        }

        const string Rules = "akauan-rede";

        /// <summary>
        /// Regras do motor para os pedidos da própria extensão (de qualquer parte dela: fundo, página, "offscreen", Worker,
        /// cache). Fora dos sites que ela declarou, o pedido vai sem cookies, e a resposta só chega se o servidor a libera a
        /// qualquer um (CORS): o que o Chrome faria se ela não tivesse o acesso a tudo que o "activeTab" exige aqui.
        /// "ownRules": a extensão tem regras de rede próprias. As do Akauan ficam acima delas (senão um "allow" dela derrubaria
        /// a barreira) e, nos sites declarados, não usam "allow", que no motor também calaria as regras dela.
        /// </summary>
        static string Barrier(string id, IEnumerable<string> declared, bool ownRules)
        {
            var rules = new List<object>();
            // "send": o que a extensão não lê, mas manda (sendBeacon, imagem, estilo...): com o acesso a tudo, o motor juntaria
            // até os cookies que os sites reservam para as próprias páginas (SameSite). Formulário enviado, a mesma coisa; quadro
            // só aberto fica com os cookies, senão um site embutido pela extensão apareceria deslogado. WebSocket não entra: o
            // motor já não manda nele esses cookies, com ou sem acesso ao site.
            var sites = declared.Select(p => Regex.Match(p, @"^(\*|https?)://(\*|\*\.[^/:*]+|[^/:*]+)(:\d+)?/", RegexOptions.IgnoreCase)).Where(x => x.Success).ToList();
            var inside = new List<string>();
            string[] read = { "xmlhttprequest", "other" }, send = { "ping", "image", "stylesheet", "script", "font", "media", "object", "csp_report" }, page = { "main_frame", "sub_frame" };
            Dict When(string[] types, params (string, object)[] more)
            {
                var c = new Dict { { "initiatorDomains", new[] { id } }, { "resourceTypes", types } };
                if (inside.Count > 0) c["excludedRequestDomains"] = inside;
                foreach (var (k, v) in more) c[k] = v;
                return c;
            }
            void Rule(int priority, Dict action, Dict condition) => rules.Add(new Dict { { "id", rules.Count + 1 }, { "priority", priority }, { "action", action }, { "condition", condition } });
            object[] Drop(string header) => new object[] { new Dict { { "header", header }, { "operation", "remove" } } };
            // Com o acesso a tudo, o motor não confere a resposta (CORS) nem diz ao servidor quem pede (Origin): as duas coisas
            // voltam aqui. Sem o Origin, o servidor que libera por nome não teria como liberar. No valor aceito, a barra faz
            // do asterisco um asterisco mesmo: sem ela, ele é curinga, e serviria a liberação dada a qualquer outro site.
            var me = "chrome-extension://" + id;
            void Wall(params (string, object)[] where)
            {
                Rule(Top, new Dict { { "type", "modifyHeaders" }, { "requestHeaders", Drop("cookie") }, { "responseHeaders", Drop("set-cookie") } }, When(read.Concat(send).ToArray(), where));
                Rule(Top, new Dict { { "type", "modifyHeaders" }, { "requestHeaders", new object[] { new Dict { { "header", "origin" }, { "operation", "set" }, { "value", me } } } } }, When(read, where));
                Rule(Top, new Dict { { "type", "modifyHeaders" }, { "requestHeaders", Drop("cookie") } }, When(page, where.Append(("requestMethods", (object)new[] { "post" })).ToArray()));
                Rule(Top, new Dict { { "type", "block" } }, When(read, where.Append(("excludedResponseHeaders", (object)new object[] { new Dict { { "header", "access-control-allow-origin" }, { "values", new[] { @"\*", me } } } })).ToArray()));
            }
            if (ownRules && sites.All(x => x.Groups[2].Value != "*"))
            {
                // Endereço com porta: o motor não exclui por porta. Ele fica dentro da barreira, e só ele é liberado (abaixo).
                var by = sites.Where(x => !x.Groups[3].Success).GroupBy(x => Domain(x.Value)).Where(g => g.Key.Length > 0).ToList();
                var all = by.Select(g => g.Key).ToList();
                inside = all;
                Wall();
                // O motor exclui o site com tudo que há embaixo dele, em http e em https. O que não foi declarado volta para a barreira.
                foreach (var g in by)
                {
                    inside = all.Where(d => d.EndsWith("." + g.Key)).ToList();
                    var here = ("requestDomains", (object)new[] { g.Key });
                    foreach (var scheme in new[] { "http", "https" })
                    {
                        // (Também o que um site acima declarou com "*.": "https://*.site.com" vale em "sub.site.com".)
                        var above = by.Where(o => g.Key.EndsWith("." + o.Key)).SelectMany(o => o).Where(x => x.Groups[2].Value.StartsWith("*."));
                        var on = g.Concat(above).Where(x => x.Groups[1].Value == "*" || x.Groups[1].Value.ToLowerInvariant() == scheme).ToList();
                        if (on.Count == 0) Wall(here, ("urlFilter", "|" + scheme + "://"));
                        else if (!on.Any(x => x.Groups[2].Value.StartsWith("*."))) Wall(here, ("regexFilter", "^" + scheme + "://[^/]+\\." + Regex.Escape(g.Key) + "[:/]"));
                    }
                }
                inside = new List<string>();
                sites = sites.Where(x => x.Groups[3].Success).ToList();
            }
            else Wall();
            foreach (var x in sites)
            {
                var host = x.Groups[2].Value;
                var rx = "^" + (x.Groups[1].Value == "*" ? "https?" : x.Groups[1].Value) + "://" +
                         (host == "*" ? "[^/]+" : (host.StartsWith("*.") ? @"([^/]+\.)?" : "") + Regex.Escape(host.StartsWith("*.") ? host.Substring(2) : host)) +
                         (x.Groups[3].Success ? x.Groups[3].Value : "(:[0-9]+)?") + "/";
                Rule(Top + 1, new Dict { { "type", "allow" } }, When(read.Concat(send).Concat(page).ToArray(), ("regexFilter", rx)));
            }
            return Json.Of(rules);
        }

        const int Top = 1000000000; // prioridade da barreira; o mesmo número está em akauan-ext.js (TOP)

        /// <summary>
        /// Regras fixas que vieram com a extensão: ficam abaixo da barreira. A cópia ajustada vai num arquivo à parte (o
        /// original fica, e o ajuste pode ser refeito). Arquivo que não dá para ler não entra.
        /// </summary>
        static void TameFiles(string folder, Dict dnr, IEnumerable<string> declared)
        {
            int n = 0;
            var (mine, http) = Nets(declared);
            foreach (var r in ExtApi.Items(ExtApi.Get(dnr, "rule_resources")).OfType<Dict>())
            {
                List<object> rules;
                try
                {
                    var file = Inside(folder, ExtApi.Str(r, "path").TrimStart('/', '\\')); // "../": o Chrome recusa, e a cópia poria o arquivo ao alcance dela
                    if (file == null) throw new IOException("fora da pasta da extensão");
                    var text = File.ReadAllText(file, Encoding.UTF8);
                    object o;
                    try { o = Json.S.DeserializeObject(text); } catch { o = Json.S.DeserializeObject(StripComments(text)); }
                    rules = ExtApi.Items(o).ToList();
                }
                catch (Exception ex) { Log.Write("Regras da extensão (" + ExtApi.Str(r, "path") + "): " + ex.Message); rules = new List<object>(); }
                foreach (var rule in rules.OfType<Dict>()) Tame(rule, mine, http);
                var name = Rules + "-" + ++n + ".json";
                File.WriteAllText(Path.Combine(folder, name), Json.Of(rules), Utf8);
                r["path"] = name;
            }
        }

        /// <summary>O domínio de um padrão de site, sem o "*." ("*": todos; vazio: nenhum que o motor aceite).</summary>
        static string Domain(string pattern)
        {
            var x = Regex.Match(pattern, @"^[^:]+://([^/:]+)");
            var h = x.Groups[1].Value.ToLowerInvariant();
            if (h == "*") return h;
            try { h = new System.Globalization.IdnMapping().GetAscii(h.StartsWith("*.") ? h.Substring(2) : h); } catch { return ""; }
            return Regex.IsMatch(h, @"^[a-z0-9]([a-z0-9.-]*[a-z0-9])?$") ? h : "";
        }

        /// <summary>
        /// Os sites em que as regras da extensão podem desviar ou mexer. No motor, um domínio vale com tudo que há embaixo dele:
        /// quem declarou só "com.br" (ou "github.io") não leva os sites dos outros que terminam assim. "http": declarou todos
        /// os sites, mas só em http.
        /// </summary>
        static (List<string> sites, bool http) Nets(IEnumerable<string> declared)
        {
            var l = new List<string>();
            bool http = false;
            foreach (var p in declared)
            {
                var d = Domain(p);
                if (d == "*") { http |= Regex.IsMatch(p, @"^http://\*/", RegexOptions.IgnoreCase); continue; }
                bool ending = d != "localhost" && (Url.Registrable("a." + d) == "a." + d || Regex.IsMatch(d, @"^(com|co|net|org|gov|gob|gouv|edu|ac|or|ne|go|mil)\.[a-z]{2}$"));
                if (d.Length > 0 && !l.Contains(d) && (!ending || Regex.IsMatch(p, @"^[^:]+://\*\."))) l.Add(d);
            }
            return (l, http);
        }

        /// <summary>
        /// Uma regra que veio da extensão. Desviar uma página ou mexer nos cabeçalhos exige acesso ao site; bloquear, não.
        /// Com o acesso a tudo, o motor deixaria uma regra levar "banco.com" para outro lugar, ou tirar as proteções dele:
        /// ela fica só com os sites declarados (e o que há embaixo deles). O mesmo está em akauan-ext.js, para as regras
        /// criadas durante o uso.
        /// </summary>
        static void Tame(Dict rule, List<string> have, bool http)
        {
            var type = ExtApi.Str(ExtApi.Get(rule, "action") as Dict ?? new Dict(), "type");
            if (type == "redirect" || type == "modifyHeaders")
            {
                var c = ExtApi.Get(rule, "condition") as Dict ?? new Dict();
                string filter = ExtApi.Str(c, "urlFilter"), rx = ExtApi.Str(c, "regexFilter");
                // Declarou todos os sites em http: a regra que só vale em http fica como está.
                if (http && rx.Length == 0 && (filter.Length == 0 || filter.StartsWith("|http://", StringComparison.OrdinalIgnoreCase)))
                {
                    if (filter.Length == 0) { c["urlFilter"] = "|http://"; rule["condition"] = c; }
                }
                else
                {
                    var asked = ExtApi.Strings(ExtApi.Get(c, "requestDomains")).Select(x => x.ToLowerInvariant()).ToList();
                    if (asked.Count > 0)
                        have = asked.Where(a => have.Any(d => a == d || a.EndsWith("." + d))).Concat(have.Where(d => asked.Any(a => d.EndsWith("." + a)))).Distinct().ToList();
                    c["requestDomains"] = have.Count > 0 ? have : new List<string> { "sem-acesso.invalid" };
                    rule["condition"] = c;
                }
            }
            try { if (Convert.ToDouble(ExtApi.Get(rule, "priority") ?? 1) >= Top) rule["priority"] = Top - 1; } catch { rule["priority"] = 1; }
        }

        /// <summary>A identidade da extensão no motor: sai da chave do manifest (sem ela, da pasta).</summary>
        static string OwnId(Dict m, string folder)
        {
            byte[] from;
            try { from = Convert.FromBase64String(Regex.Replace(ExtApi.Str(m, "key"), @"-----[^-]+-----|\s", "")); } catch { from = new byte[0]; }
            if (from.Length == 0) from = (Path.DirectorySeparatorChar == '\\' ? Encoding.Unicode : Encoding.UTF8).GetBytes(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar));
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return string.Concat(sha.ComputeHash(from).Take(16).SelectMany(b => new[] { (char)('a' + (b >> 4)), (char)('a' + (b & 15)) }));
        }

        // Permissões que o Chrome anuncia antes de instalar (as outras não dão acesso a dados de ninguém).
        static readonly HashSet<string> Serious = new HashSet<string>
        {
            "tabs", "webNavigation", "cookies", "debugger", "userScripts", "declarativeNetRequest", "proxy", "clipboardRead", "downloads", "downloads.open", "history", "nativeMessaging",
            "bookmarks", "management", "privacy", "contentSettings", "topSites", "sessions", "geolocation", "desktopCapture", "tabCapture", "pageCapture",
            "browsingData", "readingList", "identity.email", "system.storage", "declarativeNetRequestFeedback", "webAuthenticationProxy", "accessibilityFeatures.modify",
        };

        static List<string> Sites(Dict m)
        {
            var l = ExtApi.Strings(ExtApi.Get(m, "host_permissions"));
            foreach (var cs in ExtApi.Items(ExtApi.Get(m, "content_scripts")).OfType<Dict>()) l.AddRange(ExtApi.Strings(ExtApi.Get(cs, "matches")));
            return l;
        }

        /// <summary>A versão nova pede acesso que a atual não tinha (e que você não concedeu)? Como no Chrome, aí ela não entra sozinha.</summary>
        public static bool AsksMore(Dict old, Dict fresh, IEnumerable<string> granted)
        {
            var had = new HashSet<string>(ExtApi.Strings(ExtApi.Get(old, "permissions")).Concat(granted ?? new string[0]));
            if (ExtApi.Strings(ExtApi.Get(fresh, "permissions")).Any(p => Serious.Contains(p) && !had.Contains(p))) return true;
            var sites = new HashSet<string>(Sites(old).Concat(granted ?? new string[0]));
            bool all = sites.Contains("<all_urls>") || sites.Contains("*://*/*");
            // Passar a agir "na página em que você clicar": o Chrome não pergunta, mas aqui parte desse limite é do Akauan (ver
            // DescribeAccess), e a pessoa precisa saber.
            bool Clicks(IEnumerable<string> p) => p.Contains("activeTab") && p.Contains("scripting");
            if (!all && Clicks(ExtApi.Strings(ExtApi.Get(fresh, "permissions"))) && !Clicks(had)) return true;
            return Sites(fresh).Any(h => !(h == "<all_urls>" || h == "*://*/*" ? all : all || sites.Contains(h) || ExtApi.CoveredBy(sites, h)));
        }

        static string Inside(string folder, string rel)
        {
            var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.GetDirectoryName(full)) ? full : null;
        }

        static readonly Regex Head = new Regex(@"<head(\s[^>]*)?>", RegexOptions.IgnoreCase);
        static readonly Regex Html = new Regex(@"<html(\s[^>]*)?>", RegexOptions.IgnoreCase);
        static readonly Regex Doctype = new Regex(@"^[\s\u00ef\u00bb\u00bf]*<!doctype[^>]*>", RegexOptions.IgnoreCase);

        /// <summary>Páginas da extensão (janelinha, opções, painel): o tradutor entra antes do primeiro script.</summary>
        static void InjectPage(string file)
        {
            try
            {
                if (new FileInfo(file).Length > 8 * 1024 * 1024) return;
                var t = File.ReadAllText(file, Bytes);
                if (t.StartsWith("\u00ff\u00fe") || t.StartsWith("\u00fe\u00ff")) return; // UTF-16: raríssimo, fica sem
                if (t.IndexOf("<script", StringComparison.OrdinalIgnoreCase) < 0 || t.Contains("/" + Shim)) return; // modelo sem script: não é página que rode
                var at = Head.Match(t);
                if (!at.Success) at = Html.Match(t);
                if (!at.Success) at = Doctype.Match(t);
                int i = at.Success ? at.Index + at.Length : 0;
                File.WriteAllText(file, t.Substring(0, i) + "<script src=\"/" + Shim + "\"></script>" + t.Substring(i), Bytes);
            }
            catch (Exception ex) { Log.Write("Ajustar página de extensão: " + ex.Message); }
        }

        // ------------------------------------------------------------------ Extensões do próprio Akauan

        /// <summary>Escreve a ponte na pasta (só se mudou). Devolve true se escreveu.</summary>
        public static bool WriteBridge(string folder)
        {
            var manifest = Json.Of(new Dict
            {
                { "manifest_version", 3 }, { "name", BridgeName }, { "version", "1." + Version }, { "key", BridgeKey },
                { "description", "Liga as extensões ao navegador Akauan." },
                { "permissions", new[] { "debugger", "tabs" } }, // só para descobrir o número de cada aba no motor
                // Só para o download pedido por uma extensão: sem acesso ao site, o motor trocaria o download por uma visita.
                { "host_permissions", new[] { "<all_urls>" } },
                { "externally_connectable", new Dict { { "ids", new[] { "*" } } } }, // extensões sim, sites não
            });
            bool wrote = WriteIfNew(Path.Combine(folder, "ponte.js"), Resource("ponte.js"));
            wrote |= WriteIfNew(Path.Combine(folder, "ponte.html"), "<!doctype html><meta charset=\"utf-8\"><title>Akauan</title><script src=\"ponte.js\"></script>\n");
            return WriteIfNew(Path.Combine(folder, "manifest.json"), manifest) | wrote;
        }

        /// <summary>A extensão do teste de compatibilidade.</summary>
        public static void WriteTest(string folder)
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            foreach (var n in new[] { "manifest.json", "fundo.js", "teste.html", "teste.js", "janelinha.html", "painel.html", "painel.js", "externo.js", "apoio.js", "pagina.js", "fora.html", "fora.js" })
                File.WriteAllText(Path.Combine(folder, n), Resource("teste." + n).Replace("/*CHAVE*/", TestKey), Utf8);
            File.WriteAllBytes(Path.Combine(folder, "icone.png"), Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAACAAAAAgCAIAAAD8GO2jAAAAKklEQVR42mPgDr9AU8QwasGoBaMWjFowasGoBaMWjFowasGoBaMWDBULACrVyD2RU6bHAAAAAElFTkSuQmCC"));
        }

        static bool WriteIfNew(string path, string text)
        {
            try { if (File.Exists(path) && File.ReadAllText(path, Encoding.UTF8) == text) return false; } catch { }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text, Utf8);
            return true;
        }

        public static string Resource(string name)
        {
            using (var s = typeof(ExtPatch).Assembly.GetManifestResourceStream("Pluma.ponte." + name))
            using (var r = new StreamReader(s ?? throw new FileNotFoundException("recurso " + name), Encoding.UTF8)) return r.ReadToEnd();
        }
    }
}
