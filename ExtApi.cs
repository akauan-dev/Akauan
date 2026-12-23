// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Pluma
{
    using Dict = Dictionary<string, object>;

    /// <summary>Uma página do Akauan vista pelas extensões: aba, janelinha, painel lateral ou janela aberta por elas.</summary>
    sealed class ExtView
    {
        public int Key;                 // número da página no Akauan (a ponte troca pelo do motor)
        public string Kind = "tab";     // "tab", "window" (janela de extensão), "popup" (janelinha), "panel", "bridge", "warm"
        public string ExtId;            // de quem é a janelinha ou o painel
        public int WindowId = ExtApi.MainWindow;
        public string Target;           // identidade da página no motor (DevTools targetId); null: descarregada
        public long Seq;                // ordem de criação no motor
        public string Url = "", Title = "", FavIcon;
        public bool Active, Loading, Audible, Muted, Discarded, Protected, OtherAccount;
        public int Index, Width, Height;
    }

    /// <summary>O que a janela do Akauan sabe fazer a pedido das extensões (ExtHost.cs; nos testes, um substituto).</summary>
    interface IExtShell
    {
        /// <summary>Todas as páginas do perfil principal, com a identidade de cada uma já descoberta.</summary>
        Task<List<ExtView>> ViewsAsync();
        Task<int> CreateTabAsync(string url, bool active, int index, int opener);
        Task NavigateAsync(int key, string url);
        void Activate(int key);
        void CloseTab(int key);
        void MoveTab(int key, int index);
        void Mute(int key, bool on);
        void Reload(int key, bool hard);
        void Go(int key, bool back);
        double Zoom(int key, double? set);
        void Discard(int key);
        Task<string> CaptureAsync(int key, bool png);
        Dict WindowInfo(int id);
        /// <summary>Janela à parte (tipo "popup"). Devolve a página dela.</summary>
        Task<int> CreateWindowAsync(string ext, string url, int? left, int? top, int? width, int? height);
        void UpdateWindow(int id, bool? focused, string state, int? left, int? top, int? width, int? height, bool attention);
        void CloseWindow(int id);
        void ActionChanged(string ext);
        void OpenPopup(string ext);
        void OpenOptions(string ext);
        /// <summary>
        /// Painel lateral à vista. scope: a aba dona do painel (0: o painel geral da extensão). Cada um tem a sua página,
        /// que continua viva escondida: trocar de aba não perde o que estava nela. ext null: nenhum painel nesta aba.
        /// </summary>
        void ShowPanel(string ext, int scope, string path);
        void DisposePanel(string ext, int scope);
        List<Dict> Displays();
        void Notify(string ext, string id, string title, string message, string[] buttons, bool stay);
        void ClearNotice(string ext, string id);
        Task<string> AuthAsync(string ext, string url, bool interactive);
        Task<bool> AskPermissionsAsync(string ext, List<string> permissions, List<string> origins);
        void Search(string text, bool newTab);
        void Download(string url, string filename);
        /// <summary>Guardar o estado (menus e eventos) no disco daqui a pouco.</summary>
        void SaveSoon();
        /// <summary>A pasta da extensão no disco.</summary>
        string Folder(string ext);
        /// <summary>Versão de testes: os pedidos que falham e os de abas vão para o registro.</summary>
        bool Verbose { get; }
        void Post(string json);
        void Log(string text);
    }

    /// <summary>Padrões de endereço das extensões ("*://*.site.com/*", "&lt;all_urls&gt;").</summary>
    static class MatchPattern
    {
        static readonly Regex Shape = new Regex(@"^(\*|[a-z-]+)://([^/]*)(/.*)$", RegexOptions.IgnoreCase);

        public static bool Hit(string p, string url)
        {
            if (string.IsNullOrEmpty(p) || string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
            var scheme = u.Scheme.ToLowerInvariant();
            if (p == "<all_urls>") return scheme == "http" || scheme == "https" || scheme == "file" || scheme == "ftp";
            var m = Shape.Match(p);
            if (!m.Success) return false;
            var ps = m.Groups[1].Value.ToLowerInvariant();
            if (ps == "*" ? scheme != "http" && scheme != "https" : ps != scheme) return false;
            string host = m.Groups[2].Value.ToLowerInvariant(), port = "";
            int c = host.LastIndexOf(':');
            if (c >= 0 && !host.EndsWith("]")) { port = host.Substring(c + 1); host = host.Substring(0, c); }
            if (port.Length > 0 && port != "*" && port != u.Port.ToString(CultureInfo.InvariantCulture)) return false;
            var h = u.Host.ToLowerInvariant();
            if (host.Length == 0 && scheme != "file") return false; // "https:///*" não é site nenhum (o Chrome recusa o padrão)
            if (host.Length > 0 && host != "*" && !(host.StartsWith("*.") ? h == host.Substring(2) || h.EndsWith(host.Substring(1)) : h == host)) return false;
            return Glob(m.Groups[3].Value, u.PathAndQuery);
        }

        /// <summary>Curinga "*" sem expressão regular (padrão hostil não trava).</summary>
        public static bool Glob(string p, string s)
        {
            int i = 0, j = 0, star = -1, mark = 0;
            while (j < s.Length)
            {
                if (i < p.Length && p[i] == '*') { star = i++; mark = j; }
                else if (i < p.Length && p[i] == s[j]) { i++; j++; }
                else if (star >= 0) { i = star + 1; j = ++mark; }
                else return false;
            }
            while (i < p.Length && p[i] == '*') i++;
            return i == p.Length;
        }
    }

    sealed class ExtMenuItem
    {
        public object Id;           // texto ou número, como a extensão deu
        public object Parent;
        public string Title = "", Type = "normal";
        public bool Checked, Enabled = true, Visible = true;
        public List<string> Contexts = new List<string> { "page" };
        public List<string> DocumentPatterns = new List<string>(), TargetPatterns = new List<string>();
    }

    /// <summary>O que o Akauan guarda de cada extensão.</summary>
    sealed class ExtState
    {
        public string Id, Name = "";
        public Dict Manifest = new Dict();
        public HashSet<string> Permissions = new HashSet<string>();
        public List<string> Hosts = new List<string>();
        public string DefaultPopup = "", DefaultTitle = "", DefaultPanel = "";
        public Dictionary<string, string> Shortcuts = new Dictionary<string, string>(); // "Ctrl+Shift+Y" -> comando

        public HashSet<string> Listens = new HashSet<string>();
        public List<ExtMenuItem> Menus = new List<ExtMenuItem>();
        public List<string> Missing = new List<string>();
        public bool PanelOnClick;
        /// <summary>Painéis abertos: 0 é o geral; os outros, de uma aba só. O valor é a ordem em que foram abertos.</summary>
        public readonly Dictionary<int, int> PanelOpen = new Dictionary<int, int>();

        // Botão: valor geral e valor por aba (o da aba some quando ela muda de página, como no Chrome).
        public readonly Dictionary<string, object> Global = new Dictionary<string, object>();
        public readonly Dictionary<int, Dictionary<string, object>> PerTab = new Dictionary<int, Dictionary<string, object>>();
        public readonly Dictionary<int, Dictionary<string, object>> PanelPerTab = new Dictionary<int, Dictionary<string, object>>();
        public readonly Dictionary<string, object> Panel = new Dictionary<string, object>();
        /// <summary>Abas em que a pessoa acionou a extensão ("activeTab"), com o site daquele momento.</summary>
        public readonly Dictionary<int, string> Grants = new Dictionary<int, string>();
        public readonly HashSet<string> Notices = new HashSet<string>();
        public int Calls;
        public string LastError = "";
        /// <summary>Scripts de usuário (só nas extensões que os pedem).</summary>
        public ExtScripts Scripts;
    }

    /// <summary>
    /// As funções do Chrome que o motor não tem, para as extensões: aqui fica a lógica, sem janela nenhuma (o que aparece
    /// na tela está em ExtHost.cs). Recebe os pedidos da ponte em JSON e responde em JSON.
    /// </summary>
    sealed class ExtApi
    {
        public const int MainWindow = 1;
        readonly IExtShell _shell;
        readonly Dictionary<string, ExtState> _ext = new Dictionary<string, ExtState>();
        sealed class Group { public int Id; public string Title = "", Color = "grey"; public bool Collapsed; public HashSet<int> Tabs = new HashSet<int>(); }
        readonly Dictionary<int, Group> _groups = new Dictionary<int, Group>();
        int _groupSeq = 100;
        bool _focused = true;
        int _lastWindow = MainWindow;

        public ExtApi(IExtShell shell) { _shell = shell; }

        // ------------------------------------------------------------------ Extensões conhecidas

        public ExtState Find(string id) => id != null && _ext.TryGetValue(id, out var s) ? s : null;
        public IEnumerable<ExtState> All => _ext.Values;

        /// <summary>Registra (ou relê) uma extensão. "manifest" é o original da loja, sem os ajustes do Akauan.</summary>
        public ExtState Register(string id, string name, Dict manifest, IEnumerable<string> granted = null)
        {
            var s = Find(id) ?? (_ext[id] = new ExtState { Id = id });
            s.Name = name;
            s.Manifest = manifest ?? new Dict();
            s.Permissions = new HashSet<string>(Strings(Get(s.Manifest, "permissions")));
            s.Hosts = Strings(Get(s.Manifest, "host_permissions")).Select(HostOnly).ToList();
            foreach (var g in granted ?? new string[0]) { if (g.Contains("://") || g == "<all_urls>") s.Hosts.Add(HostOnly(g)); else s.Permissions.Add(g); }
            var action = Get(s.Manifest, "action") as Dict;
            s.DefaultPopup = Str(action, "default_popup");
            s.DefaultTitle = Str(action, "default_title");
            s.DefaultPanel = Str(Get(s.Manifest, "side_panel") as Dict, "default_path");
            s.Shortcuts.Clear();
            if (Get(s.Manifest, "commands") is Dict cmds)
                foreach (var kv in cmds)
                {
                    var key = Get(kv.Value as Dict, "suggested_key");
                    var combo = key as string ?? (key is Dict kd ? (Str(kd, "windows").Length > 0 ? Str(kd, "windows") : Str(kd, "default")) : "");
                    combo = NormalCombo(combo);
                    if (combo.Length > 0 && !s.Shortcuts.ContainsKey(combo)) s.Shortcuts[combo] = kv.Key;
                }
            return s;
        }

        /// <summary>O acesso a um site é ao site inteiro: como no Chrome, o caminho escrito no manifest não conta.</summary>
        internal static string HostOnly(string p) => Regex.Replace(p ?? "", @"^([^:/]+://[^/]*)/.*$", "$1/*");

        public void Forget(string id) { _ext.Remove(id); }

        /// <summary>Vai entrar de novo no motor (instalação ou versão nova): menus e eventos antigos deixam de valer.</summary>
        public void Reset(string id)
        {
            var s = Find(id);
            if (s == null) return;
            s.Menus.Clear(); s.Listens.Clear(); s.Global.Clear(); s.PerTab.Clear(); s.Panel.Clear(); s.PanelPerTab.Clear(); s.Grants.Clear(); s.Missing.Clear();
            foreach (var scope in s.PanelOpen.Keys.ToList()) _shell.DisposePanel(id, scope);
            s.PanelOpen.Clear();
            s.PanelOnClick = false;
            s.Scripts = null; // a pasta pode ter mudado: relê e confere de novo com o motor
            _shell.SaveSoon();
        }

        static readonly string[] Mods = { "Ctrl", "Alt", "Shift" };
        /// <summary>"Shift+Ctrl+y" vira "Ctrl+Shift+Y". Sem Ctrl nem Alt, não vale (como no Chrome).</summary>
        public static string NormalCombo(string s)
        {
            var parts = (s ?? "").Split('+').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            if (parts.Count < 2) return "";
            var mods = Mods.Where(m => parts.Take(parts.Count - 1).Any(p => string.Equals(p, m, StringComparison.OrdinalIgnoreCase))).ToList();
            if (mods.Count != parts.Count - 1 || !(mods.Contains("Ctrl") || mods.Contains("Alt"))) return "";
            var k = parts[parts.Count - 1];
            return string.Join("+", mods) + "+" + (k.Length == 1 ? k.ToUpperInvariant() : char.ToUpperInvariant(k[0]) + k.Substring(1));
        }

        // ------------------------------------------------------------------ Guardar e reler menus e eventos

        /// <summary>
        /// Menus e eventos ficam no disco: a extensão cria os menus só na instalação e, dormindo, não teria como avisar
        /// o Akauan de novo.
        /// </summary>
        public string Save() => Json.Of(_ext.Values.ToDictionary(s => s.Id, s => (object)new Dict
        {
            { "ev", s.Listens.ToList() }, { "click", s.PanelOnClick }, { "menus", s.Menus.Select(MenuToDict).ToList() },
        }));

        public void Load(string json)
        {
            Dict all;
            try { all = Json.S.DeserializeObject(json ?? "") as Dict; } catch { return; }
            if (all == null) return;
            foreach (var kv in all)
            {
                var s = Find(kv.Key);
                if (s == null || !(kv.Value is Dict d)) continue;
                s.Listens = new HashSet<string>(Strings(Get(d, "ev")));
                s.PanelOnClick = Get(d, "click") as bool? == true;
                s.Menus = Items(Get(d, "menus")).OfType<Dict>().Select(m => { var it = new ExtMenuItem { Id = Get(m, "id") }; FillMenu(it, m); return it; }).ToList();
            }
        }

        static Dict MenuToDict(ExtMenuItem m) => new Dict
        {
            { "id", m.Id }, { "parentId", m.Parent }, { "title", m.Title }, { "type", m.Type }, { "checked", m.Checked }, { "enabled", m.Enabled }, { "visible", m.Visible },
            { "contexts", m.Contexts }, { "documentUrlPatterns", m.DocumentPatterns }, { "targetUrlPatterns", m.TargetPatterns },
        };

        // ------------------------------------------------------------------ JSON

        internal static object Get(Dict d, string k) => d != null && d.TryGetValue(k, out var v) ? v : null;
        internal static string Str(Dict d, string k) => Get(d, k) as string ?? "";
        internal static IEnumerable<object> Items(object o) => o is System.Collections.IEnumerable e && !(o is string) && !(o is Dict) ? e.Cast<object>() : Enumerable.Empty<object>();
        internal static List<string> Strings(object o) => Items(o).OfType<string>().ToList();
        static int? Int(object o)
        {
            try { return o == null || o is bool || o is string ? (int?)null : Convert.ToInt32(o, CultureInfo.InvariantCulture); } catch { return null; }
        }
        static bool? Bool(object o) => o as bool?;
        /// <summary>Número de aba numa mensagem.</summary>
        static Dict T(int key) => new Dict { { "$t", key } };
        static int? Key(object o) => o is Dict d && d.ContainsKey("$t") ? Int(d["$t"]) : null;

        sealed class ApiError : Exception { public ApiError(string m) : base(m) { } }

        // ------------------------------------------------------------------ O que cada extensão pode ver

        static string Site(string url) => Uri.TryCreate(url ?? "", UriKind.Absolute, out var u) ? u.Scheme + "://" + u.Authority : "";

        /// <summary>A pessoa acionou a extensão nesta aba (botão, menu ou atalho): "activeTab" passa a valer nela.</summary>
        public void Grant(ExtState s, ExtView v)
        {
            if (v == null || v.Protected || !s.Permissions.Contains("activeTab")) return;
            s.Grants[v.Key] = Site(v.Url);
        }

        static bool Granted(ExtState s, ExtView v) => !v.Protected && s.Grants.TryGetValue(v.Key, out var site) && site.Length > 0 && site == Site(v.Url);
        static bool CanTouch(ExtState s, ExtView v) => s.Hosts.Any(h => MatchPattern.Hit(h, v.Url)) || Granted(s, v) || OwnPage(s, v);
        static bool CanSee(ExtState s, ExtView v) => s.Permissions.Contains("tabs") || CanTouch(s, v);
        static bool OwnPage(ExtState s, ExtView v) => (v.Url ?? "").StartsWith("chrome-extension://" + s.Id + "/", StringComparison.Ordinal);

        Dict TabInfo(ExtState s, ExtView v)
        {
            var g = _groups.Values.FirstOrDefault(x => x.Tabs.Contains(v.Key));
            var d = new Dict
            {
                { "id", T(v.Key) }, { "index", v.Index }, { "windowId", v.WindowId }, { "active", v.Active }, { "highlighted", v.Active }, { "selected", v.Active },
                { "pinned", false }, { "incognito", false }, { "status", v.Discarded ? "unloaded" : v.Loading ? "loading" : "complete" }, { "discarded", v.Discarded }, { "frozen", false },
                { "autoDiscardable", true }, { "audible", v.Audible }, { "mutedInfo", new Dict { { "muted", v.Muted } } }, { "groupId", g?.Id ?? -1 },
                { "width", v.Width }, { "height", v.Height },
            };
            if (CanSee(s, v))
            {
                d["url"] = v.Url ?? ""; d["title"] = v.Title ?? "";
                if (!string.IsNullOrEmpty(v.FavIcon)) d["favIconUrl"] = v.FavIcon;
            }
            return d;
        }

        static bool IsTab(ExtView v) => (v.Kind == "tab" || v.Kind == "window") && !v.OtherAccount;

        // ------------------------------------------------------------------ Pedidos

        /// <summary>Um pedido da ponte. A resposta vai por Post.</summary>
        public async Task HandleAsync(string json)
        {
            Dict m;
            try { m = Json.S.DeserializeObject(json) as Dict; } catch { return; }
            if (m == null) return;
            if (Get(m, "log") is string log) { _shell.Log("Ponte das extensões: " + (log.Length > 300 ? log.Substring(0, 300) : log)); return; }
            var q = Int(Get(m, "q"));
            if (q == null) return;
            var cmd = Str(m, "c");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var s = Find(Str(m, "x"));
            var answer = new Dict { { "q", q.Value } };
            var views = new List<ExtView>();
            try
            {
                if (cmd != "views" && s == null) throw new ApiError("extensão desconhecida");
                if (cmd != "views")
                {
                    s.Calls++;
                    // Conferir as páginas custa uma ida ao motor por página nova; os pedidos que não falam de abas dispensam.
                    if (NeedsViews(cmd)) views = await _shell.ViewsAsync();
                    answer["o"] = await RunAsync(s, cmd, Get(m, "p"), Key(Get(m, "ctx")), views);
                }
                if (cmd == "views" || Changes(cmd)) views = await _shell.ViewsAsync(); // com as páginas que o pedido criou
            }
            catch (ApiError ex) { answer["e"] = ex.Message; if (s != null) s.LastError = cmd + ": " + ex.Message; }
            catch (Exception ex) { answer["e"] = ex.Message; if (s != null) s.LastError = cmd + ": " + ex.Message; _shell.Log("Extensão " + s?.Name + ", " + cmd + ": " + ex); }
            answer["v"] = ViewList(views);
            _shell.Post(Json.Of(answer));
            Trace(s, cmd, m, answer, clock.ElapsedMilliseconds, views);
        }

        int _traces;

        /// <summary>Só na versão de testes, e no máximo umas centenas por abertura. Sem endereços nem títulos das páginas.</summary>
        void Trace(ExtState s, string cmd, Dict m, Dict answer, long ms, List<ExtView> views)
        {
            if (!_shell.Verbose || _traces > 400) return;
            bool failed = answer.ContainsKey("e");
            if (cmd == "trace") { _traces++; _shell.Log("Extensão " + s?.Name + ", pedido perdido: " + Str(Get(m, "p") as Dict, "t")); return; }
            if (!failed && ms < 1000 && cmd != "tabs.create" && cmd != "windows.create" && !cmd.StartsWith("groups.") && cmd != "panel.open") return;
            _traces++;
            var p = Get(m, "p") as Dict;
            var keep = p == null ? "" : string.Join(" ", p.Where(kv => kv.Key != "url" && kv.Key != "title" && kv.Key != "text" && kv.Value != null).Select(kv => kv.Key + "=" + Json.Of(kv.Value)));
            if (keep.Length > 120) keep = keep.Substring(0, 120) + "…";
            var result = failed ? "ERRO " + answer["e"] : cmd == "auth" ? "ok (resposta do login não registrada)" : answer.TryGetValue("o", out var o) ? (o is Dict od && od.ContainsKey("id") ? "id " + Json.Of(od["id"]) : o is Dict || o is System.Collections.IList ? "ok" : Json.Of(o)) : "ok";
            _shell.Log("Extensão " + s?.Name + ", " + cmd + " (" + ms + " ms) " + keep + " -> " + result + " · páginas " + views.Count + ", sem identidade " + views.Count(v => v.Target != null && v.Target.StartsWith("ordem")));
        }

        static bool NeedsViews(string cmd) => !(cmd == "hello" || cmd == "trace" || cmd.StartsWith("menus.") || cmd.StartsWith("notify") || cmd == "commands.all" || cmd == "options" || cmd == "search" ||
                                               cmd == "download" || cmd == "action.settings" || cmd == "perm.request" || cmd == "panel.behavior" || cmd == "display");
        static bool Changes(string cmd) => cmd == "tabs.create" || cmd == "windows.create" || cmd == "tabs.duplicate";

        static List<object> ViewList(List<ExtView> views) => views.Where(v => !v.OtherAccount)
            .Select(v => (object)new Dict { { "k", v.Key }, { "t", v.Target }, { "s", v.Seq }, { "u", v.Url } }).ToList();

        /// <summary>
        /// Pedidos que só valem com a permissão declarada (ou concedida depois). O script posto na extensão já confere, mas
        /// ela pode falar direto com a ponte: sem isto, uma extensão que não pediu nada ao ser instalada faria login em seu
        /// nome, baixaria arquivos ou mostraria avisos.
        /// </summary>
        static readonly (string cmd, string[] needs)[] Needs =
        {
            ("auth", new[] { "identity" }), ("notify", new[] { "notifications" }), ("download", new[] { "downloads" }), ("search", new[] { "search" }),
            ("menus.", new[] { "contextMenus", "menus" }), ("panel.", new[] { "sidePanel" }), ("groups.all", new[] { "tabGroups" }), ("groups.get", new[] { "tabGroups" }),
            ("groups.update", new[] { "tabGroups" }), ("display", new[] { "system.display" }), ("us.", new[] { "userScripts" }),
        };

        static void CheckPermission(ExtState s, string cmd)
        {
            foreach (var (c, needs) in Needs)
                if (cmd.StartsWith(c, StringComparison.Ordinal))
                {
                    if (!needs.Any(s.Permissions.Contains)) throw new ApiError("The '" + needs[0] + "' permission is required.");
                    return;
                }
        }

        async Task<object> RunAsync(ExtState s, string cmd, object arg, int? ctx, List<ExtView> views)
        {
            CheckPermission(s, cmd);
            var p = arg as Dict ?? new Dict();
            var me = ctx == null ? null : views.FirstOrDefault(v => v.Key == ctx);
            int cur = me != null && me.Kind == "window" ? me.WindowId : MainWindow;
            var tabs = views.Where(IsTab).OrderBy(v => v.WindowId).ThenBy(v => v.Index).ToList();
            ExtView ActiveOf(int win) => tabs.FirstOrDefault(v => v.WindowId == win && v.Active);
            ExtView Tab(object o)
            {
                var k = Key(o);
                var v = k == null ? ActiveOf(cur) : tabs.FirstOrDefault(x => x.Key == k);
                if (v == null) throw new ApiError(k == null ? "No current tab" : "No tab with that id.");
                return v;
            }
            int Win(object o) { var w = Int(o) ?? -2; return w == -2 ? cur : w == -3 ? _lastWindow : w == MainWindow || tabs.Any(t => t.WindowId == w) ? w : MainWindow; }
            async Task<Dict> Fresh(int key)
            {
                var v = (await _shell.ViewsAsync()).FirstOrDefault(x => x.Key == key);
                return v == null ? null : TabInfo(s, v);
            }
            Dict WindowDict(int id, bool populate, List<ExtView> from = null)
            {
                var d = _shell.WindowInfo(id);
                if (d == null) throw new ApiError("No window with id: " + id + ".");
                d["id"] = id; d["incognito"] = false; d["alwaysOnTop"] = false; d["type"] = id == MainWindow ? "normal" : "popup";
                if (populate) d["tabs"] = (from ?? tabs).Where(v => IsTab(v) && v.WindowId == id).Select(v => (object)TabInfo(s, v)).ToList();
                return d;
            }

            switch (cmd)
            {
                case "trace": return true;
                case "hello":
                {
                    // Os eventos só se acrescentam: a parte de fundo dorme e volta, e as páginas dela abrem e fecham. A lista
                    // recomeça quando a extensão é instalada de novo ou atualizada (Reset).
                    var ev = Strings(Get(p, "ev"));
                    var before = string.Join(",", s.Listens.OrderBy(x => x, StringComparer.Ordinal));
                    foreach (var e in ev) s.Listens.Add(e);
                    s.Missing = Strings(Get(p, "miss"));
                    if (string.Join(",", s.Listens.OrderBy(x => x, StringComparer.Ordinal)) != before) _shell.SaveSoon();
                    return true;
                }
                // ---- abas
                case "kind": return views.FirstOrDefault(v => v.Key == Key(arg))?.Kind ?? "tab";
                case "display": return _shell.Displays();
                case "tabs.list": return new Dict { { "tabs", tabs.Select(v => (object)TabInfo(s, v)).ToList() }, { "cur", cur }, { "last", _lastWindow } };
                case "tabs.get": return TabInfo(s, Tab(arg));
                case "tabs.current": return me != null && IsTab(me) ? TabInfo(s, me) : null;
                case "tabs.create":
                {
                    int key = await _shell.CreateTabAsync(SafeUrl(s, Str(p, "url"), true), Bool(Get(p, "active")) != false, Int(Get(p, "index")) ?? -1, Key(Get(p, "opener")) ?? -1);
                    return await Fresh(key) ?? throw new ApiError("a aba não abriu");
                }
                case "tabs.duplicate": { var v = Tab(arg); return await Fresh(await _shell.CreateTabAsync(v.Url, true, v.Index + 1, v.Key)); }
                case "tabs.update":
                {
                    var v = Tab(Get(p, "t"));
                    if (Bool(Get(p, "muted")) is bool mute) { _shell.Mute(v.Key, mute); v.Muted = mute; }
                    if (Bool(Get(p, "active")) == true) { if (v.WindowId == MainWindow) _shell.Activate(v.Key); else _shell.UpdateWindow(v.WindowId, true, null, null, null, null, null, false); }
                    if (Get(p, "url") is string u) await _shell.NavigateAsync(v.Key, SafeUrl(s, u, true));
                    return await Fresh(v.Key);
                }
                case "tabs.remove":
                    foreach (var v in Items(arg).Select(Tab).ToList()) { if (v.WindowId == MainWindow) _shell.CloseTab(v.Key); else _shell.CloseWindow(v.WindowId); }
                    return true;
                case "tabs.move":
                {
                    var r = new List<object>();
                    int at = Int(Get(p, "index")) ?? -1;
                    foreach (var v in Items(Get(p, "t")).Select(Tab).ToList()) { if (v.WindowId == MainWindow) _shell.MoveTab(v.Key, at < 0 ? int.MaxValue : at++); r.Add(await Fresh(v.Key)); }
                    return r;
                }
                case "tabs.highlight": { var v = tabs.FirstOrDefault(x => x.WindowId == MainWindow && x.Index == (Int(Get(p, "index")) ?? -1)) ?? throw new ApiError("No tab at index."); _shell.Activate(v.Key); return true; }
                case "tabs.reload": _shell.Reload(Tab(Get(p, "t")).Key, Bool(Get(p, "hard")) == true); return null;
                case "tabs.back": _shell.Go(Tab(Get(p, "t")).Key, true); return null;
                case "tabs.forward": _shell.Go(Tab(Get(p, "t")).Key, false); return null;
                case "tabs.discard": { var v = Tab(Get(p, "t")); if (!v.Active) _shell.Discard(v.Key); return await Fresh(v.Key); }
                case "tabs.zoom": return _shell.Zoom(Tab(Get(p, "t")).Key, Get(p, "set") == null ? (double?)null : Convert.ToDouble(Get(p, "set"), CultureInfo.InvariantCulture));
                case "tabs.capture":
                {
                    var v = ActiveOf(Win(Get(p, "windowId"))) ?? throw new ApiError("No active tab");
                    bool May(ExtView x) => !x.Protected && (s.Hosts.Contains("<all_urls>") || Granted(s, x) || OwnPage(s, x));
                    if (!May(v)) throw new ApiError("Either the '<all_urls>' or 'activeTab' permission is required.");
                    var shot = await _shell.CaptureAsync(v.Key, Str(p, "format") == "png") ?? throw new ApiError("Failed to capture tab");
                    // A aba pode ter ido para outro site (o do banco, por exemplo) enquanto a imagem era feita.
                    var after = (await _shell.ViewsAsync()).FirstOrDefault(x => x.Key == v.Key);
                    if (after == null || !May(after)) throw new ApiError("Either the '<all_urls>' or 'activeTab' permission is required.");
                    return shot;
                }
                case "grants": return views.Where(x => Granted(s, x)).Select(x => (object)Site(x.Url)).Distinct().ToList(); // sites das abas em que houve o clique
                case "grant": { var v = views.FirstOrDefault(x => x.Key == Key(arg)); return v == null || !CanTouch(s, v) ? false : Granted(s, v) ? (object)Site(v.Url) : true; } // o site do clique, ou "sim" pelo que ela declarou

                // ---- grupos: o Akauan não os desenha, mas a extensão consegue criar e consultar os dela
                case "groups.add":
                {
                    var list = Items(Get(p, "t")).Select(Tab).ToList();
                    var id = Int(Get(p, "group"));
                    if (id != null && !_groups.ContainsKey(id.Value)) throw new ApiError("No group with id: " + id + ".");
                    var g = id != null ? _groups[id.Value] : new Group { Id = ++_groupSeq };
                    _groups[g.Id] = g;
                    foreach (var v in list) { foreach (var o in _groups.Values) o.Tabs.Remove(v.Key); g.Tabs.Add(v.Key); }
                    PruneGroups(tabs);
                    foreach (var v in list) FireGroup(v, views);
                    return g.Id;
                }
                case "groups.remove": foreach (var v in Items(Get(p, "t")).Select(Tab).ToList()) { foreach (var o in _groups.Values) o.Tabs.Remove(v.Key); FireGroup(v, views); } PruneGroups(tabs); return null;
                case "groups.all": PruneGroups(tabs); return _groups.Values.Select(g => (object)GroupDict(g)).ToList();
                case "groups.get": case "groups.update":
                {
                    if (!_groups.TryGetValue(Int(Get(p, "id")) ?? -1, out var g)) throw new ApiError("No group with that id.");
                    if (cmd == "groups.update") { if (Get(p, "title") is string t) g.Title = t; if (Get(p, "color") is string c) g.Color = c; if (Bool(Get(p, "collapsed")) is bool b) g.Collapsed = b; }
                    return GroupDict(g);
                }

                // ---- janelas
                case "windows.get": return WindowDict(Win(Get(p, "id")), Bool(Get(p, "populate")) == true);
                case "windows.all": return tabs.Select(t => t.WindowId).Concat(new[] { MainWindow }).Distinct().OrderBy(x => x).Select(id => (object)WindowDict(id, Bool(Get(p, "populate")) == true)).ToList();
                case "windows.create":
                {
                    var urls = Strings(Get(p, "url")).Select(u => SafeUrl(s, u, true)).ToList();
                    int key;
                    if (Str(p, "type") == "popup" || Str(p, "type") == "panel")
                        key = await _shell.CreateWindowAsync(s.Id, urls.FirstOrDefault() ?? "about:blank", Int(Get(p, "left")), Int(Get(p, "top")), Int(Get(p, "width")), Int(Get(p, "height")));
                    else
                    {
                        // O Akauan tem uma janela normal só: o que iria para outra abre em abas novas.
                        if (urls.Count == 0) urls.Add("about:blank");
                        key = -1;
                        for (int i = 0; i < urls.Count; i++) { int k = await _shell.CreateTabAsync(urls[i], i == 0 && Bool(Get(p, "focused")) != false, -1, -1); if (i == 0) key = k; }
                    }
                    var now = await _shell.ViewsAsync();
                    var v = now.FirstOrDefault(x => x.Key == key) ?? throw new ApiError("a janela não abriu");
                    var w = WindowDict(v.WindowId, true, now);
                    if (v.WindowId == MainWindow) w["tabs"] = new List<object> { TabInfo(s, v) };
                    return w;
                }
                case "windows.update":
                {
                    int id = Win(Get(p, "id"));
                    _shell.UpdateWindow(id, Bool(Get(p, "focused")), Get(p, "state") as string, Int(Get(p, "left")), Int(Get(p, "top")), Int(Get(p, "width")), Int(Get(p, "height")), Bool(Get(p, "attention")) == true);
                    return WindowDict(id, false);
                }
                case "windows.remove":
                {
                    int id = Int(Get(p, "id")) ?? 0;
                    // Uma extensão não fecha o Akauan inteiro.
                    if (id == MainWindow || !tabs.Any(t => t.WindowId == id)) throw new ApiError("No window with id: " + id + ".");
                    _shell.CloseWindow(id);
                    return null;
                }

                // ---- botão na barra
                case "action.set":
                {
                    string k = Str(p, "k"); var v = Get(p, "v");
                    if (Get(p, "t") == null) { if (v == null) s.Global.Remove(k); else s.Global[k] = v; }
                    else
                    {
                        int key = Tab(Get(p, "t")).Key;
                        if (!s.PerTab.TryGetValue(key, out var d)) s.PerTab[key] = d = new Dictionary<string, object>();
                        if (v == null) d.Remove(k); else d[k] = v;
                    }
                    _shell.ActionChanged(s.Id);
                    return null;
                }
                case "action.get": return ActionValue(s, Str(p, "k"), Get(p, "t") == null ? (int?)null : Tab(Get(p, "t")).Key);
                case "action.settings": return new Dict { { "isOnToolbar", true } };
                case "action.open": _shell.OpenPopup(s.Id); return null;

                // ---- menu do botão direito
                case "menus.create":
                {
                    var id = Get(p, "id");
                    if (s.Menus.Any(x => Same(x.Id, id))) throw new ApiError("Cannot create item with duplicate id " + id);
                    if (s.Menus.Count >= 1000) throw new ApiError("menus demais");
                    var it = new ExtMenuItem { Id = id };
                    FillMenu(it, p);
                    if (it.Parent != null && !s.Menus.Any(x => Same(x.Id, it.Parent))) throw new ApiError("Cannot find menu item with id " + it.Parent);
                    // Filho sem contexto próprio usa o do pai, como no Chrome.
                    if (it.Parent != null && !p.ContainsKey("contexts")) it.Contexts = s.Menus.First(x => Same(x.Id, it.Parent)).Contexts;
                    s.Menus.Add(it);
                    _shell.SaveSoon();
                    return true;
                }
                case "menus.update":
                {
                    var it = s.Menus.FirstOrDefault(x => Same(x.Id, Get(p, "id"))) ?? throw new ApiError("Cannot find menu item with id " + Get(p, "id"));
                    FillMenu(it, Get(p, "props") as Dict ?? new Dict());
                    _shell.SaveSoon();
                    return null;
                }
                case "menus.remove":
                {
                    var it = s.Menus.FirstOrDefault(x => Same(x.Id, Get(p, "id"))) ?? throw new ApiError("Cannot find menu item with id " + Get(p, "id"));
                    RemoveMenu(s, it);
                    _shell.SaveSoon();
                    return null;
                }
                case "menus.clear": s.Menus.Clear(); _shell.SaveSoon(); return null;

                // ---- painel lateral
                case "panel.set":
                {
                    var d = s.Panel;
                    if (Get(p, "t") != null) { int key = Tab(Get(p, "t")).Key; if (!s.PanelPerTab.TryGetValue(key, out d)) s.PanelPerTab[key] = d = new Dictionary<string, object>(); }
                    if (Get(p, "path") is string path) d["path"] = path;
                    if (Bool(Get(p, "enabled")) is bool on) d["enabled"] = on;
                    SyncPanel(ActiveOf(MainWindow)?.Key ?? 0);
                    return null;
                }
                case "panel.get": { var v = Get(p, "t") == null ? null : Tab(Get(p, "t")); return new Dict { { "path", PanelPath(s, v?.Key) }, { "enabled", PanelOn(s, v?.Key) } }; }
                case "panel.open":
                {
                    var v = Get(p, "t") == null ? ActiveOf(MainWindow) : Tab(Get(p, "t"));
                    if (v == null || !OpenPanel(s, v.Key, Get(p, "t") != null)) throw new ApiError("No active side panel for this tab.");
                    SyncPanel(ActiveOf(MainWindow)?.Key ?? 0);
                    return null;
                }
                case "panel.close": { var at = Get(p, "t") == null ? ActiveOf(MainWindow)?.Key ?? 0 : Tab(Get(p, "t")).Key; ClosePanel(s.Id, s.PanelOpen.ContainsKey(at) ? at : 0, ActiveOf(MainWindow)?.Key ?? 0); return null; }
                case "panel.behavior": if (Bool(Get(p, "click")) is bool click) { s.PanelOnClick = click; _shell.SaveSoon(); } return s.PanelOnClick;

                // ---- avisos, atalhos, login e o resto
                case "notify":
                {
                    var id = Str(p, "id");
                    s.Notices.Add(id);
                    _shell.Notify(s.Id, id, Str(p, "title"), Str(p, "message"), Strings(Get(p, "buttons")).ToArray(), Bool(Get(p, "stay")) == true);
                    return null;
                }
                case "notify.clear": { var id = Str(p, "id"); bool had = s.Notices.Remove(id); if (had) _shell.ClearNotice(s.Id, id); return had; }
                case "notify.all": return s.Notices.ToDictionary(x => x, x => (object)true);
                case "commands.all":
                    return ((Get(s.Manifest, "commands") as Dict) ?? new Dict()).Select(kv => (object)new Dict
                    {
                        { "name", kv.Key }, { "description", Str(kv.Value as Dict, "description") },
                        { "shortcut", s.Shortcuts.FirstOrDefault(x => x.Value == kv.Key).Key ?? "" },
                    }).ToList();
                case "auth":
                {
                    var u = Str(p, "url");
                    if (!u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) throw new ApiError("Authorization page could not be loaded.");
                    return await _shell.AuthAsync(s.Id, u, Bool(Get(p, "interactive")) == true) ?? throw new ApiError("The user did not approve access.");
                }
                // ---- scripts de usuário (ExtScripts.cs)
                case "us.sync": case "us.build": case "us.commit": case "us.drop": case "us.get": case "us.check": case "us.del": case "us.once": case "us.done":
                {
                    var us = s.Scripts ?? (s.Scripts = new ExtScripts(_shell.Folder(s.Id)));
                    var ids = Get(p, "ids") == null ? null : Strings(Get(p, "ids"));
                    try
                    {
                        switch (cmd)
                        {
                            case "us.sync": return us.Sync();
                            case "us.build": return us.Build(Items(Get(p, "list")).OfType<Dict>().ToList(), Bool(Get(p, "update")) == true);
                            case "us.commit": us.Commit(ids ?? new List<string>()); return null;
                            case "us.drop": us.Drop(ids ?? new List<string>()); return null;
                            case "us.get": return us.List(ids);
                            case "us.check": return us.Check(ids);
                            case "us.del": us.Remove(ids ?? new List<string>()); return null;
                            case "us.once": return us.Once(Get(p, "js"), Str(p, "world"), Str(p, "worldId"));
                            default: us.Done(Str(p, "path")); return null;
                        }
                    }
                    catch (ExtScriptError ex) { throw new ApiError(ex.Message); }
                    catch (IOException ex) { throw new ApiError("Não deu para gravar o script: " + ex.Message); }
                }
                case "options": _shell.OpenOptions(s.Id); return null;
                case "search": _shell.Search(Str(p, "text"), Bool(Get(p, "tab")) == true); return null;
                case "download": _shell.Download(SafeUrl(s, Str(p, "url"), false), Str(p, "filename")); return s.Calls;
                case "perm.request":
                {
                    // Só o que o manifest declarou como opcional pode ser pedido.
                    var perms = Strings(Get(p, "permissions"));
                    var origins = Strings(Get(p, "origins"));
                    var optional = new HashSet<string>(Strings(Get(s.Manifest, "optional_permissions")).Concat(Strings(Get(s.Manifest, "optional_host_permissions"))));
                    if (perms.Any(x => !optional.Contains(x) && !s.Permissions.Contains(x))) throw new ApiError("Only permissions specified in the manifest may be requested.");
                    if (origins.Any(o => !CoveredBy(optional, o) && !s.Hosts.Contains(HostOnly(o)))) throw new ApiError("Only permissions specified in the manifest may be requested.");
                    return await _shell.AskPermissionsAsync(s.Id, perms.Where(x => !s.Permissions.Contains(x)).ToList(), origins.Where(o => !s.Hosts.Contains(HostOnly(o))).ToList());
                }
            }
            throw new ApiError("função desconhecida: " + cmd);
        }

        static readonly Regex Pattern = new Regex(@"^(\*|https?)://(\*|(?:\*\.)?[^/*:]+)(:\d+|:\*)?(/.*)$", RegexOptions.IgnoreCase);
        internal static bool CoveredBy(HashSet<string> optional, string origin)
        {
            if (optional.Contains(origin) || optional.Contains("<all_urls>")) return true;
            // Padrão com padrão, sem inventar um endereço de exemplo: "site.com" não cobre "*.site.com" (os subdomínios).
            var m = Pattern.Match(origin);
            if (!m.Success) return false;
            string G(Match x, int i) => x.Groups[i].Value.ToLowerInvariant();
            bool Host(string h, string w) => w == "*" || h == w || (w.StartsWith("*.") && (h == w.Substring(2) || h.EndsWith(w.Substring(1), StringComparison.Ordinal)));
            var known = optional.Select(p => Pattern.Match(p)).Where(x => x.Success).ToList();
            foreach (var scheme in G(m, 1) == "*" ? new[] { "http", "https" } : new[] { G(m, 1) })
                if (!known.Any(x => (G(x, 1) == "*" || G(x, 1) == scheme) && Host(G(m, 2), G(x, 2)) && (x.Groups[3].Value.TrimStart(':', '*').Length == 0 || x.Groups[3].Value == m.Groups[3].Value) &&
                                    (x.Groups[4].Value == "/*" || x.Groups[4].Value == m.Groups[4].Value))) return false;
            return true;
        }

        void PruneGroups(List<ExtView> tabs)
        {
            foreach (var g in _groups.Values) g.Tabs.RemoveWhere(k => !tabs.Any(t => t.Key == k));
            foreach (var id in _groups.Values.Where(g => g.Tabs.Count == 0).Select(g => g.Id).ToList()) _groups.Remove(id);
        }

        void FireGroup(ExtView v, List<ExtView> views)
        {
            foreach (var s in _ext.Values.ToList())
                if (s.Listens.Contains("tabs.onUpdated")) { var info = TabInfo(s, v); Fire(s, "tabs.onUpdated", views, T(v.Key), new Dict { { "groupId", info["groupId"] } }, info); }
        }

        static Dict GroupDict(Group g) => new Dict { { "id", g.Id }, { "title", g.Title }, { "color", g.Color }, { "collapsed", g.Collapsed }, { "windowId", MainWindow }, { "shared", false } };

        /// <summary>Endereços que uma extensão pode abrir: sites e as próprias páginas. Nada de arquivos do computador nem telas do motor.</summary>
        static string SafeUrl(ExtState s, string u, bool blank)
        {
            if (string.IsNullOrEmpty(u)) { if (blank) return "about:blank"; throw new ApiError("Invalid url"); }
            // "Nova aba" do Chrome e do Edge: a página em branco daqui.
            if (blank && Regex.IsMatch(u, "^(chrome|edge|brave)://(newtab|new-tab-page|new-tab-page-third-party)/?$", RegexOptions.IgnoreCase)) return "about:blank";
            if (u == "about:blank" || Regex.IsMatch(u, "^https?://", RegexOptions.IgnoreCase) || u.StartsWith("chrome-extension://" + s.Id + "/", StringComparison.Ordinal)) return u;
            if (!blank && (u.StartsWith("data:") || u.StartsWith("blob:"))) return u;
            throw new ApiError("Invalid url: \"" + (u.Length > 80 ? u.Substring(0, 80) : u) + "\".");
        }

        // ------------------------------------------------------------------ Botão

        /// <summary>Valor em vigor para uma aba (o da aba, o geral ou o do manifest).</summary>
        public object ActionValue(ExtState s, string k, int? tab)
        {
            if (tab != null && s.PerTab.TryGetValue(tab.Value, out var d) && d.TryGetValue(k, out var v)) return v;
            if (s.Global.TryGetValue(k, out v)) return v;
            switch (k)
            {
                case "popup": return s.DefaultPopup;
                case "title": return s.DefaultTitle.Length > 0 && !s.DefaultTitle.StartsWith("__MSG_") ? s.DefaultTitle : s.Name;
                case "on": return true;
                case "badge": return "";
                default: return null;
            }
        }

        /// <summary>
        /// Clique no botão. Devolve o que mostrar: "popup" (a janelinha, em path), "panel", "evento" (a extensão trata) ou
        /// "nada" (ela não faz nada com o clique: quem chama mostra as opções).
        /// </summary>
        public async Task<(string what, string path)> ClickAsync(string id)
        {
            var s = Find(id);
            if (s == null) return ("nada", "");
            var views = await _shell.ViewsAsync();
            var tab = views.FirstOrDefault(v => v.Kind == "tab" && v.Active && !v.OtherAccount);
            if (ActionValue(s, "on", tab?.Key) as bool? == false) return ("desligado", "");
            Grant(s, tab);
            if (s.PanelOnClick && tab != null && PanelPath(s, tab.Key).Length > 0 && PanelOn(s, tab.Key))
            {
                // O clique abre e, de novo, fecha, como no Chrome.
                int at = s.PanelOpen.ContainsKey(tab.Key) ? tab.Key : 0;
                if (s.PanelOpen.ContainsKey(at)) ClosePanel(s.Id, at, tab.Key);
                else { OpenPanel(s, tab.Key, false); SyncPanel(tab.Key); }
                return ("panel", "");
            }
            var popup = ActionValue(s, "popup", tab?.Key) as string ?? "";
            if (popup.Length > 0) return ("popup", popup);
            if (!s.Listens.Contains("action.onClicked") || tab == null) return ("nada", "");
            Fire(s, "action.onClicked", views, TabInfo(s, tab));
            return ("evento", "");
        }

        // ------------------------------------------------------------------ Painel lateral

        string PanelPath(ExtState s, int? tab)
        {
            if (tab != null && s.PanelPerTab.TryGetValue(tab.Value, out var d) && d.TryGetValue("path", out var v)) return v as string ?? "";
            return s.Panel.TryGetValue("path", out v) ? v as string ?? "" : s.DefaultPanel;
        }

        bool PanelOn(ExtState s, int? tab)
        {
            if (tab != null && s.PanelPerTab.TryGetValue(tab.Value, out var d) && d.TryGetValue("enabled", out var v)) return v as bool? != false;
            return !s.Panel.TryGetValue("enabled", out v) || v as bool? != false;
        }

        int _panelSeq;

        /// <summary>Marca o painel como aberto: só desta aba, se ela tem opções próprias (ou se foi pedido para ela).</summary>
        bool OpenPanel(ExtState s, int tab, bool forTab)
        {
            if (PanelPath(s, tab).Length == 0 || !PanelOn(s, tab)) return false;
            bool own = forTab || (s.PanelPerTab.TryGetValue(tab, out var d) && d.ContainsKey("path"));
            s.PanelOpen[own ? tab : 0] = ++_panelSeq;
            return true;
        }

        /// <summary>Atalho "abrir painel" da extensão.</summary>
        public void TogglePanel(string ext, int tab)
        {
            var s = Find(ext);
            if (s == null) return;
            int at = s.PanelOpen.ContainsKey(tab) ? tab : 0;
            if (s.PanelOpen.ContainsKey(at)) ClosePanel(ext, at, tab); else if (OpenPanel(s, tab, false)) SyncPanel(tab);
        }

        public void ClosePanel(string ext, int scope, int activeTab)
        {
            var s = Find(ext);
            if (s != null) s.PanelOpen.Remove(scope);
            _shell.DisposePanel(ext, scope);
            SyncPanel(activeTab);
        }

        /// <summary>Qual painel esta aba mostra: o dela, ou o geral de alguma extensão; o aberto por último ganha.</summary>
        void SyncPanel(int tab)
        {
            foreach (bool own in new[] { true, false })
            {
                var hit = _ext.Values.Where(s => s.PanelOpen.ContainsKey(own ? tab : 0) && (own ? tab != 0 : true) && PanelOn(s, tab)).OrderByDescending(s => s.PanelOpen[own ? tab : 0]).FirstOrDefault();
                if (hit == null) continue;
                var path = PanelPath(hit, own ? tab : (int?)null);
                if (path.Length > 0) { _shell.ShowPanel(hit.Id, own ? tab : 0, path); return; }
            }
            _shell.ShowPanel(null, 0, null);
        }

        // ------------------------------------------------------------------ Menu do botão direito

        static bool Same(object a, object b) => a != null && b != null && Convert.ToString(a, CultureInfo.InvariantCulture) == Convert.ToString(b, CultureInfo.InvariantCulture) && (a is string) == (b is string);

        static void FillMenu(ExtMenuItem it, Dict p)
        {
            if (Get(p, "parentId") != null) it.Parent = Get(p, "parentId");
            if (Get(p, "title") is string t) it.Title = t;
            if (Get(p, "type") is string ty) it.Type = ty;
            if (Bool(Get(p, "checked")) is bool c) it.Checked = c;
            if (Bool(Get(p, "enabled")) is bool e) it.Enabled = e;
            if (Bool(Get(p, "visible")) is bool v) it.Visible = v;
            if (Get(p, "contexts") is string one) it.Contexts = new List<string> { one };
            else if (Get(p, "contexts") != null) it.Contexts = Strings(Get(p, "contexts"));
            if (Get(p, "documentUrlPatterns") != null) it.DocumentPatterns = Strings(Get(p, "documentUrlPatterns"));
            if (Get(p, "targetUrlPatterns") != null) it.TargetPatterns = Strings(Get(p, "targetUrlPatterns"));
        }

        static void RemoveMenu(ExtState s, ExtMenuItem it)
        {
            s.Menus.Remove(it);
            foreach (var child in s.Menus.Where(x => Same(x.Parent, it.Id)).ToList()) RemoveMenu(s, child);
        }

        /// <summary>Onde a pessoa clicou com o botão direito.</summary>
        public sealed class MenuTarget
        {
            public string PageUrl = "", FrameUrl = "", LinkUrl = "", SrcUrl = "", Media = "", Selection = "";
            public bool Editable, MainFrame = true, OnButton;
        }

        /// <summary>Itens da extensão que cabem neste clique, já com o texto pronto. parent null: os do primeiro nível.</summary>
        public List<ExtMenuItem> MenuFor(ExtState s, MenuTarget t, ExtMenuItem parent = null)
        {
            var kinds = new HashSet<string>();
            if (t.OnButton) { kinds.Add("action"); kinds.Add("browser_action"); kinds.Add("page_action"); }
            else
            {
                if (t.LinkUrl.Length > 0) kinds.Add("link");
                if (t.Media.Length > 0) kinds.Add(t.Media);
                if (t.Editable) kinds.Add("editable");
                if (t.Selection.Length > 0) kinds.Add("selection");
                if (!t.MainFrame) kinds.Add("frame");
                if (kinds.Count == 0 || (kinds.Count == 1 && kinds.Contains("frame"))) kinds.Add("page");
            }
            bool Fits(ExtMenuItem it)
            {
                if (!it.Visible || !(it.Contexts.Any(kinds.Contains) || (!t.OnButton && it.Contexts.Contains("all")))) return false;
                if (it.DocumentPatterns.Count > 0 && !it.DocumentPatterns.Any(p => MatchPattern.Hit(p, t.MainFrame || t.FrameUrl.Length == 0 ? t.PageUrl : t.FrameUrl))) return false;
                if (it.TargetPatterns.Count > 0 && !it.TargetPatterns.Any(p => MatchPattern.Hit(p, t.SrcUrl.Length > 0 ? t.SrcUrl : t.LinkUrl))) return false;
                return true;
            }
            return s.Menus.Where(it => (parent == null ? it.Parent == null : Same(it.Parent, parent.Id)) && Fits(it)).ToList();
        }

        public static string MenuTitle(ExtMenuItem it, string selection)
        {
            var sel = Regex.Replace(selection ?? "", @"\s+", " ").Trim();
            if (sel.Length > 40) sel = sel.Substring(0, 40) + "…";
            return it.Title.Replace("%s", sel);
        }

        public async Task MenuClickAsync(string ext, ExtMenuItem it, MenuTarget t)
        {
            var s = Find(ext);
            if (s == null) return;
            var views = await _shell.ViewsAsync();
            var tab = views.FirstOrDefault(v => v.Kind == "tab" && v.Active && !v.OtherAccount);
            Grant(s, tab);
            var info = new Dict { { "menuItemId", it.Id }, { "editable", t.Editable }, { "pageUrl", t.PageUrl } };
            if (it.Parent != null) info["parentMenuItemId"] = it.Parent;
            if (it.Type == "checkbox" || it.Type == "radio")
            {
                info["wasChecked"] = it.Checked;
                if (it.Type == "checkbox") it.Checked = !it.Checked;
                else
                {
                    // Botões de escolha vizinhos formam um grupo: só um fica marcado.
                    var sib = s.Menus.Where(x => (x.Parent == null && it.Parent == null) || Same(x.Parent, it.Parent)).ToList();
                    int i = sib.IndexOf(it);
                    for (int j = i; j >= 0 && sib[j].Type == "radio"; j--) sib[j].Checked = false;
                    for (int j = i; j < sib.Count && sib[j].Type == "radio"; j++) sib[j].Checked = false;
                    it.Checked = true;
                }
                info["checked"] = it.Checked;
                _shell.SaveSoon();
            }
            if (!t.OnButton)
            {
                if (t.LinkUrl.Length > 0) info["linkUrl"] = t.LinkUrl;
                if (t.Media.Length > 0) info["mediaType"] = t.Media;
                if (t.SrcUrl.Length > 0) info["srcUrl"] = t.SrcUrl;
                if (t.Selection.Length > 0) info["selectionText"] = t.Selection;
                if (t.MainFrame) info["frameId"] = 0; else info["frameUrl"] = t.FrameUrl;
            }
            Fire(s, "menus.onClicked", views, info, tab == null ? null : TabInfo(s, tab));
        }

        // ------------------------------------------------------------------ Atalhos

        /// <summary>A combinação é de alguma extensão? Devolve de quem e o comando.</summary>
        public (string ext, string command) Shortcut(string combo)
        {
            foreach (var s in _ext.Values) if (s.Shortcuts.TryGetValue(combo, out var c)) return (s.Id, c);
            return (null, null);
        }

        public async Task CommandAsync(string ext, string command)
        {
            var s = Find(ext);
            if (s == null) return;
            var views = await _shell.ViewsAsync();
            var tab = views.FirstOrDefault(v => v.Kind == "tab" && v.Active && !v.OtherAccount);
            Grant(s, tab);
            Fire(s, "commands.onCommand", views, command, tab == null ? null : TabInfo(s, tab));
        }

        // ------------------------------------------------------------------ Avisos às extensões

        bool Heard(string ev) => _ext.Values.Any(s => s.Listens.Contains(ev));

        void Fire(ExtState s, string ev, List<ExtView> views, params object[] args)
        {
            if (!s.Listens.Contains(ev)) return;
            _shell.Post(Json.Of(new Dict { { "ev", ev }, { "to", new[] { s.Id } }, { "p", args }, { "v", ViewList(views) } }));
        }

        public void NoticeEvent(string ext, string id, string what, int button = 0)
        {
            var s = Find(ext);
            if (s == null) return;
            var none = new List<ExtView>();
            if (what == "button") Fire(s, "notify.onButtonClicked", none, id, button);
            else if (what == "click") Fire(s, "notify.onClicked", none, id);
            else if (s.Notices.Remove(id)) Fire(s, "notify.onClosed", none, id, true);
        }

        /// <summary>Alguma extensão quer saber das abas? (Sem isso, trocar de aba e navegar não custam nada.)</summary>
        public bool WatchesTabs => Heard("tabs.onUpdated") || Heard("tabs.onActivated") || Heard("tabs.onCreated") || Heard("tabs.onRemoved") || Heard("tabs.onHighlighted") || Heard("tabs.onMoved");

        /// <summary>"changes" traz só o que mudou: status, url, title, favIconUrl, audible, mutedInfo.</summary>
        public async Task TabUpdatedAsync(int key, Dict changes)
        {
            foreach (var s in _ext.Values)
            {
                // Página nova: o que a extensão pôs no botão só para esta aba termina. Site novo: o acesso pelo clique também.
                if (Get(changes, "status") as string == "loading" && s.PerTab.Remove(key)) _shell.ActionChanged(s.Id);
                if (Get(changes, "url") is string to && s.Grants.TryGetValue(key, out var site) && site != Site(to)) s.Grants.Remove(key);
            }
            if (!Heard("tabs.onUpdated")) return;
            var views = await _shell.ViewsAsync();
            var v = views.FirstOrDefault(x => x.Key == key);
            if (v == null || !IsTab(v)) return;
            foreach (var s in _ext.Values.Where(x => x.Listens.Contains("tabs.onUpdated")).ToList())
            {
                var c = new Dict(changes);
                if (!CanSee(s, v)) { c.Remove("url"); c.Remove("title"); c.Remove("favIconUrl"); }
                if (c.Count > 0) Fire(s, "tabs.onUpdated", views, T(key), c, TabInfo(s, v));
            }
        }

        public async Task TabActivatedAsync(int key)
        {
            if (_ext.Values.Any(s => s.PanelOpen.Count > 0)) SyncPanel(key);
            if (!Heard("tabs.onActivated") && !Heard("tabs.onHighlighted")) return;
            var views = await _shell.ViewsAsync();
            if (!views.Any(v => v.Key == key && IsTab(v))) return;
            foreach (var s in _ext.Values.ToList())
            {
                Fire(s, "tabs.onActivated", views, new Dict { { "tabId", T(key) }, { "windowId", MainWindow } });
                Fire(s, "tabs.onHighlighted", views, new Dict { { "tabIds", new object[] { T(key) } }, { "windowId", MainWindow } });
            }
        }

        public async Task TabCreatedAsync(int key)
        {
            if (!Heard("tabs.onCreated")) return;
            var views = await _shell.ViewsAsync();
            var v = views.FirstOrDefault(x => x.Key == key);
            if (v == null || !IsTab(v)) return;
            foreach (var s in _ext.Values.ToList()) Fire(s, "tabs.onCreated", views, TabInfo(s, v));
        }

        public void TabRemoved(int key, int window)
        {
            foreach (var s in _ext.Values)
            {
                s.PerTab.Remove(key); s.PanelPerTab.Remove(key); s.Grants.Remove(key);
                if (s.PanelOpen.Remove(key)) _shell.DisposePanel(s.Id, key);
                Fire(s, "tabs.onRemoved", new List<ExtView>(), T(key), new Dict { { "windowId", window }, { "isWindowClosing", window != MainWindow } });
                if (window != MainWindow) Fire(s, "windows.onRemoved", new List<ExtView>(), window);
            }
        }

        public void WindowFocus(int window)
        {
            bool on = window > 0;
            if (on && window == _lastWindow && _focused) return;
            if (!on && !_focused) return;
            _focused = on;
            if (on) _lastWindow = window;
            foreach (var s in _ext.Values) Fire(s, "windows.onFocusChanged", new List<ExtView>(), window);
        }

        public void WindowCreated(int window)
        {
            foreach (var s in _ext.Values)
                if (s.Listens.Contains("windows.onCreated") && _shell.WindowInfo(window) is Dict d) { d["id"] = window; d["type"] = "popup"; d["incognito"] = false; Fire(s, "windows.onCreated", new List<ExtView>(), d); }
        }
    }
}
