// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Pluma
{
    /// <summary>
    /// Lista de favoritos que abre ao clicar numa pasta, no "›" ou em "Outros favoritos".
    /// Igual à do Edge: barra de rolagem, roda do mouse, setas do teclado e subpastas ao lado.
    /// </summary>
    sealed class FavListPopup : Form
    {
        sealed class Row
        {
            public FavNode Node;
            public bool Empty;
        }

        readonly FavoritesBar _bar;
        readonly Theme _theme;
        readonly List<Row> _rows = new List<Row>();
        readonly VScrollBar _sb = new VScrollBar { Dock = DockStyle.Right, TabStop = false, Visible = false };
        readonly FavListPopup _parent;
        FavListPopup _child;
        int _childRow = -1;
        int _hover = -1, _sel = -1;
        readonly Timer _hoverTimer = new Timer { Interval = 350 };
        bool _closing;
        readonly Func<List<FavNode>> _source;

        // Arrastar para reorganizar, como no Edge: linha azul mostra onde o favorito vai ficar;
        // soltar no meio de uma pasta coloca dentro dela. A lista continua aberta depois.
        FavNode _press;
        Point _pressAt;
        int _grabY;
        bool _dragging;
        Point _dragPos;
        Bitmap _ghost;
        int _dropRow = -1;         // inserir antes desta linha (== número de favoritos: no fim)
        FavNode _dropFolder;
        readonly Timer _scrollTimer = new Timer { Interval = 50 }; // rola sozinha perto das bordas
        public bool IsDragging => _dragging;
        bool _swallowUp;           // arraste cancelado com Esc: soltar o botão depois não abre nada

        int RowH => Dpi.S(this, 32); // mesma altura de linha do Edge
        int Pad => Dpi.S(this, 6);
        int ContentHeight => _rows.Count * RowH + Pad * 2;
        int ScrollOffset => _sb.Visible ? _sb.Value : 0;

        public FavListPopup(FavoritesBar bar, Func<List<FavNode>> source, FavListPopup parent)
        {
            _bar = bar;
            _source = source;
            _theme = bar.Theme;
            _parent = parent;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            BackColor = _theme.Toolbar;
            Padding = new Padding(1);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            BuildRows();
            Controls.Add(_sb);
            _scrollTimer.Tick += (s, e) => ScrollNearEdge();
            _sb.ValueChanged += (s, e) => Invalidate();
            _hoverTimer.Tick += (s, e) =>
            {
                _hoverTimer.Stop();
                if (_hover >= 0 && _rows[_hover].Node?.IsFolder == true && _childRow != _hover) OpenChild(_hover, false);
            };
        }

        void BuildRows()
        {
            var nodes = _source() ?? new List<FavNode>();
            _rows.Clear();
            foreach (var n in nodes) _rows.Add(new Row { Node = n });
            if (nodes.Count == 0) _rows.Add(new Row { Empty = true });
        }

        int NodeCount => _rows.Count(r => r.Node != null);

        /// <summary>Remonta as linhas depois de uma mudança, sem fechar a lista nem mudar de lugar.</summary>
        void Refill()
        {
            BuildRows();
            _hover = _sel = -1;
            int height = Math.Min(ContentHeight + 2, Height); // nunca cresce: só pode ter perdido itens
            int keep = ScrollOffset;
            Height = height;
            bool needsScroll = ContentHeight + 2 > height;
            _sb.Visible = needsScroll;
            if (needsScroll)
            {
                _sb.LargeChange = height - 2;
                _sb.Maximum = ContentHeight - 1;
                _sb.Value = Clamp(keep);
            }
            Invalidate();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                const int CS_DROPSHADOW = 0x20000, WS_EX_TOOLWINDOW = 0x80;
                var cp = base.CreateParams;
                cp.ClassStyle |= CS_DROPSHADOW;
                cp.ExStyle |= WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        // ------------------------------------------------------------------ Posição

        /// <summary>Abre abaixo de um botão da barra (ou ao lado de uma linha, para subpastas).</summary>
        bool _noActivate;
        protected override bool ShowWithoutActivation => _noActivate;

        public void ShowAt(Rectangle anchorOnScreen, bool alignRight, bool beside, Form owner, bool activate = true)
        {
            _noActivate = !activate;
            var work = Screen.FromRectangle(anchorOnScreen).WorkingArea;
            int width = Dpi.S(this, 340);
            int maxH = work.Height - Dpi.S(this, 16);
            int height = Math.Min(ContentHeight + 2, maxH);

            int x, y;
            if (beside)
            {
                x = anchorOnScreen.Right - Dpi.S(this, 2);
                if (x + width > work.Right) x = anchorOnScreen.Left - width + Dpi.S(this, 2); // sem espaço: abre à esquerda
                y = anchorOnScreen.Top - Pad;
            }
            else
            {
                x = alignRight ? anchorOnScreen.Right - width : anchorOnScreen.Left;
                y = anchorOnScreen.Bottom + Dpi.S(this, 2);
                // Como no Edge: a lista fica logo abaixo da barra e rola, em vez de subir por cima das abas.
                // Só sobe se o espaço abaixo for pequeno demais (menos de 6 linhas).
                int below = work.Bottom - y - Dpi.S(this, 8);
                if (below >= Math.Min(ContentHeight + 2, RowH * 6 + Pad * 2)) height = Math.Min(height, below);
            }
            if (y + height > work.Bottom) y = Math.Max(work.Top + Dpi.S(this, 8), work.Bottom - height);
            x = Math.Max(work.Left, Math.Min(x, work.Right - width));
            Bounds = new Rectangle(x, y, width, height);

            bool needsScroll = ContentHeight + 2 > height;
            _sb.Visible = needsScroll;
            if (needsScroll)
            {
                _sb.Minimum = 0;
                _sb.LargeChange = height - 2;
                _sb.SmallChange = RowH;
                _sb.Maximum = ContentHeight - 1;
                _sb.Value = 0;
            }
            Show(owner);
            if (activate) Activate();
        }

        int Clamp(int v) => Math.Max(0, Math.Min(v, Math.Max(0, _sb.Maximum - _sb.LargeChange + 1)));

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_sb.Visible) _sb.Value = Clamp(_sb.Value - e.Delta / 120 * RowH * 3);
            base.OnMouseWheel(e);
        }

        void EnsureVisible(int i)
        {
            if (!_sb.Visible || i < 0) return;
            int top = Pad + i * RowH, view = ClientSize.Height - 2;
            if (top < _sb.Value) _sb.Value = Clamp(top - Pad);
            else if (top + RowH > _sb.Value + view) _sb.Value = Clamp(top + RowH - view + Pad);
        }

        // ------------------------------------------------------------------ Desenho

        Rectangle RowRect(int i)
        {
            int w = ClientSize.Width - 2 - (_sb.Visible ? _sb.Width : 0);
            return new Rectangle(1 + Pad, 1 + Pad + i * RowH - ScrollOffset, w - Pad * 2, RowH);
        }

        int RowAt(Point p)
        {
            for (int i = 0; i < _rows.Count; i++) if (RowRect(i).Contains(p)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(_theme.Toolbar);
            using (var border = new Pen(_theme.Border)) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SetClip(new Rectangle(1, 1, ClientSize.Width - 2 - (_sb.Visible ? _sb.Width : 0), ClientSize.Height - 2));
            var font = Fonts.Get("Segoe UI", 10.5f);
            var icons = Fonts.Get(Theme.IconFont, 10f);
            {
                for (int i = 0; i < _rows.Count; i++)
                {
                    var r = RowRect(i);
                    if (r.Bottom < 0 || r.Top > ClientSize.Height) continue;
                    var row = _rows[i];
                    if (_dragging && row.Node == _press)
                    {
                        using (var p = new Pen(_theme.Border) { DashStyle = DashStyle.Dot })
                        using (var path = IconButton.Rounded(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), Dpi.F(this, 4)))
                            g.DrawPath(p, path);
                        continue;
                    }
                    if ((_dragging || _extDrag) && row.Node != null && row.Node == _dropFolder)
                        using (var b = new SolidBrush(Color.FromArgb(_theme.Dark ? 0x55 : 0x40, _theme.Accent)))
                        using (var path = IconButton.Rounded(r, Dpi.F(this, 4)))
                            g.FillPath(b, path);
                    else if (!row.Empty && !_dragging && (i == _hover || i == _sel || i == _childRow))
                        using (var b = new SolidBrush(_theme.Hover))
                        using (var path = IconButton.Rounded(r, Dpi.F(this, 4)))
                            g.FillPath(b, path);

                    DrawRow(g, row, r, font, icons);
                }
                if (_dragging || _extDrag) DrawDragMarks(g);
            }
            LoadMissingIcons();
        }

        // Ícone ainda no disco: o desenho não espera (como na barra de favoritos). Lido em segundo plano, e a lista se
        // redesenha quando ele chega.
        readonly List<string> _iconsMissing = new List<string>();
        bool _iconsLoading;

        void LoadMissingIcons()
        {
            if (_iconsMissing.Count == 0 || _iconsLoading) return;
            _iconsLoading = true;
            var urls = _iconsMissing.ToList();
            _iconsMissing.Clear();
            FaviconCache.LoadInBackground(urls, () =>
            {
                try { BeginInvoke((Action)(() => { _iconsLoading = false; if (!IsDisposed) Invalidate(); })); } catch { _iconsLoading = false; }
            });
        }

        void DrawRow(Graphics g, Row row, Rectangle r, Font font, Font icons)
        {
            int icon = Dpi.S(this, 16);
            var ir = new Rectangle(r.X + Dpi.S(this, 10), r.Y + (r.Height - icon) / 2, icon, icon);
            string text;
            var color = _theme.Text;
            if (row.Empty) { text = L.T("(vazia)"); color = _theme.SubText; }
            else if (row.Node.IsFolder)
            {
                text = string.IsNullOrWhiteSpace(row.Node.Title) ? L.T("(pasta)") : row.Node.Title;
                TextRenderer.DrawText(g, "", icons, ir, _theme.Dark ? Color.FromArgb(0xe8, 0xc4, 0x6a) : Color.FromArgb(0xc9, 0x9a, 0x2e),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, "", icons, new Rectangle(r.Right - Dpi.S(this, 26), r.Y, Dpi.S(this, 20), r.Height), _theme.SubText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            else
            {
                text = string.IsNullOrWhiteSpace(row.Node.Title) ? row.Node.Url : row.Node.Title;
                if (!FaviconCache.TryPeek(row.Node.Url, out var img)) _iconsMissing.Add(row.Node.Url);
                else if (img != null) g.DrawImage(img, ir);
                else TextRenderer.DrawText(g, "", icons, ir, _theme.SubText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            int tx = ir.Right + Dpi.S(this, 12);
            int tr = r.Right - Dpi.S(this, row.Node?.IsFolder == true ? 30 : 10);
            TextRenderer.DrawText(g, text, font, new Rectangle(tx, r.Y, Math.Max(0, tr - tx), r.Height), color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        void DrawDragMarks(Graphics g)
        {
            if (_dropRow >= 0 && _dropFolder == null)
            {
                int n = NodeCount;
                int y = _dropRow < n ? RowRect(_dropRow).Top : RowRect(n - 1).Bottom;
                var rr = RowRect(0);
                using (var p = new Pen(_theme.Accent, Dpi.F(this, 2f)))
                    g.DrawLine(p, rr.Left + Dpi.S(this, 4), y, rr.Right - Dpi.S(this, 4), y);
            }
            if (_ghost != null)
            {
                var cm = new System.Drawing.Imaging.ColorMatrix { Matrix33 = 0.85f };
                using (var ia = new System.Drawing.Imaging.ImageAttributes())
                {
                    ia.SetColorMatrix(cm);
                    var rr = RowRect(0);
                    g.DrawImage(_ghost, new Rectangle(rr.X, _dragPos.Y - _grabY, _ghost.Width, _ghost.Height),
                        0, 0, _ghost.Width, _ghost.Height, GraphicsUnit.Pixel, ia);
                }
            }
        }

        // ------------------------------------------------------------------ Mouse e teclado

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _swallowUp = false;
                int r = RowAt(e.Location);
                _press = r >= 0 ? _rows[r].Node : null;
                _pressAt = e.Location;
                if (r >= 0) _grabY = e.Y - RowRect(r).Y;
            }
            base.OnMouseDown(e);
        }

        void BeginDrag()
        {
            _dragging = true;
            _hoverTimer.Stop();
            CloseChild();
            _bar.SetListTip(this, null);
            int r = _rows.FindIndex(x => x.Node == _press);
            var rect = RowRect(Math.Max(0, r));
            _ghost?.Dispose();
            _ghost = new Bitmap(Math.Max(1, rect.Width), Math.Max(1, rect.Height));
            var font = Fonts.Get("Segoe UI", 10.5f);
            var icons = Fonts.Get(Theme.IconFont, 10f);
            using (var g = Graphics.FromImage(_ghost))
            {
                g.Clear(_theme.Hover);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                DrawRow(g, _rows[Math.Max(0, r)], new Rectangle(0, 0, rect.Width, rect.Height), font, icons);
            }
            Capture = true;
            _scrollTimer.Start();
        }

        /// <summary>Calcula onde o favorito cairia se fosse solto em p.</summary>
        void UpdateDrop(Point p)
        {
            _dragPos = p;
            _dropRow = -1;
            _dropFolder = null;
            int n = NodeCount;
            // Fora da lista: soltar ali não faz nada.
            if (n == 0 || p.X < -RowH || p.X > ClientSize.Width + RowH || p.Y < -RowH || p.Y > ClientSize.Height + RowH) { Invalidate(); return; }
            int target = n;
            for (int i = 0; i < n; i++)
            {
                var r = RowRect(i);
                if (p.Y >= r.Bottom) continue;
                var node = _rows[i].Node;
                if (node.IsFolder && node != _press && p.Y > r.Top + r.Height / 4 && p.Y < r.Bottom - r.Height / 4)
                {
                    _dropFolder = node;
                    Invalidate(); return;
                }
                target = p.Y < r.Top + r.Height / 2 ? i : i + 1;
                break;
            }
            int cur = _rows.FindIndex(x => x.Node == _press);
            if (target != cur && target != cur + 1) _dropRow = target; // mesmo lugar: sem linha
            Invalidate();
        }

        void ScrollNearEdge()
        {
            if (!_dragging || !_sb.Visible || _overBar) return; // em cima da barra: a lista não rola
            int edge = RowH;
            int step = 0;
            if (_dragPos.Y < edge) step = -Math.Max(4, (edge - _dragPos.Y) / 2);
            else if (_dragPos.Y > ClientSize.Height - edge) step = Math.Max(4, (_dragPos.Y - (ClientSize.Height - edge)) / 2);
            if (step == 0) return;
            int v = Clamp(_sb.Value + step);
            if (v != _sb.Value) { _sb.Value = v; UpdateDrop(_dragPos); }
        }

        // ------------------------------------------------------------------ Arrastar entre a lista e a barra

        bool _overBar, _extDrag;

        /// <summary>Arraste da lista: sobre a barra de favoritos, quem mostra onde cai é a barra.</summary>
        void DragTo(Point p)
        {
            // Dentro da lista, vale a lista (ela abre colada à barra: a margem da barra não pode invadi-la).
            if (ClientRectangle.Contains(p)) { _bar.ExternalDragEnd(false); _overBar = false; }
            else _overBar = _bar.ExternalDragOver(_press, PointToScreen(p));
            if (_overBar)
            {
                _dragPos = p;
                _dropRow = -1;
                _dropFolder = null;
                Invalidate();
                return;
            }
            UpdateDrop(p);
        }

        /// <summary>A barra está arrastando um favorito: se o mouse está sobre esta lista, mostra onde ele cairia.</summary>
        internal bool ExternalDragOver(FavNode node, Point screen)
        {
            var p = PointToClient(screen);
            if (!ClientRectangle.Contains(p))
            {
                if (_extDrag) { _extDrag = false; _press = null; _dropRow = -1; _dropFolder = null; Invalidate(); }
                return false;
            }
            _extDrag = true;
            _press = node;
            UpdateDrop(p);
            return true;
        }

        /// <summary>A barra soltou o favorito aqui: coloca no lugar mostrado. Quem salva é a barra.</summary>
        internal bool ExternalDrop()
        {
            if (!_extDrag) return false;
            var node = _press;
            int row = _dropRow;
            var folder = _dropFolder;
            int n = NodeCount;
            FavNode before = row >= 0 && row < n ? _rows[row].Node : null;
            FavNode last = n > 0 ? _rows[n - 1].Node : null;
            _extDrag = false;
            _press = null;
            _dropRow = -1;
            _dropFolder = null;
            Invalidate();
            var store = _bar.Store;
            if (node == null) return false;
            if (folder != null) { store.Place(node, folder, folder.Children.Count); return true; }
            if (row < 0 || last == null) return false;
            var parent = store.ParentOf(last);
            if (parent == null) return false;
            int index = before != null ? parent.Children.IndexOf(before) : parent.Children.IndexOf(last) + 1;
            store.Place(node, parent, index);
            return true;
        }

        void EndDrag(bool apply)
        {
            if (_overBar)
            {
                // Soltou (ou desistiu) em cima da barra: a barra coloca o favorito lá.
                _overBar = false;
                _dragging = false;
                _press = null;
                _scrollTimer.Stop();
                _ghost?.Dispose();
                _ghost = null;
                if (Capture) Capture = false;
                _bar.ExternalDragEnd(apply);
                Invalidate();
                return;
            }
            if (!_dragging) { _press = null; return; }
            var node = _press;
            int row = _dropRow;
            var folder = _dropFolder;
            int n = NodeCount;
            FavNode before = row >= 0 && row < n ? _rows[row].Node : null;
            FavNode last = n > 0 ? _rows[n - 1].Node : null;
            _dragging = false;
            _press = null;
            _dropRow = -1;
            _dropFolder = null;
            _scrollTimer.Stop();
            _ghost?.Dispose();
            _ghost = null;
            if (Capture) Capture = false;
            var store = _bar.Store;
            if (apply && node != null && (folder != null || row >= 0))
            {
                if (folder != null) store.Place(node, folder, folder.Children.Count);
                else
                {
                    var parent = store.ParentOf(node);
                    if (parent == null) { Invalidate(); return; }
                    int index = before != null ? parent.Children.IndexOf(before) : parent.Children.IndexOf(last) + 1;
                    store.Place(node, parent, index);
                }
                _bar.CommitKeepingList(); // salva e atualiza a barra sem fechar esta lista
                Refill();
            }
            else Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (_dragging && !Capture) EndDrag(false);
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_press != null && (e.Button & MouseButtons.Left) != 0)
            {
                var ds = SystemInformation.DragSize;
                if (!_dragging && (Math.Abs(e.Y - _pressAt.Y) >= ds.Height || Math.Abs(e.X - _pressAt.X) >= ds.Width)) BeginDrag();
                if (_dragging) { DragTo(e.Location); base.OnMouseMove(e); return; }
            }
            int r = RowAt(e.Location);
            if (r != _hover)
            {
                _hover = r;
                _sel = -1;
                Invalidate();
                _hoverTimer.Stop();
                if (r >= 0 && _rows[r].Node?.IsFolder == true) _hoverTimer.Start();
                var tip = r >= 0 && _rows[r].Node != null && !_rows[r].Node.IsFolder ? _rows[r].Node.Url : null;
                if (tip != null) _bar.Hovered?.Invoke(tip);
                _bar.SetListTip(this, tip);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = -1;
            _hoverTimer.Stop();
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _dragging)
            {
                DragTo(e.Location);
                EndDrag(true);
                base.OnMouseUp(e);
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                _press = null;
                if (_swallowUp) { _swallowUp = false; base.OnMouseUp(e); return; }
            }
            int r = RowAt(e.Location);
            if (r < 0) { base.OnMouseUp(e); return; }
            var row = _rows[r];
            if (e.Button == MouseButtons.Right && row.Node != null)
                _bar.ShowNodeMenu(row.Node, this, e.Location, true);
            else if (e.Button == MouseButtons.Middle && row.Node != null && !row.Node.IsFolder)
                _bar.Open?.Invoke(row.Node.Url, true); // clique do meio: abre em segundo plano e mantém a lista aberta
            else if (e.Button == MouseButtons.Left)
                ActivateRow(r, (ModifierKeys & Keys.Control) != 0);
            base.OnMouseUp(e);
        }

        void ActivateRow(int r, bool newTab)
        {
            var row = _rows[r];
            if (row.Empty) return;
            if (row.Node.IsFolder) OpenChild(r, true);
            else
            {
                var url = row.Node.Url;
                CloseAll();
                _bar.Open?.Invoke(url, newTab);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_dragging && keyData == Keys.Escape) { EndDrag(false); _swallowUp = true; return true; } // Esc cancela o arraste
            switch (keyData)
            {
                case Keys.Down: Step(1); return true;
                case Keys.Up: Step(-1); return true;
                case Keys.PageDown: Step(8); return true;
                case Keys.PageUp: Step(-8); return true;
                case Keys.Enter: if (_sel >= 0) ActivateRow(_sel, false); return true;
                case Keys.Control | Keys.Enter: if (_sel >= 0) ActivateRow(_sel, true); return true;
                case Keys.Right:
                    if (_sel >= 0 && _rows[_sel].Node?.IsFolder == true) OpenChild(_sel, true);
                    return true;
                case Keys.Left:
                case Keys.Escape:
                    if (_parent != null) { var p = _parent; CloseSelf(); p.Activate(); }
                    else CloseAll();
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void Step(int d)
        {
            int start = _sel >= 0 ? _sel : (_hover >= 0 ? _hover : (d > 0 ? -1 : _rows.Count));
            int i = Math.Max(0, Math.Min(_rows.Count - 1, start + d));
            if (_rows[i].Empty) return;
            _sel = i;
            _hover = -1;
            EnsureVisible(i);
            Invalidate();
        }

        // ------------------------------------------------------------------ Subpastas e fechamento

        void OpenChild(int r, bool focusFirst)
        {
            if (_child != null && _childRow == r) { _child.Activate(); return; }
            CloseChild();
            var node = _rows[r].Node;
            _childRow = r;
            Invalidate();
            var rect = RowRect(r);
            _child = new FavListPopup(_bar, () => node.Children, this);
            _child.FormClosed += (s, e) => { if (_child == s) { _child = null; _childRow = -1; if (!IsDisposed) Invalidate(); } };
            _child.ShowAt(RectangleToScreen(rect), false, true, Owner);
            if (focusFirst) _child.Step(1);
        }

        void CloseChild()
        {
            var c = _child;
            _child = null;
            _childRow = -1;
            c?.CloseSelf();
        }

        void CloseSelf()
        {
            if (_closing) return;
            _closing = true;
            CloseChild();
            Close();
        }

        public void CloseAll()
        {
            var root = this;
            while (root._parent != null) root = root._parent;
            root.CloseSelf();
        }

        bool InChain(Form f)
        {
            var root = this;
            while (root._parent != null) root = root._parent;
            for (var p = f as FavListPopup; p != null; p = p._parent) if (p == root) return true;
            return false;
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // Fecha quando você clica fora; continua aberta se o foco foi para uma subpasta dela.
            if (_closing || IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (_closing || IsDisposed) return;
                var active = Form.ActiveForm;
                if (active != null && InChain(active)) return;
                    if (_bar.IsShowingNodeMenu) return; // menu do botão direito aberto sobre a lista
                    CloseAll();
                }));
            }
            catch (InvalidOperationException) { }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _hoverTimer.Dispose();
            _scrollTimer.Dispose();
            _ghost?.Dispose();
            CloseChild();
            base.OnFormClosed(e); // janela sem dono modal: o Windows Forms a descarta sozinho ao fechar
        }
    }
}
