// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace Pluma
{
    /// <summary>
    /// Barra de favoritos horizontal, logo abaixo da barra de endereço. Desenhada à mão, sem
    /// processo do motor: parada, não gasta CPU.
    /// </summary>
    sealed class FavoritesBar : Control
    {
        public Theme Theme;
        public FavoritesStore Store;

        // Ações tratadas pela janela principal.
        public Action<string, bool> Open;           // (endereço, nova aba em segundo plano)
        public Action<FavNode> Edit;
        public Action AddCurrent;
        public Action NewFolder;
        public Action HideBar;
        public Action<string> Hovered;              // mouse parado sobre um favorito (para adiantar a conexão)

        readonly List<(FavNode node, Rectangle rect)> _laid = new List<(FavNode, Rectangle)>();
        FavNode _otherNode; // o "Outros favoritos" desenhado no fim da barra
        List<FavNode> _overflow = new List<FavNode>();
        Rectangle _overflowRect, _otherRect;
        int _hover = -1;
        bool _hoverOverflow, _hoverOther;
        readonly ToolTip _tip = new ToolTip { InitialDelay = 600 };
        string _tipText;

        // Arrastar para reorganizar, como no Edge: linha azul mostra onde o favorito vai ficar;
        // soltar no meio de uma pasta (ou em "Outros favoritos") coloca dentro dela.
        FavNode _press;
        Point _pressAt;
        int _grab;                 // distância do mouse até a borda esquerda do item agarrado
        bool _dragging;
        Point _dragPos;
        Bitmap _ghost;
        int _dropIndex = -1;       // posição de inserção na barra (-1 = nenhuma)
        FavNode _dropFolder;       // pasta que recebe o favorito (null = nenhuma)
        public bool IsDragging => _dragging;

        public FavoritesBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
        }

        /// <summary>"normal", "media", "estreita" ou "icone" (Configurações > Geral).</summary>
        public string WidthMode = "normal";
        bool IconsOnly => WidthMode == "icone";
        int ItemMaxWidth => Dpi.S(this, WidthMode == "media" ? 140 : WidthMode == "estreita" ? 100 : 190);
        int Gap => Dpi.S(this, 2);

        // O botão mais à direita da barra ("›" dos favoritos ocultos ou "Outros favoritos") responde até a
        // borda direita da janela e na altura toda da barra: mouse no canto direito + clique = abre a lista.
        bool InOverflow(Point p) => !_overflowRect.IsEmpty &&
            (_overflowRect.Contains(p) || (_otherRect.IsEmpty && p.X >= _overflowRect.X && p.X < Width && p.Y >= 0 && p.Y < Height));
        bool InOther(Point p) => !_otherRect.IsEmpty &&
            (_otherRect.Contains(p) || (p.X >= _otherRect.X && p.X < Width && p.Y >= 0 && p.Y < Height));

        protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }

        public void Relayout()
        {
            if (_dragging) EndDrag(false); // a barra mudou por fora no meio do arraste
            if (!_keepList) CloseList();
            _laid.Clear();
            _overflow = new List<FavNode>();
            if (Store == null || Theme == null) { Invalidate(); return; }
            int h = Height - Dpi.S(this, 6);
            int y = (Height - h) / 2;
            int chevron = Dpi.S(this, 28);
            bool hasOther = Store.Data.Other.Children.Count > 0;
            int otherW = 0;
            var font = Fonts.Get("Segoe UI", 9f);
            {
                if (hasOther) otherW = Measure(L.T("Outros favoritos"), font) + Dpi.S(this, 16 + 6 + 16);
                int right = Width - Dpi.S(this, 8) - (hasOther ? otherW + Gap : 0);
                int x = Dpi.S(this, 8);
                var items = Store.Data.Bar.Children;
                for (int i = 0; i < items.Count; i++)
                {
                    var n = items[i];
                    int w = WidthOf(n, font);
                    int limit = i == items.Count - 1 ? right : right - chevron - Gap;
                    if (x + w > limit) { _overflow = items.Skip(i).ToList(); break; }
                    _laid.Add((n, new Rectangle(x, y, w, h)));
                    x += w + Gap;
                }
                _overflowRect = _overflow.Count > 0 ? new Rectangle(right - chevron, y, chevron, h) : Rectangle.Empty;
                _otherRect = hasOther ? new Rectangle(Width - Dpi.S(this, 8) - otherW, y, otherW, h) : Rectangle.Empty;
            }
            Invalidate();
        }

        static int Measure(string s, Font f) =>
            TextRenderer.MeasureText(s ?? "", f, new Size(int.MaxValue, 100), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;

        int WidthOf(FavNode n, Font f)
        {
            int icon = Dpi.S(this, 16);
            int pad = Dpi.S(this, 8);
            if (string.IsNullOrEmpty(n.Title) || IconsOnly) return pad + icon + pad; // só ícone (o nome aparece ao passar o mouse)
            return Math.Min(ItemMaxWidth, pad + icon + Dpi.S(this, 6) + Measure(n.Title, f) + pad);
        }

        readonly List<string> _iconsMissing = new List<string>();
        bool _iconsLoading;

        /// <summary>Ícones que o desenho pulou: lidos em segundo plano, e a barra se redesenha quando chegam.</summary>
        void LoadMissingIcons()
        {
            if (_iconsMissing.Count == 0 || _iconsLoading) return;
            _iconsLoading = true;
            var urls = _iconsMissing.ToList();
            _iconsMissing.Clear();
            FaviconCache.LoadInBackground(urls, () =>
            {
                try { BeginInvoke((Action)(() => { _iconsLoading = false; Invalidate(); })); } catch { _iconsLoading = false; }
            });
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            try { PaintBar(e); }
            finally { LoadMissingIcons(); }
        }

        void PaintBar(PaintEventArgs e)
        {
            if (Theme == null) return;
            var g = e.Graphics;
            g.Clear(Theme.Toolbar);
            if (Store == null) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var font = Fonts.Get("Segoe UI", 9f);
            var icons = Fonts.Get(Theme.IconFont, 10f);
            {
                var clip = e.ClipRectangle;
                for (int i = 0; i < _laid.Count; i++)
                {
                    var (n, r) = _laid[i];
                    if (!clip.IntersectsWith(r)) continue; // fora da área a redesenhar (passar o mouse redesenha só 2 itens)
                    if (_dragging && n == _press) { DrawSlot(g, r); continue; }
                    if (_dragging && n == _dropFolder) { FillDrop(g, r); DrawItem(g, n, r, false, font, icons); continue; }
                    DrawItem(g, n, r, !_dragging && i == _hover, font, icons);
                }
                if (!_overflowRect.IsEmpty && clip.IntersectsWith(_overflowRect))
                {
                    if (_hoverOverflow && !_dragging) FillHover(g, _overflowRect);
                    TextRenderer.DrawText(g, "", icons, _overflowRect, Theme.Text,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                if (!_otherRect.IsEmpty && clip.IntersectsWith(_otherRect))
                {
                    if (_dragging && _dropFolder == Store.Data.Other) FillDrop(g, _otherRect);
                    else if (_hoverOther && !_dragging) FillHover(g, _otherRect);
                    // Um só, reaproveitado (antes: um novo a cada desenho).
                    var folder = _otherNode ?? (_otherNode = new FavNode { Title = L.T("Outros favoritos") });
                    folder.Children = Store.Data.Other.Children;
                    DrawItem(g, folder, _otherRect, false, font, icons);
                }
            }
            if (_dragging)
            {
                int x = DropLineX();
                if (x >= 0)
                    using (var p = new Pen(Theme.Accent, Dpi.F(this, 2f)))
                        g.DrawLine(p, x, Dpi.S(this, 5), x, Height - Dpi.S(this, 5));
                if (_ghost != null)
                {
                    var cm = new ColorMatrix { Matrix33 = 0.85f };
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(cm);
                        int gy = (Height - _ghost.Height) / 2;
                        g.DrawImage(_ghost, new Rectangle(_dragPos.X - _grab, gy, _ghost.Width, _ghost.Height),
                            0, 0, _ghost.Width, _ghost.Height, GraphicsUnit.Pixel, ia);
                    }
                }
            }
            if (Store.Data.Bar.Children.Count == 0 && Store.Data.Other.Children.Count == 0)
            {
                TextRenderer.DrawText(g, L.T("Para salvar um site aqui, clique na estrela da barra de endereço ou tecle Ctrl+D. ") +
                                             L.T("Para trazer os favoritos de outro navegador: menu ⋯ > Importar dados."),
                        font, new Rectangle(Dpi.S(this, 12), 0, Width - Dpi.S(this, 24), Height), Theme.SubText,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }

        void FillHover(Graphics g, Rectangle r)
        {
            using (var b = new SolidBrush(Theme.Hover))
            using (var p = IconButton.Rounded(r, Dpi.F(this, 6)))
                g.FillPath(b, p);
        }

        // Lugar vazio deixado pelo item que está sendo arrastado.
        void DrawSlot(Graphics g, Rectangle r)
        {
            using (var p = new Pen(Theme.Border) { DashStyle = DashStyle.Dot })
            using (var path = IconButton.Rounded(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), Dpi.F(this, 6)))
                g.DrawPath(p, path);
        }

        void FillDrop(Graphics g, Rectangle r)
        {
            using (var b = new SolidBrush(Color.FromArgb(Theme.Dark ? 0x55 : 0x40, Theme.Accent)))
            using (var p = IconButton.Rounded(r, Dpi.F(this, 6)))
                g.FillPath(b, p);
        }

        // Posição x da linha de inserção (ou -1).
        int DropLineX()
        {
            if (_dropIndex < 0 || _dropFolder != null) return -1;
            if (_dropIndex < _laid.Count) return _laid[_dropIndex].rect.X - Gap / 2 - 1;
            if (_laid.Count > 0 && _dropIndex == _laid.Count && _overflow.Count == 0) return _laid[_laid.Count - 1].rect.Right + Gap / 2;
            if (!_overflowRect.IsEmpty) return _overflowRect.X - Gap / 2 - 1; // fim da barra, depois dos que não couberam
            return _laid.Count > 0 ? _laid[_laid.Count - 1].rect.Right + Gap / 2 : Dpi.S(this, 8);
        }

        void DrawItem(Graphics g, FavNode n, Rectangle r, bool hover, Font font, Font icons)
        {
            if (hover) FillHover(g, r);
            int pad = Dpi.S(this, 8), icon = Dpi.S(this, 16);
            var ir = new Rectangle(r.X + pad, r.Y + (r.Height - icon) / 2, icon, icon);
            if (n.IsFolder)
                TextRenderer.DrawText(g, "", icons, ir, Theme.Dark ? Color.FromArgb(0xe8, 0xc4, 0x6a) : Color.FromArgb(0xc9, 0x9a, 0x2e),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            else
            {
                // Ícone ainda no disco: o desenho não espera (antes, a abertura lia e decodificava cada um aqui, na
                // frente da janela aparecer). Ele é lido em segundo plano e a barra se redesenha.
                if (!FaviconCache.TryPeek(n.Url, out var img)) _iconsMissing.Add(n.Url);
                else if (img != null) g.DrawImage(img, ir);
                else
                    TextRenderer.DrawText(g, "", icons, ir, Theme.SubText, // globo
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            if (!string.IsNullOrEmpty(n.Title) && !IconsOnly)
            {
                int x = ir.Right + Dpi.S(this, 6);
                TextRenderer.DrawText(g, n.Title, font, new Rectangle(x, r.Y, r.Right - x - pad + Dpi.S(this, 2), r.Height), Theme.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
        }

        int Hit(Point p)
        {
            for (int i = 0; i < _laid.Count; i++) if (_laid[i].rect.Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int h = Hit(e.Location);
                _press = h >= 0 ? _laid[h].node : null;
                _pressAt = e.Location;
                if (h >= 0) _grab = e.X - _laid[h].rect.X;
            }
            base.OnMouseDown(e);
        }

        void BeginDrag()
        {
            _dragging = true;
            Capture = true;
            CloseList();
            _tip.Hide(this);
            _tipText = null;
            _tip.SetToolTip(this, null);
            var slot = _laid.FirstOrDefault(x => x.node == _press);
            _ghost?.Dispose();
            _ghost = new Bitmap(Math.Max(1, slot.rect.Width), Math.Max(1, slot.rect.Height));
            var font = Fonts.Get("Segoe UI", 9f);
            var icons = Fonts.Get(Theme.IconFont, 10f);
            using (var g = Graphics.FromImage(_ghost))
            {
                g.Clear(Theme.Toolbar);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                DrawItem(g, _press, new Rectangle(0, 0, _ghost.Width, _ghost.Height), true, font, icons);
            }
        }

        /// <summary>Calcula onde o favorito cairia se fosse solto em p.</summary>
        void UpdateDrop(Point p)
        {
            _dragPos = p;
            _dropIndex = -1;
            _dropFolder = null;
            var bar = Store.Data.Bar.Children;
            // Longe da barra: soltar ali não faz nada (como no Edge).
            if (p.Y < -Height || p.Y > Height * 2 || p.X < 0 || p.X > Width) { Invalidate(); return; }
            if (!_otherRect.IsEmpty && _otherRect.Contains(new Point(p.X, _otherRect.Y + 1)))
            {
                if (Store.ParentOf(_press) != Store.Data.Other) _dropFolder = Store.Data.Other;
                Invalidate(); return;
            }
            if (!_overflowRect.IsEmpty && p.X >= _overflowRect.X) { _dropIndex = bar.Count; Finish(); return; }
            for (int i = 0; i < _laid.Count; i++)
            {
                var (n, r) = _laid[i];
                if (p.X >= r.Right + Gap) continue;
                // Meio de uma pasta: vai para dentro dela.
                if (n.IsFolder && n != _press && p.X > r.X + r.Width / 4 && p.X < r.Right - r.Width / 4)
                {
                    _dropFolder = n;
                    Invalidate(); return;
                }
                _dropIndex = p.X < r.X + r.Width / 2 ? i : i + 1;
                Finish(); return;
            }
            _dropIndex = _overflow.Count > 0 ? bar.Count : _laid.Count;
            Finish();

            void Finish()
            {
                // Soltar no mesmo lugar não muda nada: não mostra a linha.
                int cur = bar.IndexOf(_press);
                if (cur >= 0 && (_dropIndex == cur || _dropIndex == cur + 1)) _dropIndex = -1;
                Invalidate();
            }
        }

        // ------------------------------------------------------------------ Arrastar entre a barra e a lista do "›"

        readonly Timer _overflowHover = new Timer { Interval = 450 };

        /// <summary>Janela anônima fechando: a barra libera a dica, o temporizador e a imagem do arraste.</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _tip.Dispose(); } catch { }
                try { _overflowHover.Stop(); _overflowHover.Dispose(); } catch { }
                _ghost?.Dispose();
                _ghost = null;
            }
            base.Dispose(disposing);
        }
        bool _overList, _listForDrag, _hoverTimerHooked;

        /// <summary>Arraste da barra: dentro da lista aberta, quem mostra onde cai é ela; parado no "›", a lista abre.</summary>
        void DragTo(Point p)
        {
            var list = _openList;
            _overList = list != null && !list.IsDisposed && list.ExternalDragOver(_press, PointToScreen(p));
            if (_overList)
            {
                _dragPos = p;
                _dropIndex = -1;
                _dropFolder = null;
                _overflowHover.Stop();
                Invalidate();
                return;
            }
            UpdateDrop(p);
            if (InOverflow(p) && (list == null || list.IsDisposed))
            {
                if (!_hoverTimerHooked)
                {
                    _hoverTimerHooked = true;
                    _overflowHover.Tick += (s, e) =>
                    {
                        _overflowHover.Stop();
                        if (!_dragging || _ext != null || !InOverflow(_dragPos)) return;
                        ShowFolder(() => _overflow, _overflowRect, false, false); // sem roubar o foco: o arraste continua
                        _listForDrag = true;
                    };
                }
                if (!_overflowHover.Enabled) _overflowHover.Start();
            }
            else _overflowHover.Stop();
        }

        FavNode _ext; // favorito que vem sendo arrastado de uma lista para a barra

        /// <summary>Uma lista está arrastando um favorito: se o mouse está sobre a barra, mostra onde ele cairia.</summary>
        internal bool ExternalDragOver(FavNode node, Point screen)
        {
            var p = PointToClient(screen);
            bool near = Visible && p.X >= 0 && p.X < Width && p.Y >= -Height / 2 && p.Y < Height + Height / 2;
            if (!near) { ExternalDragEnd(false); return false; }
            _ext = node;
            _press = node;
            _dragging = true;
            UpdateDrop(p);
            return true;
        }

        /// <summary>A lista soltou (ou desistiu): coloca o favorito na barra, no lugar mostrado.</summary>
        internal void ExternalDragEnd(bool apply)
        {
            if (_ext == null) return;
            var node = _ext;
            int index = _dropIndex;
            var folder = _dropFolder;
            _ext = null;
            _press = null;
            _dragging = false;
            _dropIndex = -1;
            _dropFolder = null;
            if (apply && (folder != null || index >= 0))
            {
                if (folder != null) Store.Place(node, folder, folder.Children.Count);
                else Store.Place(node, Store.Data.Bar, index);
                // Depois que a lista terminar de tratar o clique (salvar fecha a lista).
                BeginInvoke((Action)(() => Store.Commit()));
            }
            else Invalidate();
        }

        void EndDrag(bool apply)
        {
            _overflowHover.Stop();
            _overList = false;
            if (_listForDrag) { _listForDrag = false; if (!apply) CloseList(); } // lista aberta só para o arraste
            if (!_dragging) { _press = null; return; }
            var node = _press;
            int index = _dropIndex;
            var folder = _dropFolder;
            _dragging = false;
            _press = null;
            _dropIndex = -1;
            _dropFolder = null;
            _ghost?.Dispose();
            _ghost = null;
            if (Capture) Capture = false;
            if (apply && node != null && (folder != null || index >= 0))
            {
                if (folder != null) Store.Place(node, folder, folder.Children.Count);
                else Store.Place(node, Store.Data.Bar, index);
                Store.Commit(); // salva e redesenha a barra
            }
            else Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (_dragging && !Capture) EndDrag(false); // Alt+Tab, outra janela: cancela
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_press != null && (e.Button & MouseButtons.Left) != 0)
            {
                var ds = SystemInformation.DragSize;
                if (!_dragging && (Math.Abs(e.X - _pressAt.X) >= ds.Width || Math.Abs(e.Y - _pressAt.Y) >= ds.Height)) BeginDrag();
                if (_dragging) { DragTo(e.Location); return; }
            }
            int h = Hit(e.Location);
            bool ho = InOverflow(e.Location), hother = InOther(e.Location);
            if (h != _hover || ho != _hoverOverflow || hother != _hoverOther)
            {
                var was = HoverRect();
                _hover = h; _hoverOverflow = ho; _hoverOther = hother;
                InvalidateHover(was);
                string tip = null;
                if (h >= 0 && !_laid[h].node.IsFolder) Hovered?.Invoke(_laid[h].node.Url);
                if (h >= 0)
                {
                    var n = _laid[h].node;
                    tip = n.IsFolder ? n.Title : (string.IsNullOrEmpty(n.Title) ? n.Url : n.Title + "\n" + n.Url);
                }
                else if (ho) tip = L.T("Mais favoritos");
                if (tip != _tipText) { _tipText = tip; _tip.SetToolTip(this, tip); }
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            var was = HoverRect();
            _hover = -1; _hoverOverflow = _hoverOther = false;
            InvalidateHover(was);
            base.OnMouseLeave(e);
        }

        /// <summary>Onde está o realce do mouse agora (vazio: em lugar nenhum).</summary>
        Rectangle HoverRect() =>
            _hover >= 0 && _hover < _laid.Count ? _laid[_hover].rect : _hoverOverflow ? _overflowRect : _hoverOther ? _otherRect : Rectangle.Empty;

        /// <summary>Redesenha só o item que perdeu o realce e o que ganhou (antes: a barra inteira a cada item).</summary>
        void InvalidateHover(Rectangle was)
        {
            var now = HoverRect();
            if (!was.IsEmpty) Invalidate(was);
            if (!now.IsEmpty && now != was) Invalidate(now);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _dragging)
            {
                DragTo(e.Location);
                // Soltou dentro da lista do "›": o favorito vai para lá.
                if (_overList && _openList != null && !_openList.IsDisposed)
                {
                    bool moved = _openList.ExternalDrop();
                    EndDrag(false);
                    if (moved) Store.Commit();
                    base.OnMouseUp(e);
                    return;
                }
                EndDrag(true);
                base.OnMouseUp(e);
                return;
            }
            if (e.Button == MouseButtons.Left) _press = null;
            int h = Hit(e.Location);
            if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Middle)
            {
                bool newTab = e.Button == MouseButtons.Middle || (ModifierKeys & Keys.Control) != 0;
                if (h >= 0)
                {
                    var (n, r) = _laid[h];
                    if (n.IsFolder) ShowFolder(() => n.Children, r);
                    else Open?.Invoke(n.Url, newTab);
                }
                else if (InOverflow(e.Location)) ShowFolder(() => _overflow, _overflowRect);
                else if (InOther(e.Location)) ShowFolder(() => Store.Data.Other.Children, _otherRect, true);
            }
            else if (e.Button == MouseButtons.Right)
            {
                ShowItemMenu(h >= 0 ? _laid[h].node : null, e.Location);
            }
            base.OnMouseUp(e);
        }

        // ------------------------------------------------------------------ Menus

        ContextMenuStrip NewMenu(bool disposeOnClose = true)
        {
            var m = new ContextMenuStrip
            {
                Renderer = new ToolStripProfessionalRenderer(new MenuColors(Theme)),
                BackColor = Theme.Toolbar,
                ShowImageMargin = true,
                ImageScalingSize = new Size(Dpi.S(this, 16), Dpi.S(this, 16)),
                Font = Fonts.Get("Segoe UI", 10.5f),
                MinimumSize = new Size(Dpi.S(this, 320), 0), // mesma largura da lista do Edge
            };
            // Submenus de pastas fecham e reabrem várias vezes: só o menu principal é descartado ao fechar.
            if (disposeOnClose) m.Closed += (s, e) => BeginInvoke((Action)(() => m.Dispose()));
            // Linhas de ~32 px (padrão do Edge), em vez das linhas compactas do Windows.
            m.ItemAdded += (s, e) =>
            {
                if (e.Item is ToolStripMenuItem) e.Item.Padding = new Padding(Dpi.S(this, 4), Dpi.S(this, 6), Dpi.S(this, 8), Dpi.S(this, 6));
            };
            return m;
        }

        FavListPopup _openList;
        bool _keepList;

        /// <summary>Favoritos que não couberam na barra (mostrados no "›").</summary>
        public List<FavNode> Overflow => _overflow;

        /// <summary>Salva uma mudança feita dentro da lista aberta, sem fechá-la.</summary>
        public void CommitKeepingList()
        {
            _keepList = true;
            try { Store.Commit(); }
            finally { _keepList = false; }
        }

        void ShowFolder(Func<List<FavNode>> source, Rectangle anchor, bool alignRight = false, bool activate = true)
        {
            CloseList();
            _openList = new FavListPopup(this, source, null);
            _openList.FormClosed += (s, e) => { if (_openList == s) _openList = null; };
            _openList.ShowAt(RectangleToScreen(anchor), alignRight, false, FindForm(), activate);
        }

        public void CloseList()
        {
            var l = _openList;
            _openList = null;
            if (l != null && !l.IsDisposed) l.CloseAll();
        }

        public void SetListTip(Control c, string tip) => _tip.SetToolTip(c, tip);

        public bool IsShowingNodeMenu { get; private set; }

        void ShowItemMenu(FavNode node, Point at) => ShowNodeMenu(node, this, at, false);

        /// <summary>Menu do botão direito: na barra ou dentro de uma lista de favoritos.</summary>
        public void ShowNodeMenu(FavNode node, Control host, Point at, bool inList)
        {
            var m = NewMenu();
            m.ShowImageMargin = false;
            IsShowingNodeMenu = true;
            m.Closed += (s, e) => IsShowingNodeMenu = false;
            ToolStripMenuItem Add(string text, Action a)
            {
                var it = new ToolStripMenuItem(text) { ForeColor = Theme.Text };
                it.Click += (s, e) => a();
                m.Items.Add(it);
                return it;
            }
            if (node != null)
            {
                if (!node.IsFolder)
                {
                    Add(L.T("Abrir em nova aba"), () => Open?.Invoke(node.Url, true));
                    m.Items.Add(new ToolStripSeparator());
                }
                Add(L.T("Editar…"), () => Edit?.Invoke(node));
                Add(L.T("Excluir"), () => { Store.Remove(node); Store.Commit(); });
                m.Items.Add(new ToolStripSeparator());
                Add(inList ? L.T("Mover para cima") : L.T("Mover para a esquerda"), () => { Store.Shift(node, -1); Store.Commit(); });
                Add(inList ? L.T("Mover para baixo") : L.T("Mover para a direita"), () => { Store.Shift(node, 1); Store.Commit(); });
                m.Items.Add(new ToolStripSeparator());
            }
            if (!inList)
            {
                Add(L.T("Adicionar a página atual"), () => AddCurrent?.Invoke());
                Add(L.T("Nova pasta…"), () => NewFolder?.Invoke());
                m.Items.Add(new ToolStripSeparator());
                Add(L.T("Ocultar a barra de favoritos (Ctrl+Shift+B)"), () => HideBar?.Invoke());
            }
            else if (m.Items.Count > 0 && m.Items[m.Items.Count - 1] is ToolStripSeparator) m.Items.RemoveAt(m.Items.Count - 1);
            m.Show(host, at);
        }

        // Theme muda: a imagem de pasta é refeita.
        public void ThemeChanged() { Relayout(); }
    }
}
