// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Pluma
{
    /// <summary>Um favorito ou uma pasta (pasta = Children != null).</summary>
    public class FavNode
    {
        public string Title { get; set; }
        public string Url { get; set; }
        public List<FavNode> Children { get; set; }

        [ScriptIgnore] public bool IsFolder => Children != null;

        // Versões já preparadas para a busca da barra de endereço (refeitas só se o endereço ou o título mudar):
        // antes, cada tecla digitada recalculava as de todos os favoritos. Campos internos: não vão para o arquivo.
        internal string KeySrc, KeyCache, TitleSrc, TitleNormCache;
        public static FavNode Folder(string title) => new FavNode { Title = title, Children = new List<FavNode>() };
        public static FavNode Link(string title, string url) => new FavNode { Title = title, Url = url };
    }

    public class FavData
    {
        public FavNode Bar { get; set; } = FavNode.Folder(L.T("Barra de favoritos"));
        public FavNode Other { get; set; } = FavNode.Folder(L.T("Outros favoritos"));
    }

    /// <summary>Favoritos salvos em %LOCALAPPDATA%\Pluma\favoritos.json.</summary>
    sealed class FavoritesStore
    {
        public FavData Data { get; private set; } = new FavData();
        public event Action Changed;
        HashSet<string> _urls = new HashSet<string>(StringComparer.Ordinal);

        public static readonly string File_ = Path.Combine(Paths.Root, "favoritos.json");

        public void Load()
        {
            try
            {
                if (File.Exists(File_))
                {
                    var d = Json.S.Deserialize<FavData>(File.ReadAllText(File_, Encoding.UTF8));
                    if (d != null)
                    {
                        d.Bar = Fix(d.Bar, L.T("Barra de favoritos"));
                        d.Other = Fix(d.Other, L.T("Outros favoritos"));
                        Data = d;
                    }
                }
            }
            catch (Exception ex) { Log.Write("Favoritos inválidos: " + ex.Message); }
            Reindex();
        }

        static FavNode Fix(FavNode n, string title)
        {
            if (n == null) n = FavNode.Folder(title);
            if (n.Children == null) n.Children = new List<FavNode>();
            n.Title = title;
            return n;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Paths.Root);
                var tmp = File_ + ".tmp";
                File.WriteAllText(tmp, Json.Of(Data), Encoding.UTF8);
                if (File.Exists(File_)) File.Delete(File_);
                File.Move(tmp, File_);
            }
            catch (Exception ex) { Log.Write("Salvar favoritos: " + ex.Message); }
        }

        /// <summary>Salva e avisa a interface.</summary>
        public void Commit()
        {
            Reindex();
            Save();
            Changed?.Invoke();
        }

        void Reindex()
        {
            _hosts = null;
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var n in AllLinks()) set.Add(Norm(n.Url));
            _urls = set;
        }

        public static string Norm(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            var u = url.Trim();
            if (u.EndsWith("/", StringComparison.Ordinal)) u = u.Substring(0, u.Length - 1);
            return u;
        }

        public bool Contains(string url) => !string.IsNullOrEmpty(url) && _urls.Contains(Norm(url));
        public bool IsEmpty => Data.Bar.Children.Count == 0 && Data.Other.Children.Count == 0;

        public IEnumerable<FavNode> AllLinks()
        {
            var stack = new Stack<FavNode>();
            stack.Push(Data.Other);
            stack.Push(Data.Bar);
            while (stack.Count > 0)
            {
                var f = stack.Pop();
                for (int i = f.Children.Count - 1; i >= 0; i--)
                {
                    var c = f.Children[i];
                    if (c.IsFolder) stack.Push(c);
                    else if (!string.IsNullOrEmpty(c.Url)) yield return c;
                }
            }
        }

        /// <summary>Todas as pastas, com o caminho para mostrar ao usuário.</summary>
        public List<KeyValuePair<string, FavNode>> AllFolders()
        {
            var list = new List<KeyValuePair<string, FavNode>>();
            void Walk(FavNode f, string path)
            {
                list.Add(new KeyValuePair<string, FavNode>(path, f));
                foreach (var c in f.Children) if (c.IsFolder) Walk(c, path + " › " + c.Title);
            }
            Walk(Data.Bar, Data.Bar.Title);
            Walk(Data.Other, Data.Other.Title);
            return list;
        }

        public FavNode FindByUrl(string url)
        {
            var n = Norm(url);
            return AllLinks().FirstOrDefault(x => Norm(x.Url) == n);
        }

        public FavNode ParentOf(FavNode node)
        {
            FavNode Walk(FavNode f)
            {
                foreach (var c in f.Children)
                {
                    if (c == node) return f;
                    if (c.IsFolder) { var r = Walk(c); if (r != null) return r; }
                }
                return null;
            }
            return Walk(Data.Bar) ?? Walk(Data.Other);
        }

        public void Remove(FavNode node)
        {
            ParentOf(node)?.Children.Remove(node);
        }

        public void Move(FavNode node, FavNode folder)
        {
            if (node == folder || IsInside(folder, node)) return;
            var parent = ParentOf(node);
            if (parent == folder) return;
            parent?.Children.Remove(node);
            folder.Children.Add(node);
        }

        /// <summary>
        /// Coloca o favorito na pasta, na posição indicada (contada antes de tirá-lo do lugar antigo).
        /// Usado ao arrastar na barra.
        /// </summary>
        public void Place(FavNode node, FavNode folder, int index)
        {
            if (node == null || folder == null || node == folder || IsInside(folder, node)) return;
            var parent = ParentOf(node);
            if (parent == folder)
            {
                int old = folder.Children.IndexOf(node);
                if (old < index) index--;
            }
            parent?.Children.Remove(node);
            index = Math.Max(0, Math.Min(folder.Children.Count, index));
            folder.Children.Insert(index, node);
        }

        /// <summary>A pasta "inner" está dentro de "outer"? (evita mover uma pasta para dentro dela mesma)</summary>
        static bool IsInside(FavNode inner, FavNode outer)
        {
            if (!outer.IsFolder) return false;
            foreach (var c in outer.Children)
                if (c == inner || (c.IsFolder && IsInside(inner, c))) return true;
            return false;
        }

        public void Shift(FavNode node, int dir)
        {
            var parent = ParentOf(node);
            if (parent == null) return;
            int i = parent.Children.IndexOf(node);
            int j = i + dir;
            if (j < 0 || j >= parent.Children.Count) return;
            parent.Children.RemoveAt(i);
            parent.Children.Insert(j, node);
        }

        /// <summary>
        /// Junta favoritos importados. Se a barra estiver vazia, os itens vão direto para ela;
        /// senão, ficam numa pasta (ex.: "Importado do Edge"), para não bagunçar o que já existe.
        /// </summary>
        public int Import(List<FavNode> bar, List<FavNode> other, string folderName)
        {
            int count = 0;
            int Count(IEnumerable<FavNode> ns) { int c = 0; foreach (var n in ns) c += n.IsFolder ? Count(n.Children) : 1; return c; }
            if (bar != null && bar.Count > 0)
            {
                count += Count(bar);
                if (Data.Bar.Children.Count == 0) Data.Bar.Children.AddRange(bar);
                else
                {
                    var f = FavNode.Folder(folderName);
                    f.Children.AddRange(bar);
                    Data.Bar.Children.Add(f);
                }
            }
            if (other != null && other.Count > 0)
            {
                count += Count(other);
                if (Data.Other.Children.Count == 0) Data.Other.Children.AddRange(other);
                else
                {
                    var f = FavNode.Folder(folderName);
                    f.Children.AddRange(other);
                    Data.Other.Children.Add(f);
                }
            }
            return count;
        }

        HashSet<string> _hosts;

        /// <summary>Sites que estão nos favoritos. Montado uma vez e refeito só quando os favoritos mudam.
        /// Não altere o conjunto devolvido.</summary>
        public HashSet<string> Hosts()
        {
            var cur = _hosts;
            if (cur != null) return cur;
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var n in AllLinks()) { var h = Url.SiteKey(Url.Host(n.Url)); if (h.Length > 0) set.Add(h); }
            return _hosts = set;
        }
    }

    /// <summary>Ícones dos sites guardados no disco (um PNG pequeno por site).</summary>
    static class FaviconCache
    {
        static readonly string Dir = Path.Combine(Paths.Root, "icones");
        static readonly Dictionary<string, Image> Mem = new Dictionary<string, Image>(StringComparer.Ordinal);
        static readonly object Gate = new object();

        static string FileFor(string host)
        {
            var safe = new StringBuilder();
            foreach (var c in host) safe.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '_');
            return Path.Combine(Dir, safe + ".png");
        }

        /// <summary>
        /// No disco o ícone tem 32 px; na memória fica no tamanho em que é desenhado (16 px na escala da tela: 24 px
        /// a 150%). Assim a barra, a lista de favoritos e as abas restauradas desenham 1:1, sem redimensionar a cada vez.
        /// </summary>
        static Bitmap ForDisplay(Bitmap b)
        {
            int size = Dpi.S(null, 16);
            if (b == null || (b.Width <= size && b.Height <= size)) return b;
            var small = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(b, new Rectangle(0, 0, size, size));
            }
            b.Dispose();
            return small;
        }

        /// <summary>Ícone do site (ou null). Só para uso na thread da interface.</summary>
        public static Image Get(string url)
        {
            var host = Url.SiteKey(Url.Host(url));
            if (host.Length == 0) return null;
            lock (Gate)
            {
                if (Mem.TryGetValue(host, out var img)) return img;
            }
            Image loaded = null;
            try
            {
                var f = FileFor(host);
                if (File.Exists(f))
                    using (var s = new MemoryStream(File.ReadAllBytes(f)))
                    using (var tmp = Image.FromStream(s))
                        loaded = ForDisplay(new Bitmap(tmp));
            }
            catch { }
            lock (Gate) Mem[host] = loaded;
            return loaded;
        }

        /// <summary>Só a memória, sem ir ao disco. false: ainda não lido (img null com true: lido, o site não tem ícone).</summary>
        public static bool TryPeek(string url, out Image img)
        {
            img = null;
            var host = Url.SiteKey(Url.Host(url));
            if (host.Length == 0) return true;
            lock (Gate) return Mem.TryGetValue(host, out img);
        }

        /// <summary>
        /// Lê do disco, numa thread de fundo, os ícones que ainda não estão na memória, e avisa ao terminar (na
        /// thread de fundo). Para quem desenha: o desenho não espera o disco, e o ícone entra logo depois.
        /// </summary>
        public static void LoadInBackground(IEnumerable<string> urls, Action done)
        {
            var list = urls.Distinct().ToList();
            var t = new System.Threading.Thread(() =>
            {
                foreach (var u in list) { try { Get(u); } catch { } }
                try { done?.Invoke(); } catch { }
            }) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "Akauan: ícones na tela" };
            t.Start();
        }

        /// <summary>
        /// Lê de antemão, em segundo plano e com prioridade baixa, os ícones dos favoritos que ainda não estão na
        /// memória. Assim a primeira abertura de uma pasta não lê dezenas de arquivos durante o desenho.
        /// </summary>
        public static void Preload(IEnumerable<string> urls)
        {
            var hosts = new List<string>();
            foreach (var u in urls)
            {
                var h = Url.SiteKey(Url.Host(u));
                if (h.Length > 0 && !hosts.Contains(h)) hosts.Add(h);
                if (hosts.Count >= 600) break;
            }
            var t = new System.Threading.Thread(() => PreloadHosts(hosts))
                { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "Akauan: ícones" };
            t.Start();
        }

        /// <summary>Como Preload, nesta mesma thread (para a fila de folga).</summary>
        public static void PreloadNow(IEnumerable<string> urls)
        {
            var hosts = new List<string>();
            foreach (var u in urls)
            {
                var h = Url.SiteKey(Url.Host(u));
                if (h.Length > 0 && !hosts.Contains(h)) hosts.Add(h);
                if (hosts.Count >= 600) break;
            }
            PreloadHosts(hosts);
        }

        static void PreloadHosts(List<string> hosts)
        {
                foreach (var host in hosts)
                {
                    lock (Gate) { if (Mem.ContainsKey(host)) continue; }
                    Image loaded = null;
                    try
                    {
                        var f = FileFor(host);
                        if (!File.Exists(f)) { lock (Gate) if (!Mem.ContainsKey(host)) Mem[host] = null; continue; } // sem ícone: anota, e o desenho não procura no disco
                        using (var s = new MemoryStream(File.ReadAllBytes(f)))
                        using (var tmp = Image.FromStream(s))
                            loaded = ForDisplay(new Bitmap(tmp));
                    }
                    catch { continue; }
                    lock (Gate) { if (!Mem.ContainsKey(host)) Mem[host] = loaded; else loaded.Dispose(); }
                    Idle.Pace();
                }
        }

        /// <summary>Guarda o ícone de um site (pode ser chamado de qualquer thread).</summary>
        public static bool Save(string url, Image img)
        {
            var host = Url.SiteKey(Url.Host(url));
            if (host.Length == 0 || img == null || img.Width < 8) return false;
            try
            {
                Directory.CreateDirectory(Dir);
                using (var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(img, 0, 0, 32, 32);
                    }
                    bmp.Save(FileFor(host), ImageFormat.Png);
                    // A memória fica já com o ícone novo, no tamanho de desenhar: quem desenha não vai ao disco ler o
                    // arquivo que acabou de ser escrito. (O anterior não é descartado aqui: alguém pode estar desenhando.)
                    var disp = ForDisplay(new Bitmap(bmp));
                    lock (Gate) Mem[host] = disp;
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Só PNG, ICO, JPEG e GIF, até 512 KB. Fica de fora o resto que o Windows sabe abrir (EMF/WMF,
        /// TIFF...), formatos historicamente usados para atacar o leitor de imagens do sistema.
        /// </summary>
        public static bool IsSafeImage(byte[] d)
        {
            if (d == null || d.Length < 8 || d.Length > 512 * 1024) return false;
            bool png = d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47;
            bool ico = d[0] == 0 && d[1] == 0 && d[2] == 1 && d[3] == 0;
            bool jpg = d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF;
            bool gif = d[0] == (byte)'G' && d[1] == (byte)'I' && d[2] == (byte)'F' && d[3] == (byte)'8';
            return png || ico || jpg || gif;
        }

        public static bool Save(string url, byte[] data)
        {
            if (data == null || data.Length < 20 || !IsSafeImage(data)) return false;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var img = Image.FromStream(ms))
                    return Save(url, img);
            }
            catch { return false; }
        }

        public static bool Has(string url)
        {
            var host = Url.SiteKey(Url.Host(url));
            return host.Length > 0 && File.Exists(FileFor(host));
        }
    }
}
