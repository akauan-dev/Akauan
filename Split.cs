// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Pluma
{
    /// <summary>
    /// Tela dividida: duas abas lado a lado na mesma janela. Cada metade é a aba de sempre (endereço, voltar,
    /// favoritos, escudo...); a barra de endereço segue a metade em que você clicou, marcada por uma linha colorida
    /// em cima. Clicar numa aba fora do par volta à tela inteira; clicar numa das duas, volta a dividir.
    /// Custo: nenhum sem dividir. Dividida, são só as duas abas desenhando ao mesmo tempo.
    /// </summary>
    partial class MainForm
    {
        BrowserTab _splitA, _splitB;   // esquerda e direita
        BrowserTab _fsTab;             // a página de uma das metades pediu tela cheia (vídeo): ela ocupa tudo
        Panel _splitBar, _splitMark;
        bool _splitDrag;
        int _splitDragX;

        bool IsPaired(BrowserTab t) => t != null && (t == _splitA || t == _splitB);
        BrowserTab Partner(BrowserTab t) => t == null ? null : t == _splitA ? _splitB : t == _splitB ? _splitA : null;
        /// <summary>A tela está dividida agora (a aba atual é de um par).</summary>
        bool InSplit => _splitA != null && _splitB != null && IsPaired(_active);
        /// <summary>A aba aparece na janela: a atual, ou a outra metade dela.</summary>
        bool OnScreen(BrowserTab t) => t != null && (t == _active || (InSplit && Partner(_active) == t));

        void InitSplitUi()
        {
            _splitBar = new Panel { Visible = false, Cursor = Cursors.VSplit, BackColor = _theme.Strip };
            _splitMark = new Panel { Visible = false, BackColor = _theme.Accent };
            _splitBar.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                _splitDrag = true;
                _splitDragX = _splitBar.Left;
                _splitBar.BackColor = _theme.Accent;
                _splitBar.Capture = true;
            };
            _splitBar.MouseMove += (s, e) =>
            {
                if (!_splitDrag) return;
                // Durante o arraste só a divisória anda; as páginas se ajustam ao soltar (redimensionar a cada
                // movimento faria as duas redesenharem dezenas de vezes por segundo).
                var area = _content.ClientRectangle;
                int x = _content.PointToClient(Cursor.Position).X - _splitBar.Width / 2;
                x = Math.Max((int)(area.Width * 0.2), Math.Min((int)(area.Width * 0.8), x));
                _splitBar.Left = x;
                _splitBar.Update();
            };
            _splitBar.MouseUp += (s, e) =>
            {
                if (!_splitDrag) return;
                _splitDrag = false;
                _splitBar.Capture = false;
                _splitBar.BackColor = _theme.Strip;
                int w = _content.ClientSize.Width;
                if (w > 0 && _splitBar.Left != _splitDragX)
                {
                    _cfg.SplitRatio = Math.Round((_splitBar.Left + _splitBar.Width / 2.0) / w, 3);
                    ScheduleConfigSave();
                }
                LayoutSplit();
            };
            _splitBar.DoubleClick += (s, e) => { _cfg.SplitRatio = 0.5; ScheduleConfigSave(); LayoutSplit(); };
            _content.Controls.Add(_splitBar);
            _content.Controls.Add(_splitMark);
            _content.Resize += (s, e) => { if (InSplit) LayoutSplit(); };
        }

        /// <summary>A aba recém-criada (ou recriada) entra no lugar certo e passa a seguir o foco.</summary>
        void HookSplit(BrowserTab tab, WebView2 v)
        {
            // Clicou dentro de uma das metades: ela passa a ser a aba atual (endereço, título, botões).
            v.GotFocus += (s, e) => OnPaneFocus(tab);
            var core = v.CoreWebView2;
            if (core != null)
                core.ContainsFullScreenElementChanged += (s, e) =>
                {
                    bool fs = false;
                    try { fs = core.ContainsFullScreenElement; } catch { }
                    if (fs) _fsTab = tab; else if (_fsTab == tab) _fsTab = null;
                    if (IsPaired(tab)) BeginInvoke((Action)LayoutSplit);
                };
            if (IsPaired(tab) && InSplit) LayoutSplit();
        }

        void OnPaneFocus(BrowserTab tab)
        {
            if (!InSplit || tab == _active || Partner(_active) != tab) return;
            _active = tab;
            tab.LastActive = DateTime.Now;
            _strip.Active = tab;
            _strip.Invalidate();
            _suggest?.HideList();
            UpdateToolbar();
            UpdateWindowTitle();
            PlaceSplitMark();
            ExtTabActivated(tab);
        }

        /// <summary>Arruma as duas metades (ou volta à tela inteira, se a aba atual não é do par).</summary>
        void LayoutSplit()
        {
            if (_splitBar == null) return;
            if (!InSplit)
            {
                _splitBar.Visible = _splitMark.Visible = false;
                if (_active?.View != null && _active.View.Dock != DockStyle.Fill) _active.View.Dock = DockStyle.Fill;
                return;
            }
            var a = _splitA.View;
            var b = _splitB.View;
            // Vídeo em tela cheia numa das metades: ela ocupa a janela toda enquanto durar.
            if (_fullscreen && IsPaired(_fsTab) && _fsTab.View != null)
            {
                var other = Partner(_fsTab)?.View;
                if (other != null) other.Visible = false;
                _fsTab.View.Dock = DockStyle.Fill;
                _fsTab.View.Visible = !_minimized;
                _fsTab.View.BringToFront();
                _splitBar.Visible = _splitMark.Visible = false;
                return;
            }
            var area = _content.ClientRectangle;
            int bar = Dpi.S(this, 6), mark = Dpi.S(this, 2);
            double ratio = _cfg.SplitRatio >= 0.2 && _cfg.SplitRatio <= 0.8 ? _cfg.SplitRatio : 0.5;
            int mid = (int)(area.Width * ratio);
            var ra = new Rectangle(0, mark, Math.Max(0, mid - bar / 2), Math.Max(0, area.Height - mark));
            var rb = new Rectangle(ra.Right + bar, mark, Math.Max(0, area.Width - ra.Right - bar), ra.Height);
            SuspendLayout();
            foreach (var (v, r) in new[] { (a, ra), (b, rb) })
            {
                if (v == null) continue;
                if (v.Dock != DockStyle.None) v.Dock = DockStyle.None;
                if (v.Bounds != r) v.Bounds = r;
                if (v.Visible == _minimized) v.Visible = !_minimized;
            }
            _splitBar.Bounds = new Rectangle(ra.Right, 0, bar, area.Height);
            _splitBar.Visible = true;
            _splitBar.BringToFront();
            ResumeLayout();
            PlaceSplitMark();
        }

        void PlaceSplitMark()
        {
            if (!InSplit || _active?.View == null || (_fullscreen && IsPaired(_fsTab))) { if (_splitMark != null) _splitMark.Visible = false; return; }
            var r = _active.View.Bounds;
            _splitMark.Bounds = new Rectangle(r.X, 0, r.Width, Dpi.S(this, 2));
            _splitMark.BackColor = _theme.Accent;
            _splitMark.Visible = true;
            _splitMark.BringToFront();
        }

        /// <summary>Mostra a outra metade (acorda se estava congelada; recria se tinha sido descartada).</summary>
        async Task ShowPartner()
        {
            var p = Partner(_active);
            if (p == null) return;
            p.LastActive = DateTime.Now;
            if (p.View == null) await EnsureView(p, true);
            if (!InSplit || Partner(_active) != p || p.View == null) return;
            try { if (p.View.CoreWebView2 != null && p.View.CoreWebView2.IsSuspended) p.View.CoreWebView2.Resume(); } catch { }
            RefreshAgent(p);
            LayoutSplit();
            _strip.Invalidate();
            UpdateSplitButton();
        }

        /// <summary>Divide a tela: a aba atual à esquerda e a outra à direita.</summary>
        async Task SplitWith(BrowserTab other)
        {
            if (other == null || _active == null || other == _active || !_tabs.Contains(other)) return;
            if (_splitA != null) Unsplit();
            _splitA = _active;
            _splitB = other;
            _strip.Invalidate();
            await ShowPartner();
            UpdateToolbar();
        }

        /// <summary>Divide com uma aba nova, à direita, já com o cursor na barra de endereço.</summary>
        async Task SplitNew(string url = null, string account = null)
        {
            if (_active == null) return;
            if (_splitA != null) Unsplit();
            var t = new BrowserTab { Url = url ?? "about:blank", Title = "", Account = _private ? null : account };
            _tabs.Insert(_tabs.IndexOf(_active) + 1, t);
            _splitA = _active;
            _splitB = t;
            _strip.Invalidate();
            await EnsureView(t, true);
            if (!IsPaired(t)) return;
            if (url == null) await Activate(t);   // vai digitar o endereço na metade nova
            else await ShowPartner();             // link aberto ao lado: você continua na metade de onde veio
            ScheduleSave();
        }

        /// <summary>Volta à tela inteira, com a aba atual.</summary>
        void Unsplit()
        {
            var a = _splitA;
            var b = _splitB;
            _splitA = _splitB = null;
            _fsTab = null;
            foreach (var t in new[] { a, b })
            {
                var v = t?.View;
                if (v == null) continue;
                v.Dock = DockStyle.Fill;
                if (t != _active) v.Visible = false;
            }
            if (_splitBar != null) _splitBar.Visible = _splitMark.Visible = false;
            if (_active?.View != null) { _active.View.Visible = !_minimized; _active.View.BringToFront(); }
            _strip.Invalidate();
            UpdateToolbar();
        }

        IconButton _splitBtn, _downloadsBtn;

        /// <summary>Botão da barra: colorido enquanto a tela está dividida.</summary>
        void UpdateSplitButton()
        {
            if (_splitBtn == null) return;
            bool on = InSplit;
            _splitBtn.GlyphColor = on ? _theme.Accent : (Color?)null;
            _splitBtn.SetTip(on ? L.T("Desfazer a tela dividida (botão direito: mais opções)") : L.T("Dividir a tela (botão direito: mais opções)"));
            _splitBtn.Invalidate();
        }

        /// <summary>Ícone: uma janela com a divisória no meio; dividida, a metade atual vem preenchida.</summary>
        void DrawSplitIcon(Graphics g, Rectangle area, Color color) =>
            DrawnIcon.Split(g, area, color, _splitBtn, !InSplit ? 0 : _active == _splitA ? 1 : 2);

        void SwapSides()
        {
            if (_splitA == null) return;
            var t = _splitA; _splitA = _splitB; _splitB = t;
            LayoutSplit();
            _strip.Invalidate();
            UpdateSplitButton();
        }

        /// <summary>Menu do clique direito numa aba.</summary>
        void ShowTabMenu(BrowserTab tab, Point screen)
        {
            var menu = new ContextMenuStrip { ShowImageMargin = false, Renderer = _menuRenderer };
            void Add(string text, Action a)
            {
                var it = new ToolStripMenuItem(text) { ForeColor = _theme.Text };
                it.Click += (s, e) => a();
                menu.Items.Add(it);
            }
            if (IsPaired(tab))
            {
                Add(L.T("Desfazer a tela dividida"), Unsplit);
                Add(L.T("Trocar os lados"), () => { if (!InSplit) _ = Activate(tab); SwapSides(); });
            }
            else if (tab != _active && _active != null)
                Add(L.T("Mostrar ao lado da aba atual"), () => _ = SplitWith(tab));
            else
                Add(L.T("Dividir a tela com uma aba nova"), () => _ = SplitNew());
            AddAccountItems(menu, tab); // abrir este site com outra conta (Accounts.cs)
            menu.Items.Add(new ToolStripSeparator());
            Add(L.T("Fechar aba"), () => CloseTab(tab));
            menu.Closed += (s, e) => BeginInvoke((Action)menu.Dispose);
            menu.Show(screen);
        }

        /// <summary>Item do menu ⋯: divide (com uma aba nova) ou desfaz.</summary>
        void ToggleSplit()
        {
            if (InSplit) Unsplit();
            else if (_splitA != null && !IsPaired(_active)) { Unsplit(); _ = SplitNew(); }
            else _ = SplitNew();
        }

        /// <summary>Clique direito num link: abrir na outra metade (ou dividir a tela com ele).</summary>
        void AddSplitLinkItem(BrowserTab tab, CoreWebView2ContextMenuRequestedEventArgs e, string link)
        {
            if (_env == null || string.IsNullOrEmpty(link) || !Url.IsWeb(link)) return;
            bool split = InSplit && IsPaired(tab);
            var item = _env.CreateContextMenuItem(split ? L.T("Abrir link na outra metade da tela") : L.T("Abrir link na tela dividida"),
                null, CoreWebView2ContextMenuItemKind.Command);
            item.CustomItemSelected += (s, a) => BeginInvoke((Action)(() =>
            {
                var other = Partner(tab);
                if (split && other != null && _tabs.Contains(other))
                {
                    if (other.View == null) { other.Url = link; _ = ShowPartner(); }
                    else Navigate(other, link);
                }
                else
                {
                    if (tab != _active) return;
                    _ = SplitNew(link);
                }
            }));
            // Logo depois de "Abrir link em nova guia" (ou no fim, se o motor mudar os nomes).
            int at = -1;
            for (int i = 0; i < e.MenuItems.Count; i++)
                if (e.MenuItems[i].Name == "openLinkInNewWindow" || e.MenuItems[i].Name == "openLinkInNewTab") at = i + 1;
            if (at > 0 && at <= e.MenuItems.Count) e.MenuItems.Insert(at, item);
            else e.MenuItems.Add(item);
        }
    }
}
