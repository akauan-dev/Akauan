// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Pluma
{
    sealed class ImportSource
    {
        public string Name;     // "Microsoft Edge · Pessoal"
        public string Browser;  // "Edge", "Chrome", "Brave", "Firefox"
        public string Kind;     // "chromium" | "firefox"
        public string Dir;
        public override string ToString() => Name;
    }

    sealed class ImportResult
    {
        public List<FavNode> Bar = new List<FavNode>();
        public List<FavNode> Other = new List<FavNode>();
        public int History, Icons;
        public string Engine;
        public readonly List<string> Problems = new List<string>();
    }

    /// <summary>
    /// Importação de favoritos, histórico, ícones e buscador de outros navegadores.
    /// Senhas e sessões de login não são importadas (ver LEIA-ME).
    /// </summary>
    static class Importer
    {
        static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        // ------------------------------------------------------------------ Detecção

        public static List<ImportSource> Detect()
        {
            var list = new List<ImportSource>();
            AddChromium(list, "Edge", "Microsoft Edge", Path.Combine(Local, @"Microsoft\Edge\User Data"));
            AddChromium(list, "Chrome", "Google Chrome", Path.Combine(Local, @"Google\Chrome\User Data"));
            AddChromium(list, "Brave", "Brave", Path.Combine(Local, @"BraveSoftware\Brave-Browser\User Data"));
            AddFirefox(list);
            return list;
        }

        static void AddChromium(List<ImportSource> list, string browser, string display, string root)
        {
            try
            {
                if (!Directory.Exists(root)) return;
                var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var ls = Json.S.DeserializeObject(File.ReadAllText(Path.Combine(root, "Local State"), Encoding.UTF8)) as Dictionary<string, object>;
                    if (Get(Get(ls, "profile"), "info_cache") is Dictionary<string, object> cache)
                        foreach (var kv in cache)
                            if (Get(kv.Value, "name") is string n) names[kv.Key] = n;
                }
                catch { }
                var dirs = Directory.GetDirectories(root)
                    .Where(d => File.Exists(Path.Combine(d, "Bookmarks")) || File.Exists(Path.Combine(d, "History")))
                    .OrderBy(d => Path.GetFileName(d) == "Default" ? "" : Path.GetFileName(d));
                foreach (var d in dirs)
                {
                    var key = Path.GetFileName(d);
                    var pname = names.TryGetValue(key, out var n) ? n : (key == "Default" ? L.T("Perfil principal") : key);
                    list.Add(new ImportSource { Name = display + " · " + pname, Browser = browser, Kind = "chromium", Dir = d });
                }
            }
            catch (Exception ex) { Log.Write("Detectar " + display + ": " + ex.Message); }
        }

        static void AddFirefox(List<ImportSource> list)
        {
            try
            {
                var root = Path.Combine(Roaming, @"Mozilla\Firefox\Profiles");
                if (!Directory.Exists(root)) return;
                foreach (var d in Directory.GetDirectories(root))
                {
                    if (!File.Exists(Path.Combine(d, "places.sqlite"))) continue;
                    var name = Path.GetFileName(d);
                    int dot = name.IndexOf('.');
                    if (dot >= 0) name = name.Substring(dot + 1);
                    list.Add(new ImportSource { Name = "Mozilla Firefox · " + name, Browser = "Firefox", Kind = "firefox", Dir = d });
                }
            }
            catch (Exception ex) { Log.Write("Detectar Firefox: " + ex.Message); }
        }

        static object Get(object o, string key) =>
            o is Dictionary<string, object> d && d.TryGetValue(key, out var v) ? v : null;

        static IEnumerable<object> Items(object o) => o is IEnumerable e && !(o is string) && !(o is IDictionary) ? e.Cast<object>() : Enumerable.Empty<object>();

        // ------------------------------------------------------------------ Execução

        public static ImportResult Run(ImportSource src, bool favorites, bool history, bool icons, bool engine,
                                       History hist, Action<string> progress)
        {
            var r = new ImportResult();
            if (src.Kind == "chromium") RunChromium(src, favorites, history, icons, engine, hist, progress, r);
            else RunFirefox(src, favorites, history, icons, hist, progress, r);
            return r;
        }

        /// <summary>
        /// Copia o arquivo de banco de dados para a pasta temporária. O navegador de origem pode estar
        /// aberto; se ele tiver travado o arquivo, a mensagem pede para fechá-lo.
        /// </summary>
        static string CopyDb(string path, string browser)
        {
            var tmp = Path.Combine(Path.GetTempPath(), "pluma-import-" + Guid.NewGuid().ToString("N") + ".db");
            try
            {
                foreach (var suffix in new[] { "", "-wal" })
                {
                    var from = path + suffix;
                    if (!File.Exists(from)) continue;
                    using (var s = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var d = File.Create(tmp + suffix))
                        s.CopyTo(d);
                }
                return tmp;
            }
            catch (IOException)
            {
                Cleanup(tmp);
                throw new IOException(L.T("O ") + browser + L.T(" está usando os arquivos. Feche o ") + browser + L.T(" e tente de novo."));
            }
        }

        static void Cleanup(string tmp)
        {
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
                try { File.Delete(tmp + suffix); } catch { }
        }

        static void RunChromium(ImportSource src, bool favorites, bool history, bool icons, bool engine,
                                History hist, Action<string> progress, ImportResult r)
        {
            // Favoritos: arquivo JSON "Bookmarks".
            if (favorites)
            {
                progress(L.T("Lendo favoritos…"));
                try
                {
                    var file = Path.Combine(src.Dir, "Bookmarks");
                    if (File.Exists(file))
                    {
                        var root = Json.S.DeserializeObject(File.ReadAllText(file, Encoding.UTF8));
                        var roots = Get(root, "roots");
                        r.Bar = Items(Get(Get(roots, "bookmark_bar"), "children")).Select(ConvertChromium).Where(n => n != null).ToList();
                        r.Other = Items(Get(Get(roots, "other"), "children")).Select(ConvertChromium).Where(n => n != null).ToList();
                    }
                }
                catch (Exception ex) { r.Problems.Add(L.T("Favoritos: ") + ex.Message); }
            }

            // Histórico: banco SQLite "History".
            if (history)
            {
                progress(L.T("Lendo histórico…"));
                var file = Path.Combine(src.Dir, "History");
                if (File.Exists(file))
                {
                    string tmp = null;
                    try
                    {
                        tmp = CopyDb(file, src.Browser);
                        var items = new List<HistEntry>();
                        using (var db = Db.Open(tmp, true))
                        using (var st = db.Prepare("SELECT url, title, visit_count, typed_count, last_visit_time FROM urls " +
                                                   "WHERE hidden = 0 ORDER BY last_visit_time DESC LIMIT 100000"))
                            while (st.Step())
                            {
                                long us = st.Long(4); // microssegundos desde 01/01/1601 (UTC)
                                long ticks = us > 0 ? DateTime.FromFileTimeUtc(us * 10).Ticks : DateTime.UtcNow.AddYears(-1).Ticks;
                                items.Add(new HistEntry { Url = st.Text(0), Title = st.Text(1), Visits = (int)st.Long(2), Typed = (int)st.Long(3), Last = ticks });
                            }
                        r.History = hist.Merge(items);
                    }
                    catch (Exception ex) { r.Problems.Add(L.T("Histórico: ") + ex.Message); }
                    finally { if (tmp != null) Cleanup(tmp); }
                }
            }

            // Ícones: banco SQLite "Favicons" (só dos sites que estão nos favoritos).
            if (icons)
            {
                progress(L.T("Copiando ícones dos sites…"));
                var file = Path.Combine(src.Dir, "Favicons");
                var wanted = HostsOf(r.Bar.Concat(r.Other));
                if (File.Exists(file) && wanted.Count > 0)
                {
                    string tmp = null;
                    try
                    {
                        tmp = CopyDb(file, src.Browser);
                        var best = new Dictionary<string, KeyValuePair<long, byte[]>>(StringComparer.Ordinal);
                        using (var db = Db.Open(tmp, true))
                        using (var st = db.Prepare("SELECT m.page_url, b.image_data, b.width FROM icon_mapping m " +
                                                   "JOIN favicon_bitmaps b ON b.icon_id = m.icon_id"))
                            while (st.Step())
                                Keep(best, wanted, st.Text(0), st.Blob(1), st.Long(2));
                        foreach (var kv in best)
                            if (FaviconCache.Save("https://" + kv.Key + "/", kv.Value.Value)) r.Icons++;
                    }
                    catch (Exception ex) { r.Problems.Add(L.T("Ícones: ") + ex.Message); }
                    finally { if (tmp != null) Cleanup(tmp); }
                }
            }

            // Buscador padrão: arquivo "Preferences".
            if (engine)
            {
                try
                {
                    var prefs = Json.S.DeserializeObject(File.ReadAllText(Path.Combine(src.Dir, "Preferences"), Encoding.UTF8));
                    var url = Get(Get(Get(prefs, "default_search_provider_data"), "template_url_data"), "url") as string;
                    r.Engine = EngineFromUrl(url);
                }
                catch { }
            }
        }

        static FavNode ConvertChromium(object o)
        {
            var type = Get(o, "type") as string;
            var name = (Get(o, "name") as string) ?? "";
            if (type == "url")
            {
                var url = Get(o, "url") as string;
                return string.IsNullOrEmpty(url) ? null : FavNode.Link(name, url);
            }
            if (type == "folder")
            {
                var f = FavNode.Folder(name);
                f.Children.AddRange(Items(Get(o, "children")).Select(ConvertChromium).Where(n => n != null));
                return f;
            }
            return null;
        }

        static void RunFirefox(ImportSource src, bool favorites, bool history, bool icons,
                               History hist, Action<string> progress, ImportResult r)
        {
            var places = Path.Combine(src.Dir, "places.sqlite");
            string tmp = null;
            try
            {
                tmp = CopyDb(places, "Firefox");
                using (var db = Db.Open(tmp, true))
                {
                    if (favorites)
                    {
                        progress(L.T("Lendo favoritos…"));
                        var nodes = new Dictionary<long, FavNode>();
                        var parentOf = new Dictionary<long, long>();
                        var order = new List<long>();
                        long toolbar = -1, menu = -1, unfiled = -1;
                        using (var st = db.Prepare("SELECT b.id, b.type, b.parent, b.title, p.url, b.guid FROM moz_bookmarks b " +
                                                   "LEFT JOIN moz_places p ON p.id = b.fk ORDER BY b.parent, b.position"))
                            while (st.Step())
                            {
                                long id = st.Long(0), type = st.Long(1), parent = st.Long(2);
                                var title = st.Text(3) ?? "";
                                var url = st.Text(4);
                                var guid = st.Text(5) ?? "";
                                if (guid == "toolbar_____") toolbar = id;
                                else if (guid == "menu________") menu = id;
                                else if (guid == "unfiled_____") unfiled = id;
                                FavNode n = null;
                                if (type == 2) n = FavNode.Folder(title);
                                else if (type == 1 && !string.IsNullOrEmpty(url) && !url.StartsWith("place:", StringComparison.Ordinal)) n = FavNode.Link(title, url);
                                if (n == null) continue;
                                nodes[id] = n;
                                parentOf[id] = parent;
                                order.Add(id);
                            }
                        foreach (var id in order)
                            if (nodes.TryGetValue(parentOf[id], out var p) && p.IsFolder) p.Children.Add(nodes[id]);
                        if (nodes.TryGetValue(toolbar, out var tb)) r.Bar = tb.Children;
                        if (nodes.TryGetValue(menu, out var mn) && mn.Children.Count > 0) r.Other.Add(Rename(mn, L.T("Menu de favoritos")));
                        if (nodes.TryGetValue(unfiled, out var un)) r.Other.AddRange(un.Children);
                    }
                    if (history)
                    {
                        progress(L.T("Lendo histórico…"));
                        var items = new List<HistEntry>();
                        using (var st = db.Prepare("SELECT url, title, visit_count, typed, last_visit_date FROM moz_places " +
                                                   "WHERE hidden = 0 AND visit_count > 0 ORDER BY last_visit_date DESC LIMIT 100000"))
                            while (st.Step())
                            {
                                long us = st.Long(4); // microssegundos desde 01/01/1970
                                long ticks = us > 0 ? new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(us * 10).Ticks : DateTime.UtcNow.AddYears(-1).Ticks;
                                items.Add(new HistEntry { Url = st.Text(0), Title = st.Text(1), Visits = (int)st.Long(2), Typed = (int)st.Long(3), Last = ticks });
                            }
                        r.History = hist.Merge(items);
                    }
                }
            }
            catch (Exception ex) { r.Problems.Add(ex.Message); }
            finally { if (tmp != null) Cleanup(tmp); }

            if (icons)
            {
                var file = Path.Combine(src.Dir, "favicons.sqlite");
                var wanted = HostsOf(r.Bar.Concat(r.Other));
                if (File.Exists(file) && wanted.Count > 0)
                {
                    progress(L.T("Copiando ícones dos sites…"));
                    string t2 = null;
                    try
                    {
                        t2 = CopyDb(file, "Firefox");
                        var best = new Dictionary<string, KeyValuePair<long, byte[]>>(StringComparer.Ordinal);
                        using (var db = Db.Open(t2, true))
                        using (var st = db.Prepare("SELECT p.page_url, i.data, i.width FROM moz_pages_w_icons p " +
                                                   "JOIN moz_icons_to_pages ip ON ip.page_id = p.id JOIN moz_icons i ON i.id = ip.icon_id"))
                            while (st.Step())
                                Keep(best, wanted, st.Text(0), st.Blob(1), st.Long(2));
                        foreach (var kv in best)
                            if (FaviconCache.Save("https://" + kv.Key + "/", kv.Value.Value)) r.Icons++;
                    }
                    catch (Exception ex) { r.Problems.Add(L.T("Ícones: ") + ex.Message); }
                    finally { if (t2 != null) Cleanup(t2); }
                }
            }
        }

        static FavNode Rename(FavNode n, string title) { n.Title = title; return n; }

        static HashSet<string> HostsOf(IEnumerable<FavNode> nodes)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            void Walk(FavNode n)
            {
                if (n.IsFolder) foreach (var c in n.Children) Walk(c);
                else { var h = Url.SiteKey(Url.Host(n.Url)); if (h.Length > 0) set.Add(h); }
            }
            foreach (var n in nodes) Walk(n);
            return set;
        }

        /// <summary>Guarda, por site, o ícone de tamanho mais próximo de 32 px.</summary>
        static void Keep(Dictionary<string, KeyValuePair<long, byte[]>> best, HashSet<string> wanted, string pageUrl, byte[] data, long width)
        {
            if (data == null || data.Length < 20) return;
            var host = Url.SiteKey(Url.Host(pageUrl));
            if (!wanted.Contains(host)) return;
            long dist = Math.Abs(32 - width);
            if (!best.TryGetValue(host, out var cur) || dist < cur.Key) best[host] = new KeyValuePair<long, byte[]>(dist, data);
        }

        public static string EngineFromUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            var u = url.ToLowerInvariant();
            if (u.Contains("google.")) return "google";
            if (u.Contains("bing.com")) return "bing";
            if (u.Contains("duckduckgo.com")) return "duckduckgo";
            return null;
        }

        // ------------------------------------------------------------------ Arquivo HTML de favoritos

        static readonly Regex HtmlToken = new Regex(
            @"<H3(?<a>[^>]*)>(?<t>.*?)</H3>|<A(?<a>[^>]*)>(?<t>.*?)</A>|(?<open><DL[^>]*>)|(?<close></DL>)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
        static readonly Regex Attr = new Regex(@"(?<k>[A-Za-z_]+)\s*=\s*""(?<v>[^""]*)""", RegexOptions.Compiled);

        /// <summary>Formato de exportação usado por todos os navegadores (Netscape Bookmark File).</summary>
        public static ImportResult ParseHtml(string html)
        {
            var r = new ImportResult();
            var root = FavNode.Folder("raiz");
            FavNode bar = null;
            var stack = new Stack<FavNode>();
            FavNode pending = null;
            foreach (Match m in HtmlToken.Matches(html))
            {
                if (m.Groups["open"].Success)
                {
                    stack.Push(pending ?? (stack.Count == 0 ? root : stack.Peek()));
                    pending = null;
                    continue;
                }
                if (m.Groups["close"].Success)
                {
                    if (stack.Count > 0) stack.Pop();
                    continue;
                }
                var attrs = Attr.Matches(m.Groups["a"].Value).Cast<Match>()
                    .GroupBy(x => x.Groups["k"].Value.ToUpperInvariant())
                    .ToDictionary(g => g.Key, g => WebUtility.HtmlDecode(g.First().Groups["v"].Value));
                var title = WebUtility.HtmlDecode(Regex.Replace(m.Groups["t"].Value, "<[^>]+>", "")).Trim();
                var parent = stack.Count > 0 ? stack.Peek() : root;
                if (m.Value.StartsWith("<H3", StringComparison.OrdinalIgnoreCase))
                {
                    var f = FavNode.Folder(title);
                    parent.Children.Add(f);
                    pending = f;
                    if (attrs.TryGetValue("PERSONAL_TOOLBAR_FOLDER", out var tb) && tb.Equals("true", StringComparison.OrdinalIgnoreCase)) bar = f;
                }
                else if (attrs.TryGetValue("HREF", out var href) && !string.IsNullOrEmpty(href) &&
                         !href.StartsWith("place:", StringComparison.OrdinalIgnoreCase) && !href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
                {
                    parent.Children.Add(FavNode.Link(title, href));
                    if (attrs.TryGetValue("ICON", out var icon) && icon.StartsWith("data:image", StringComparison.OrdinalIgnoreCase))
                    {
                        int comma = icon.IndexOf(',');
                        try { if (comma > 0 && FaviconCache.Save(href, Convert.FromBase64String(icon.Substring(comma + 1)))) r.Icons++; } catch { }
                    }
                }
            }

            // Tudo o que está numa única pasta de nível superior é "desembrulhado" (formato do Firefox e do Edge).
            var top = root.Children;
            if (bar != null)
            {
                RemoveNode(root, bar);
                r.Bar = bar.Children;
            }
            r.Other = top.Count == 1 && top[0].IsFolder ? top[0].Children : top;
            return r;
        }

        static bool RemoveNode(FavNode folder, FavNode target)
        {
            if (folder.Children.Remove(target)) return true;
            foreach (var c in folder.Children) if (c.IsFolder && RemoveNode(c, target)) return true;
            return false;
        }
    }
}
