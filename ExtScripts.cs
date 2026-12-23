// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Pluma
{
    using Dict = Dictionary<string, object>;

    /// <summary>
    /// Scripts de usuário (chrome.userScripts, usado por Tampermonkey, ScriptCat e parecidos). O motor não oferece essa
    /// função, mas roda arquivos da própria extensão nas páginas (chrome.scripting). Então cada script vira um arquivo na
    /// pasta dela, e o tradutor registra o arquivo. Quem roda o script é o motor: nada disso custa por página aberta.
    /// </summary>
    sealed class ExtScripts
    {
        const string Sub = "akauan-scripts";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        readonly string _folder, _dir;
        readonly Dictionary<string, Dict> _all = new Dictionary<string, Dict>();     // id -> registro (com "$arq", o nome do arquivo)
        readonly Dictionary<string, Dict> _built = new Dictionary<string, Dict>();   // prontos no disco, à espera do motor aceitar
        bool _synced;

        public ExtScripts(string folder)
        {
            _folder = folder; _dir = Path.Combine(folder, Sub);
            try
            {
                var f = Path.Combine(_dir, "registro.json");
                if (File.Exists(f))
                    foreach (var d in ExtApi.Items(Json.S.DeserializeObject(File.ReadAllText(f, Encoding.UTF8))).OfType<Dict>())
                        if (File.Exists(Path.Combine(_dir, ExtApi.Str(d, "$arq") + ".js"))) _all[ExtApi.Str(d, "id")] = d;
                if (Directory.Exists(_dir)) foreach (var x in Directory.GetFiles(_dir, "uma-vez-*.js")) File.Delete(x);
            }
            catch (Exception ex) { Log.Write("Scripts de usuário: " + ex.Message); }
        }

        /// <summary>Tudo o que o motor deveria ter. Só na primeira pergunta depois de abrir: nas outras, null (nada a conferir).</summary>
        public object Sync()
        {
            if (_synced) return null;
            _synced = true;
            return _all.Values.Select(Native).ToList();
        }

        static readonly string[] Fields = { "id", "js", "matches", "excludeMatches", "includeGlobs", "excludeGlobs", "allFrames", "runAt", "world", "worldId" };

        /// <summary>Grava os arquivos. Devolve o que registrar no motor; só valem depois de Commit.</summary>
        public object Build(List<Dict> scripts, bool update)
        {
            var outs = new List<object>();
            var ids = new HashSet<string>();
            foreach (var given in scripts)
            {
                var id = ExtApi.Str(given, "id");
                if (id.Length == 0 || id[0] == '_') throw new ExtScriptError("Script's ID must not be empty or start with '_'.");
                if (!ids.Add(id) || !update && _all.ContainsKey(id)) throw new ExtScriptError("Duplicate script ID '" + id + "'");
                if (update && !_all.ContainsKey(id)) throw new ExtScriptError("Script with ID '" + id + "' does not exist or is not fully registered");
                var d = new Dict();
                if (update) foreach (var kv in _all[id]) d[kv.Key] = kv.Value;
                foreach (var f in Fields) if (given.TryGetValue(f, out var v) && v != null) d[f] = v;
                if (ExtApi.Strings(ExtApi.Get(d, "matches")).Count == 0 && ExtApi.Strings(ExtApi.Get(d, "includeGlobs")).Count == 0)
                    throw new ExtScriptError("User script with ID '" + id + "' must specify at least one of 'matches' or 'includeGlobs'.");
                var js = d.ContainsKey("js") ? Sources(d["js"]) : Saved(d);
                if (js.Count == 0) throw new ExtScriptError("User script with ID '" + id + "' must specify at least one js source.");
                d.Remove("js");
                var name = Write(Compose(js, ExtApi.Str(d, "world"), ExtApi.Str(d, "worldId"), Filter(d)), "");
                File.WriteAllText(Path.Combine(_dir, name + ".json"), Json.Of(js), Utf8);
                d["$arq"] = name;
                _built[id] = d;
                outs.Add(Native(d));
            }
            return outs;
        }

        public void Commit(List<string> ids)
        {
            foreach (var id in ids) if (_built.TryGetValue(id, out var d)) { _all[id] = d; _built.Remove(id); }
            Save();
        }

        /// <summary>O motor recusou (endereço malfeito, por exemplo): nada muda.</summary>
        public void Drop(List<string> ids) { foreach (var id in ids) _built.Remove(id); Save(); }

        /// <summary>ids null = todos.</summary>
        public List<object> List(List<string> ids) => _all.Values.Where(d => ids == null || ids.Contains(ExtApi.Str(d, "id"))).Select(d =>
        {
            var o = d.Where(kv => kv.Key != "$arq").ToDictionary(kv => kv.Key, kv => kv.Value);
            o["js"] = Saved(d);
            if (!o.ContainsKey("allFrames")) o["allFrames"] = false;
            if (!o.ContainsKey("runAt")) o["runAt"] = "document_idle";
            if (!o.ContainsKey("world")) o["world"] = "USER_SCRIPT";
            return (object)o;
        }).ToList();

        public List<string> Check(List<string> ids)
        {
            var miss = ids?.FirstOrDefault(i => !_all.ContainsKey(i));
            if (miss != null) throw new ExtScriptError("Nonexistent script ID '" + miss + "'");
            return ids ?? _all.Keys.ToList();
        }

        public void Remove(List<string> ids) { foreach (var id in ids) _all.Remove(id); Save(); }

        /// <summary>Um script para rodar uma vez só (userScripts.execute). Devolve o caminho dentro da extensão.</summary>
        public string Once(object js, string world, string worldId) => Sub + "/" + Write(Compose(Sources(js), world, worldId, null), "uma-vez-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "-") + ".js";
        public void Done(string path)
        {
            if (Regex.IsMatch(path ?? "", "^" + Sub + "/uma-vez-[0-9a-f-]+\\.js$")) try { File.Delete(Path.Combine(_folder, path.Replace('/', Path.DirectorySeparatorChar))); } catch { }
        }

        // ------------------------------------------------------------------

        void Save()
        {
            Directory.CreateDirectory(_dir);
            var f = Path.Combine(_dir, "registro.json");
            File.WriteAllText(f + ".novo", Json.Of(_all.Values.ToList()), Utf8);
            if (File.Exists(f)) File.Replace(f + ".novo", f, null); else File.Move(f + ".novo", f);
            // Arquivos que nenhum script usa mais.
            var used = new HashSet<string>(_all.Values.Concat(_built.Values).Select(d => ExtApi.Str(d, "$arq")));
            foreach (var x in Directory.GetFiles(_dir))
            {
                var n = Path.GetFileNameWithoutExtension(x);
                if (n != "registro" && !n.StartsWith("uma-vez-") && !used.Contains(n)) try { File.Delete(x); } catch { }
            }
        }

        string Write(string code, string prefix)
        {
            Directory.CreateDirectory(_dir);
            string name;
            using (var h = SHA256.Create()) name = prefix + BitConverter.ToString(h.ComputeHash(Utf8.GetBytes(code)), 0, 12).Replace("-", "").ToLowerInvariant();
            var f = Path.Combine(_dir, name + ".js");
            if (!File.Exists(f)) File.WriteAllText(f, code, Utf8);
            return name;
        }

        List<object> Saved(Dict d)
        {
            try { return ExtApi.Items(Json.S.DeserializeObject(File.ReadAllText(Path.Combine(_dir, ExtApi.Str(d, "$arq") + ".json"), Encoding.UTF8))).ToList(); }
            catch { return new List<object>(); }
        }

        List<object> Sources(object js)
        {
            var l = new List<object>();
            foreach (var s in ExtApi.Items(js).OfType<Dict>())
            {
                bool code = ExtApi.Get(s, "code") is string, file = ExtApi.Get(s, "file") is string;
                if (code == file) throw new ExtScriptError("User script's source must specify exactly one of 'code' or 'file'.");
                l.Add(code ? new Dict { { "code", s["code"] } } : new Dict { { "file", s["file"] } });
            }
            return l;
        }

        string Text(Dict s)
        {
            if (ExtApi.Get(s, "code") is string c) return c;
            var rel = ExtApi.Str(s, "file");
            var root = Path.GetFullPath(_folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string full = null;
            try { full = Path.GetFullPath(Path.Combine(root, rel.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar))); } catch { }
            if (full == null || !full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) throw new ExtScriptError("Could not load file: '" + rel + "'.");
            return File.ReadAllText(full, Encoding.UTF8);
        }

        /// <summary>
        /// No espaço "USER_SCRIPT", o script vê um "chrome" só com as mensagens, como no Chrome. O bloco { } não muda o
        /// resto: "var" e funções continuam globais e o valor final do script continua valendo.
        /// </summary>
        string Compose(List<object> js, string world, string worldId, string filter)
        {
            var body = string.Join("\n;\n", js.OfType<Dict>().Select(Text));
            bool own = world != "MAIN";
            if (!own && filter == null) return body;
            var strict = Regex.IsMatch(body, @"^\s*(['""])use strict\1") ? "'use strict';\n" : "";
            // "var chrome" no script não convive com um "const" do mesmo nome: nesse caso, os dois entram como parâmetros.
            if (own && Regex.IsMatch(body, @"\bvar\s+(?:[^;\n]*,\s*)?(?:chrome|browser)\b"))
                return strict + (filter == null ? "" : "if (" + filter + ") ") + "{ const akauanW = (" + World + ")(" + Json.Of(worldId ?? "") + "); ((chrome, browser) => { " + body + "\n})(akauanW.chrome, akauanW.browser); }\n";
            return strict + (filter == null ? "" : "if (" + filter + ") ") + "{ " + (own ? "const { chrome, browser } = (" + World + ")(" + Json.Of(worldId ?? "") + "); " : "") + body + "\n}\n";
        }

        const string World = "(w) => { const R = globalThis.chrome.runtime, no = { addListener() {}, removeListener() {}, hasListener: () => false, hasListeners: () => false }; " +
            "const own = (a) => { if (a.length > 1 && a[0] === R.id) a.shift(); return a; }; " +
            "const runtime = { id: R.id, get lastError() { return R.lastError; }, " +
            "sendMessage(...a) { const cb = typeof a[a.length - 1] === 'function' ? a.pop() : null, m = { akauanScript: 1, w, m: own(a)[0] }; return cb ? R.sendMessage(m, cb) : R.sendMessage(m); }, " +
            "connect(...a) { const i = a.find((x) => x && typeof x === 'object') || {}; return R.connect({ name: 'akauanScript:' + JSON.stringify([w, i.name || '']) }); }, onMessage: no, onConnect: no }; " +
            "const c = { runtime }; return { chrome: c, browser: c }; }";

        static List<string> L(Dict d, string k) => ExtApi.Strings(ExtApi.Get(d, k));

        /// <summary>Curingas de endereço: o registro do motor não os tem, então o próprio arquivo confere. null = nada a conferir.</summary>
        static string Filter(Dict d)
        {
            var inc = L(d, "includeGlobs"); var exc = L(d, "excludeGlobs");
            if (inc.Count == 0 && exc.Count == 0) return null;
            var list = new List<string>();
            // Vale a página que casar com "matches" ou com "includeGlobs" (nas extensões comuns seriam os dois).
            if (inc.Count > 0) list.Add("(" + Any(inc.Select(GlobRegex).Concat(L(d, "matches").Select(MatchRegex))) + ")");
            if (exc.Count > 0) list.Add("!(" + Any(exc.Select(GlobRegex)) + ")");
            return string.Join(" && ", list);
        }
        static string Any(IEnumerable<string> regexes) => Json.Of(regexes.ToList()) + ".some((x) => new RegExp(x).test(location.href))";
        static string GlobRegex(string g) => "^" + string.Concat(g.Select(c => c == '*' ? "[^]*" : c == '?' ? "[^]" : Esc(c.ToString()))) + "$";
        static string Esc(string s) => Regex.Replace(s, @"[\\^$.|?*+()\[\]{}/-]", @"\$0");
        internal static string MatchRegex(string p)
        {
            if (p == "<all_urls>") return "^(https?|file|ftp)://";
            var m = Regex.Match(p, @"^(\*|[a-z-]+)://([^/]*)(/.*)$", RegexOptions.IgnoreCase);
            if (!m.Success) return "(?!)";
            string host = m.Groups[2].Value.ToLowerInvariant(), port = @"(:\d+)?";
            var c = Regex.Match(host, @"^(.*):(\d+|\*)$");
            if (c.Success) { host = c.Groups[1].Value; if (c.Groups[2].Value != "*") port = ":" + c.Groups[2].Value; }
            return "^" + (m.Groups[1].Value == "*" ? "https?" : m.Groups[1].Value.ToLowerInvariant()) + "://" +
                (host == "*" ? "[^/:]*" : host.StartsWith("*.") ? @"([^/:]+\.)?" + Esc(host.Substring(2)) : Esc(host)) + port +
                string.Concat(m.Groups[3].Value.Select(x => x == '*' ? "[^#]*" : Esc(x.ToString()))) + "(#[^]*)?$";
        }

        /// <summary>O registro como o motor entende (chrome.scripting.registerContentScripts).</summary>
        static object Native(Dict d)
        {
            var m = L(d, "matches");
            return new Dict
            {
                { "id", "akauan-us:" + ExtApi.Str(d, "id") }, { "js", new[] { Sub + "/" + ExtApi.Str(d, "$arq") + ".js" } },
                { "matches", L(d, "includeGlobs").Count > 0 ? new List<string> { "<all_urls>" } : m }, { "excludeMatches", L(d, "excludeMatches") },
                { "allFrames", ExtApi.Get(d, "allFrames") as bool? == true }, { "runAt", ExtApi.Str(d, "runAt").Length > 0 ? ExtApi.Str(d, "runAt") : "document_idle" },
                { "world", ExtApi.Str(d, "world") == "MAIN" ? "MAIN" : "ISOLATED" }, { "persistAcrossSessions", true },
            };
        }
    }

    sealed class ExtScriptError : Exception { public ExtScriptError(string m) : base(m) { } }
}
