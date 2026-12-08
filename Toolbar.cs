// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Pluma
{
    /// <summary>
    /// Barra superior montável: cada item (voltar e avançar juntos, recarregar, barra de endereço, PDF, leitura,
    /// dividir, escudo, extensões) fica onde a pessoa arrastar. A barra de endereço não se arrasta (clicar nela é
    /// para digitar), mas os outros passam de um lado para o outro dela, e as margens nas pontas mudam a largura.
    /// O menu ⋯ fica sempre no canto direito, para nunca sumir.
    ///
    /// Com a barra de endereço na largura toda, ela ocupa todo o espaço livre e arrastar só muda a ordem. Encolhida,
    /// o espaço que sobra vira vãos entre os itens: cada item guarda o vão antes dele (como fração do espaço livre,
    /// para a arrumação acompanhar a janela quando ela muda de largura), e um botão solto fica exatamente ali.
    /// </summary>
    partial class MainForm
    {
        static readonly string[] DefaultOrder = { "nav", "recarregar", "endereco", "extensoes", "pdf", "leitura", "dividir", "downloads", "bloqueio" };
        /// <summary>Botões que podem ser ocultados (botão direito > Ocultar). O menu ⋯ e a barra de endereço, nunca.</summary>
        static readonly string[] Hideable = { "nav", "recarregar", "pdf", "leitura", "dividir", "downloads", "bloqueio" };

        static string ItemName(string key)
        {
            switch (key)
            {
                case "nav": return L.T("Voltar e avançar");
                case "recarregar": return L.T("Recarregar");
                case "pdf": return L.T("Salvar em PDF");
                case "leitura": return L.T("Modo leitura");
                case "dividir": return L.T("Tela dividida");
                case "downloads": return L.T("Downloads");
                case "bloqueio": return L.T("Bloqueio de anúncios");
            }
            return key;
        }

        bool IsHidden(string key) => _cfg.HiddenToolbarItems.Contains(key);
        List<string> _order;                                     // inclusive itens escondidos agora (extensões)
        readonly HashSet<Control> _hooked = new HashSet<Control>();
        string _dragKey;
        Control _dragCtl;
        Point _dragStart;
        int _dragGrab;
        bool _dragging;
        Row _dragRow;                                            // a barra como estava ao começar a arrastar
        int[] _dragLefts;
        List<string> _dragKeys;                                  // ordem durante o arraste (só os visíveis)
        int[] _dragNow;                                          // posições durante o arraste
        AddressGrip _gripL, _gripR;

        // ------------------------------------------------------------------ Itens

        Control[] Parts(string key)
        {
            switch (key)
            {
                case "nav": return new Control[] { _back, _forward };
                case "recarregar": return new Control[] { _reload };
                case "endereco": return new Control[] { _address };
                case "extensoes": return _extButton != null ? new Control[] { _extButton } : new Control[0];
                case "pdf": return new Control[] { _pdf };
                case "leitura": return new Control[] { _reader };
                case "dividir": return new Control[] { _splitBtn };
                case "downloads": return new Control[] { _downloadsBtn };
                case "bloqueio": return new Control[] { _shield };
            }
            return key.StartsWith("ext:", StringComparison.Ordinal) && _extButtons.TryGetValue(key.Substring(4), out var b)
                ? new Control[] { b } : new Control[0];
        }

        /// <summary>
        /// O item aparece na barra? Não usa a visibilidade do Windows: enquanto a janela está sendo montada ela diz
        /// "invisível" para tudo, e a barra sairia arrumada errado na abertura.
        /// </summary>
        bool ItemShown(string key)
        {
            if (key == "endereco") return true;
            if (IsHidden(key)) return false;
            if (key == "extensoes") return _extButton != null && Extensions.List.Any(r => r.Hidden); // só com extensões ocultas
            var p = Parts(key);
            return p.Length > 0 && p.All(c => c != null);
        }

        int ItemWidth(string key)
        {
            int bw = Dpi.S(this, 36), gap = Dpi.S(this, 2);
            return key == "nav" ? 2 * bw + gap : bw;
        }

        string KeyOf(Control c) => Order().FirstOrDefault(k => Parts(k).Contains(c));

        /// <summary>A ordem da barra. Ordens salvas por versões antigas (só os botões da direita) mantêm o começo como era.</summary>
        List<string> Order()
        {
            if (_order != null) return _order;
            var all = DefaultOrder.Concat(_extButtons.Keys.Select(id => "ext:" + id)).ToList();
            var keys = (_cfg.ToolbarOrder ?? "").Split(',').Select(k => k.Trim()).Where(all.Contains).Distinct().ToList();
            int at = 0;
            foreach (var k in new[] { "nav", "recarregar", "endereco", "extensoes" })
            {
                int i = keys.IndexOf(k);
                if (i < 0) keys.Insert(Math.Min(at++, keys.Count), k);
                else at = i + 1;
            }
            // Botão novo (de uma versão mais nova) numa barra já arrumada: entra ao lado de quem vem antes dele no
            // padrão (o anônimo, depois dos downloads), não lá no fim.
            foreach (var k in all)
            {
                if (keys.Contains(k)) continue;
                int d = Array.IndexOf(DefaultOrder, k), pos = -1;
                for (int j = d - 1; j >= 0 && pos < 0; j--) { int i = keys.IndexOf(DefaultOrder[j]); if (i >= 0) pos = i + 1; }
                if (d > 0 && pos >= 0) keys.Insert(pos, k); else keys.Add(k);
            }
            _order = keys;
            foreach (var k in keys)
                if (k != "endereco")
                    foreach (var c in Parts(k)) Hook(c);
            return _order;
        }

        void Hook(Control c)
        {
            if (c == null || !_hooked.Add(c)) return;
            c.MouseDown += ItemDown;
            c.MouseMove += ItemMove;
            c.MouseUp += ItemUp;
            c.Disposed += (s, e) => _hooked.Remove(c);
        }

        void SaveOrder()
        {
            // Guarda também a posição de extensões ocultas ou desinstaladas que já estavam na ordem salva.
            var now = Order();
            var old = (_cfg.ToolbarOrder ?? "").Split(',').Select(k => k.Trim()).Where(k => k.Length > 0 && !now.Contains(k));
            _cfg.ToolbarOrder = string.Join(",", now.Concat(old));
            ScheduleConfigSave();
        }

        /// <summary>Troca a ordem dos visíveis pela nova, sem mexer onde ficam os escondidos.</summary>
        void SetVisibleOrder(List<string> visible)
        {
            var o = Order();
            var q = new Queue<string>(visible);
            for (int i = 0; i < o.Count && q.Count > 0; i++)
                if (ItemShown(o[i])) o[i] = q.Dequeue();
        }

        void FullWidthAddress()
        {
            _cfg.AddressWidth = 0;
            _cfg.ToolbarGaps = "";
            LayoutToolbar();
            ScheduleConfigSave();
        }

        void ResetToolbar()
        {
            _cfg.ToolbarOrder = "";
            _cfg.HiddenToolbarItems.Clear();
            _order = null;
            FullWidthAddress();
        }

        void InitToolbarEditing()
        {
            _gripL = new AddressGrip();
            _gripR = new AddressGrip();
            foreach (var g in new[] { _gripL, _gripR })
            {
                g.MouseDown += GripDown;
                g.MouseMove += GripMove;
                g.MouseUp += GripUp;
                g.DoubleClick += (s, e) => FullWidthAddress();
                _toolbar.Controls.Add(g);
            }
            // Botão direito num espaço vazio da barra (ou numa margem): voltar ao jeito original.
            MouseEventHandler menu = (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var m = new ContextMenuStrip { ShowImageMargin = false, Renderer = _menuRenderer };
                var w = new ToolStripMenuItem(L.T("Barra de endereço com a largura toda")) { ForeColor = _theme.Text, Enabled = _cfg.AddressWidth > 0 };
                w.Click += (a, b) => FullWidthAddress();
                var r = new ToolStripMenuItem(L.T("Restaurar a barra como era originalmente")) { ForeColor = _theme.Text };
                r.Click += (a, b) => ResetToolbar();
                foreach (var k in Hideable.Where(IsHidden))
                {
                    var key = k;
                    var sh = new ToolStripMenuItem(L.T("Mostrar o botão ") + ItemName(key)) { ForeColor = _theme.Text };
                    sh.Click += (a, b) => ShowHiddenItem(key);
                    m.Items.Add(sh);
                }
                if (m.Items.Count > 0) m.Items.Add(new ToolStripSeparator());
                m.Items.Add(w);
                m.Items.Add(r);
                m.Closed += (a, b) => BeginInvoke((Action)m.Dispose);
                m.Show(Cursor.Position);
            };
            _toolbar.MouseUp += menu;
            _gripL.MouseUp += menu;
            _gripR.MouseUp += menu;
        }

        // ------------------------------------------------------------------ Ocultar botões

        /// <summary>Botão direito num botão da barra: as opções dele (se tiver) e "Ocultar este botão".</summary>
        void ShowItemMenu(string key, Control anchorCtl)
        {
            var m = new ContextMenuStrip { ShowImageMargin = false, Renderer = _menuRenderer };
            void Add(string text, Action a)
            {
                var it = new ToolStripMenuItem(text) { ForeColor = _theme.Text };
                it.Click += (s, e) => a();
                m.Items.Add(it);
            }
            if (key == "dividir" && InSplit)
            {
                Add(L.T("Trocar os lados"), SwapSides);
                Add(L.T("Desfazer a tela dividida"), Unsplit);
            }
            else if (key == "dividir" && _active != null && !IsPaired(_active))
                Add(L.T("Dividir a tela com uma aba nova"), () => _ = SplitNew());
            if (key == "pdf")
            {
                if (_active != null && _active.IsPdf) Add(L.T("Editar este PDF"), () => _ = EditPdfOfTab(_active));
                else if (_active != null && !_pdf.Inactive) Add(L.T("Salvar a página em PDF"), () => _ = SavePdf(_active));
                Add(L.T("Editar um PDF do computador…"), EditPdfFromDisk);
            }
            if (key == "downloads")
            {
                Add(L.T("Abrir a pasta de downloads"), OpenDownloadsFolder);
                Add(L.T("Ver os downloads recentes"), () => { try { _active?.View?.CoreWebView2?.OpenDefaultDownloadDialog(); } catch { } });
            }
            if (m.Items.Count > 0) m.Items.Add(new ToolStripSeparator());
            Add(key == "nav" ? L.T("Ocultar os botões voltar e avançar") : L.T("Ocultar este botão"), () => HideItem(key));
            m.Items.Add(new ToolStripMenuItem(L.T("Para mostrar de novo: menu (⋯) > Mostrar botões ocultos")) { Enabled = false });
            m.Closed += (s, e) => BeginInvoke((Action)m.Dispose);
            m.Show(anchorCtl, new Point(0, anchorCtl.Height + Dpi.S(this, 2)));
        }

        void HideItem(string key)
        {
            if (!_cfg.HiddenToolbarItems.Contains(key)) _cfg.HiddenToolbarItems.Add(key);
            LayoutToolbar();
            ScheduleConfigSave();
        }

        void ShowHiddenItem(string key)
        {
            _cfg.HiddenToolbarItems.Remove(key);
            LayoutToolbar();
            ScheduleConfigSave();
        }

        void ShowAllHiddenItems()
        {
            _cfg.HiddenToolbarItems.Clear();
            LayoutToolbar();
            ScheduleConfigSave();
        }

        /// <summary>Liga o botão direito dos botões da barra ao menu deles (uma vez por botão).</summary>
        void HookItemMenus()
        {
            foreach (var k in Hideable)
            {
                var key = k;
                foreach (var c in Parts(key))
                    if (c != null) c.MouseUp += (s, e) => { if (e.Button == MouseButtons.Right && !_dragging) ShowItemMenu(key, (Control)s); };
            }
        }

        // ------------------------------------------------------------------ Downloads

        /// <summary>A pasta onde o navegador salva os downloads (a do motor; senão a Downloads do Windows).</summary>
        string DownloadsFolder()
        {
            try
            {
                var p = _active?.View?.CoreWebView2?.Profile?.DefaultDownloadFolderPath;
                if (!string.IsNullOrEmpty(p) && System.IO.Directory.Exists(p)) return p;
            }
            catch { }
            return PdfSaver.Downloads();
        }

        void OpenDownloadsFolder()
        {
            var folder = DownloadsFolder();
            try { System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\""); }
            catch (Exception ex) { Log.Write("Abrir a pasta de downloads: " + ex.Message); }
        }

        // ------------------------------------------------------------------ Geometria

        /// <summary>Os itens visíveis numa fileira: larguras, distância mínima antes de cada um e os limites.</summary>
        sealed class Row
        {
            public List<string> Keys;
            public int[] W, Min;
            public int Start, End, EndMin, Addr, AddrMin;
            public bool Fill;
            public int Count => Keys.Count;
            public int Lo(int[] L, int i) => i == 0 ? Start : L[i - 1] + W[i - 1] + Min[i];
            public int Hi(int[] L, int i) => (i == Count - 1 ? End - EndMin : L[i + 1] - Min[i + 1]) - W[i];
            /// <summary>Espaço livre: o que sobra da fileira tirando os itens e as distâncias mínimas.</summary>
            public int Spare => Math.Max(0, End - EndMin - Start - W.Sum() - Min.Sum());
        }

        Row MakeRow(List<string> keys)
        {
            int gap = Dpi.S(this, 2), gw = Dpi.S(this, 10), pad = Dpi.S(this, 8), bw = Dpi.S(this, 36);
            var r = new Row { Keys = keys, W = new int[keys.Count], Min = new int[keys.Count] };
            r.Addr = keys.IndexOf("endereco");
            r.Start = pad;
            r.End = _toolbar.Width - pad - bw - gap; // o menu ⋯ fica depois
            for (int i = 0; i < keys.Count; i++)
            {
                r.W[i] = keys[i] == "endereco" ? 0 : ItemWidth(keys[i]);
                // Ao lado da barra de endereço fica a margem que muda a largura dela.
                r.Min[i] = i == 0 ? (keys[i] == "endereco" ? gw : 0) : (keys[i] == "endereco" || keys[i - 1] == "endereco" ? gw : gap);
            }
            r.EndMin = keys.Count > 0 && keys[keys.Count - 1] == "endereco" ? gw : 0;
            int room = Math.Max(0, r.End - r.EndMin - r.Start - r.W.Sum() - r.Min.Sum()); // tudo que o endereço poderia ter
            r.AddrMin = Math.Min(room, Dpi.S(this, 180));
            r.Fill = _cfg.AddressWidth <= 0;
            r.W[r.Addr] = r.Fill ? Math.Max(Dpi.S(this, 50), room) : Math.Max(r.AddrMin, Math.Min(room, Dpi.S(this, _cfg.AddressWidth)));
            return r;
        }

        /// <summary>Vãos guardados (fração do espaço livre antes de cada item). Versões anteriores guardavam só o lado da barra.</summary>
        Dictionary<string, double> Gaps(Row r)
        {
            var d = new Dictionary<string, double>();
            foreach (var part in (_cfg.ToolbarGaps ?? "").Split(';'))
            {
                int eq = part.LastIndexOf('=');
                if (eq > 0 && double.TryParse(part.Substring(eq + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f > 0)
                    d[part.Substring(0, eq)] = Math.Min(1, f);
            }
            if (d.Count == 0 && !r.Fill)
            {
                double off = _cfg.AddressOffset >= 0 && _cfg.AddressOffset <= 1 ? _cfg.AddressOffset : 0.5;
                d["endereco"] = off;
                d[r.Addr + 1 < r.Count ? r.Keys[r.Addr + 1] : "$fim"] = 1 - off;
            }
            return d;
        }

        /// <summary>Onde cada item fica, a partir da ordem, das larguras e dos vãos guardados.</summary>
        int[] Lefts(Row r)
        {
            var L = new int[r.Count];
            var gaps = r.Fill ? new Dictionary<string, double>() : Gaps(r);
            double sum = r.Keys.Sum(k => gaps.TryGetValue(k, out var f) ? f : 0);
            double scale = sum > 1 ? 1 / sum : 1; // itens que sumiram (extensão oculta) não deixam a conta passar de 100%
            int spare = r.Spare, x = r.Start;
            for (int i = 0; i < r.Count; i++)
            {
                x += r.Min[i] + (int)Math.Round((gaps.TryGetValue(r.Keys[i], out var f) ? f : 0) * scale * spare);
                L[i] = x;
                x += r.W[i];
            }
            return L;
        }

        /// <summary>Guarda as posições como vãos (frações do espaço livre) e a largura da barra de endereço.</summary>
        void StoreLayout(Row r, int[] L)
        {
            int spare = r.Spare;
            var parts = new List<string>();
            for (int i = 0; i < r.Count; i++)
            {
                int g = L[i] - r.Lo(L, i);
                if (g > 0 && spare > 0) parts.Add(r.Keys[i] + "=" + (g / (double)spare).ToString("0.####", CultureInfo.InvariantCulture));
            }
            _cfg.ToolbarGaps = string.Join(";", parts);
        }

        /// <summary>
        /// Acerta as posições depois de uma mudança: os itens marcados em <paramref name="fix"/> (o arrastado e a barra de
        /// endereço) não saem do lugar e os outros são empurrados só o necessário. Se nem assim couber, empurra tudo.
        /// </summary>
        static void Resolve(Row r, int[] L, bool[] fix)
        {
            int n = r.Count;
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < n; i++) if (!fix[i]) L[i] = Math.Max(L[i], r.Lo(L, i));
                for (int i = n - 1; i >= 0; i--) if (!fix[i]) L[i] = Math.Min(L[i], r.Hi(L, i));
            }
            for (int i = 0; i < n; i++) if (!fix[i]) L[i] = Math.Max(L[i], r.Lo(L, i));
            bool bad = false;
            for (int i = 0; i < n; i++) if (L[i] < r.Lo(L, i) || L[i] > r.Hi(L, i)) bad = true;
            if (!bad) return;
            for (int i = 0; i < n; i++) L[i] = Math.Max(L[i], r.Lo(L, i));
            for (int i = n - 1; i >= 0; i--) L[i] = Math.Min(L[i], r.Hi(L, i));
            for (int i = 0; i < n; i++) L[i] = Math.Max(L[i], r.Lo(L, i));
        }

        // ------------------------------------------------------------------ Desenhar

        bool _layingOut;

        void LayoutToolbar()
        {
            // Botão que aparece, some ou muda de lugar pede um novo arranjo da barra (o evento Layout), que chamava
            // isto de novo no meio do arranjo anterior. Agora o arranjo é um só por vez, com a barra em suspenso.
            if (_layingOut) return;
            _layingOut = true;
            _toolbar.SuspendLayout();
            try { LayoutToolbarCore(); }
            finally
            {
                _toolbar.ResumeLayout(false);
                _layingOut = false;
            }
        }

        void LayoutToolbarCore()
        {
            int bw = Dpi.S(this, 36), bh = Dpi.S(this, 32), gap = Dpi.S(this, 2), pad = Dpi.S(this, 8);
            int y = (_toolbar.Height - bh) / 2;
            _menuButton.SetBounds(_toolbar.Width - pad - bw, y, bw, bh);
            // Ocultos pelo botão direito somem de verdade (e voltam ao aparecer de novo).
            foreach (var k in Hideable)
                foreach (var c in Parts(k))
                    if (c != null && c.Visible == IsHidden(k)) c.Visible = !IsHidden(k);
            if (_dragging && _dragKeys != null && _pendingRow != null) { Apply(_pendingRow, _dragKeys, _dragNow); return; }
            var row = MakeRow(Order().Where(ItemShown).ToList());
            Apply(row, row.Keys, Lefts(row));
        }

        void Apply(Row r, List<string> keys, int[] L)
        {
            int bw = Dpi.S(this, 36), bh = Dpi.S(this, 32), gap = Dpi.S(this, 2), pad = Dpi.S(this, 8);
            int gw = Dpi.S(this, 10), ah = Dpi.S(this, 34), h = _toolbar.Height, y = (h - bh) / 2;
            for (int i = 0; i < keys.Count; i++)
            {
                var k = keys[i];
                if (_dragging && k == _dragKey) continue; // o que está sendo arrastado segue o mouse
                if (k == "endereco")
                {
                    _address.SetBounds(L[i], (h - ah) / 2, r.W[i], ah);
                    _gripL?.SetBounds(L[i] - gw, (h - ah) / 2, gw, ah);
                    _gripR?.SetBounds(L[i] + r.W[i], (h - ah) / 2, gw, ah);
                }
                else if (k == "nav")
                {
                    // Voltar encostado no começo da barra: a área de clique vai até a borda esquerda e ocupa a altura
                    // toda (o desenho fica no lugar). Com a janela maximizada, mouse no canto esquerdo + clique = Voltar.
                    if (i == 0 && L[i] == pad && !_dragging)
                    {
                        _back.SetBounds(0, 0, pad + bw + gap / 2, h);
                        _back.Visual = new Rectangle(pad, y, bw, bh);
                    }
                    else
                    {
                        _back.SetBounds(L[i], y, bw, bh);
                        _back.Visual = null;
                    }
                    _forward.SetBounds(L[i] + bw + gap, y, bw, bh);
                }
                else foreach (var c in Parts(k)) c.SetBounds(L[i], y, bw, bh);
            }
        }

        int ItemLeft(string key) => key == "nav" ? (_back.Visual?.X ?? _back.Left) : Parts(key).FirstOrDefault()?.Left ?? 0;

        // ------------------------------------------------------------------ Arrastar itens

        void ItemDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            _dragCtl = (Control)sender;
            _dragKey = KeyOf(_dragCtl);
            _dragStart = Cursor.Position;
            _dragging = false;
        }

        void ItemMove(object sender, MouseEventArgs e)
        {
            if (_dragCtl != sender || _dragKey == null || (MouseButtons & MouseButtons.Left) == 0) return;
            var p = _toolbar.PointToClient(Cursor.Position);
            int bw = Dpi.S(this, 36), bh = Dpi.S(this, 32), gap = Dpi.S(this, 2);
            if (!_dragging)
            {
                if (Math.Abs(Cursor.Position.X - _dragStart.X) < SystemInformation.DragSize.Width) return;
                // Fotografia da barra agora: durante o arraste, os outros voltam sempre para estas posições
                // (só saem dela se o arrastado encostar neles).
                _dragRow = MakeRow(Order().Where(ItemShown).ToList());
                _dragLefts = Lefts(_dragRow);
                _dragGrab = p.X - _dragLefts[_dragRow.Keys.IndexOf(_dragKey)];
                _dragging = true;
                foreach (var c in Parts(_dragKey))
                {
                    if (c is IconButton ib) ib.SwallowClick = true; // soltar depois de arrastar não é um clique
                    c.BringToFront();
                    c.Cursor = Cursors.SizeWE;
                    _tip.Hide(c);
                }
                if (_dragKey == "nav") { _back.Visual = null; _back.SetBounds(ItemLeft("nav"), (_toolbar.Height - bh) / 2, bw, bh); }
            }

            int width = ItemWidth(_dragKey);
            int x = Math.Max(_dragRow.Start, Math.Min(_dragRow.End - width, p.X - _dragGrab));
            DragPreview(_dragKey, x, out var keys, out var L, out var row);
            _dragKeys = keys;
            _dragNow = L;
            _pendingRow = row;
            Apply(row, keys, L);
            var parts = Parts(_dragKey);
            parts[0].Left = L[keys.IndexOf(_dragKey)];
            if (parts.Length > 1) parts[1].Left = parts[0].Left + bw + gap;
        }

        /// <summary>
        /// Como a barra fica com o item <paramref name="key"/> em <paramref name="x"/> (a partir da fotografia do começo
        /// do arraste): a ordem nova, as posições e a fileira.
        /// </summary>
        void DragPreview(string key, int x, out List<string> keys, out int[] L, out Row row)
        {
            var r0 = _dragRow;
            int width = ItemWidth(key);
            int center = x + width / 2;
            // Ordem nova: o arrastado entra entre os outros pelo centro (a barra de endereço só é cruzada passando
            // do meio dela). Os outros mantêm a ordem e as posições da fotografia.
            var others = r0.Keys.Where(k => k != key).ToList();
            var otherL = others.Select(k => _dragLefts[r0.Keys.IndexOf(k)]).ToList();
            int at = 0;
            while (at < others.Count && center > otherL[at] + r0.W[r0.Keys.IndexOf(others[at])] / 2) at++;
            keys = new List<string>(others);
            keys.Insert(at, key);
            row = MakeRow(keys);
            L = new int[keys.Count];
            var fix = new bool[keys.Count];
            for (int i = 0, j = 0; i < keys.Count; i++)
            {
                if (keys[i] == key) { L[i] = x; fix[i] = true; continue; }
                L[i] = otherL[j++];
                fix[i] = keys[i] == "endereco";
            }
            if (row.Fill)
            {
                // Barra de endereço na largura toda: não há espaço livre, só a ordem muda (os outros deslizam).
                L = Lefts(row);
                L[keys.IndexOf(key)] = x;
                return;
            }
            // A barra de endereço é uma parede: o botão para encostado nela, do lado em que está.
            int a = row.Addr, d = keys.IndexOf(key);
            if (d < a) L[d] = Math.Min(L[d], L[a] - row.Min[a] - width);
            else L[d] = Math.Max(L[d], L[a] + row.W[a] + row.Min[d]);
            Resolve(row, L, fix);
        }

        Row _pendingRow; // a fileira com a ordem nova, durante o arraste

        void ItemUp(object sender, MouseEventArgs e)
        {
            if (_dragCtl != sender) return;
            bool moved = _dragging;
            if (_dragKey != null) foreach (var c in Parts(_dragKey)) c.Cursor = Cursors.Default;
            var keys = _dragKeys;
            var L = _dragNow;
            var row = _pendingRow;
            _dragging = false;
            _dragCtl = null;
            _dragKey = null;
            _dragKeys = null;
            _dragNow = null;
            _pendingRow = null;
            if (!moved || keys == null) { LayoutToolbar(); return; }
            SetVisibleOrder(keys);
            if (!row.Fill) StoreLayout(row, L); // fica exatamente onde foi solto
            LayoutToolbar();
            SaveOrder();
        }

        // ------------------------------------------------------------------ Largura da barra de endereço

        bool _gripDrag;
        Row _gripRow;
        int[] _gripLefts;

        void GripDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            _gripRow = MakeRow(Order().Where(ItemShown).ToList());
            _gripLefts = Lefts(_gripRow);
            _gripDrag = true;
        }

        void GripMove(object sender, MouseEventArgs e)
        {
            if (!_gripDrag || _gripRow == null) return;
            var r = _gripRow;
            var L0 = _gripLefts;
            int a = r.Addr, mx = _toolbar.PointToClient(Cursor.Position).X;
            int l = L0[a], rt = L0[a] + r.W[a];
            // A barra para ao encostar no vizinho; os outros itens não saem do lugar.
            if (sender == _gripL) l = Math.Max(r.Lo(L0, a), Math.Min(rt - r.AddrMin, mx));
            else rt = Math.Min(a == r.Count - 1 ? r.End - r.EndMin : L0[a + 1] - r.Min[a + 1], Math.Max(l + r.AddrMin, mx));
            int w = rt - l;
            int room = r.W[a] + r.Spare; // a largura que a barra teria ocupando todo o espaço livre
            if (w >= room - Dpi.S(this, 6))
            {
                _cfg.AddressWidth = 0;
                _cfg.ToolbarGaps = "";
            }
            else
            {
                _cfg.AddressWidth = Math.Max(1, (int)Math.Round(w / Dpi.F(this, 1f)));
                var row = MakeRow(r.Keys); // espaço livre com a largura nova
                var L = (int[])L0.Clone();
                L[a] = l;
                StoreLayout(row, L);
            }
            LayoutToolbar();
            _toolbar.Update();
        }

        void GripUp(object sender, MouseEventArgs e)
        {
            if (!_gripDrag) return;
            _gripDrag = false;
            _gripRow = null;
            _gripLefts = null;
            ScheduleConfigSave();
        }
    }

    /// <summary>
    /// Margem de cada ponta da barra de endereço: invisível. O cursor vira ↔ ao passar por ela, e arrastar muda a
    /// largura da barra.
    /// </summary>
    sealed class AddressGrip : Control
    {
        public AddressGrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.SizeWE;
        }

        protected override void OnPaint(PaintEventArgs e) { } // nada para ver: só o cursor muda
    }
}
