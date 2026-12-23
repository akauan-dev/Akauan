// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace Pluma
{
    sealed class Theme
    {
        public bool Dark;
        public Color Strip, Toolbar, Address, AddressFocus, Text, SubText, Hover, Border, Accent, Muted, Danger;

        public static Theme Current() => Native.SystemUsesDarkTheme() ? DarkTheme() : LightTheme();

        static Theme DarkTheme() => new Theme
        {
            Dark = true,
            Strip = Color.FromArgb(0x20, 0x20, 0x20),
            Toolbar = Color.FromArgb(0x2c, 0x2c, 0x2e),
            Address = Color.FromArgb(0x3a, 0x3a, 0x3c),
            AddressFocus = Color.FromArgb(0x1f, 0x1f, 0x21),
            Text = Color.FromArgb(0xf0, 0xf0, 0xf0),
            SubText = Color.FromArgb(0xa8, 0xa8, 0xad),
            Hover = Color.FromArgb(0x3a, 0x3a, 0x3c),
            Border = Color.FromArgb(0x44, 0x44, 0x48),
            Accent = Color.FromArgb(0x5a, 0xa0, 0xff),
            Muted = Color.FromArgb(0x70, 0x70, 0x75),
            Danger = Color.FromArgb(0xff, 0x7a, 0x6e),
        };

        /// <summary>
        /// Janela anônima: sempre escura, puxada para o roxo, para não ser confundida com uma janela normal
        /// (nem com o tema escuro de sempre).
        /// </summary>
        public static Theme Private() => new Theme
        {
            Dark = true,
            Strip = Color.FromArgb(0x1a, 0x18, 0x2b),
            Toolbar = Color.FromArgb(0x26, 0x23, 0x3a),
            Address = Color.FromArgb(0x35, 0x31, 0x4d),
            AddressFocus = Color.FromArgb(0x1c, 0x1a, 0x2c),
            Text = Color.FromArgb(0xf0, 0xee, 0xf8),
            SubText = Color.FromArgb(0xab, 0xa6, 0xc4),
            Hover = Color.FromArgb(0x38, 0x34, 0x52),
            Border = Color.FromArgb(0x45, 0x40, 0x62),
            Accent = Color.FromArgb(0xb3, 0xa4, 0xff),
            Muted = Color.FromArgb(0x74, 0x70, 0x8c),
            Danger = Color.FromArgb(0xff, 0x7a, 0x6e),
        };

        static Theme LightTheme() => new Theme
        {
            Dark = false,
            Strip = Color.FromArgb(0xe6, 0xe6, 0xea),
            Toolbar = Color.FromArgb(0xfb, 0xfb, 0xfd),
            Address = Color.FromArgb(0xec, 0xec, 0xf0),
            AddressFocus = Color.White,
            Text = Color.FromArgb(0x1b, 0x1b, 0x1d),
            SubText = Color.FromArgb(0x60, 0x60, 0x66),
            Hover = Color.FromArgb(0xdd, 0xdd, 0xe2),
            Border = Color.FromArgb(0xd0, 0xd0, 0xd6),
            Accent = Color.FromArgb(0x1a, 0x66, 0xd9),
            Muted = Color.FromArgb(0xa0, 0xa0, 0xa6),
            Danger = Color.FromArgb(0xc4, 0x2b, 0x1c),
        };

        static string _iconFont;
        /// <summary>Fonte de ícones do Windows (Segoe Fluent Icons no 11, MDL2 no 10).</summary>
        public static string IconFont
        {
            get
            {
                if (_iconFont != null) return _iconFont;
                // Sem listar todas as fontes do Windows (lento): se a fonte não existe, o Windows troca por outra.
                try
                {
                    using (var f = new Font("Segoe Fluent Icons", 10f))
                        _iconFont = f.Name == "Segoe Fluent Icons" ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
                }
                catch { _iconFont = "Segoe MDL2 Assets"; }
                return _iconFont;
            }
        }
    }

    /// <summary>
    /// Fontes da interface, criadas uma vez só. Antes cada desenho (passar o mouse, arrastar uma aba)
    /// criava e destruía as fontes de novo.
    /// </summary>
    static class Fonts
    {
        static readonly Dictionary<string, Font> Cache = new Dictionary<string, Font>(StringComparer.Ordinal);

        public static Font Get(string family, float size, FontStyle style = FontStyle.Regular)
        {
            var key = family + "|" + size.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + (int)style;
            lock (Cache)
            {
                if (!Cache.TryGetValue(key, out var f)) Cache[key] = f = new Font(family, size, style);
                return f;
            }
        }
    }

    static class Glyph
    {
        public const string Star = "\uE734", StarFilled = "\uE735";
        public const string Reader = "\uE736";
        public const string Minimize = "\uE921", Maximize = "\uE922", Restore = "\uE923", WinClose = "\uE8BB";
        public const string Lock = "\uE72E", Warning = "\uE7BA", Info = "\uE946", Page = "\uE8A5", Popup = "\uE8A7";
        public const string Tag = "\uE8EC";
        public const string Download = "\uE896";
        public const string Edit = "\uE70F";
        public const string Private = "\uE727"; // InPrivate (janela anônima)
        public const string Globe = "\uE774";
        public const string Back = "", Forward = "", Refresh = "", Stop = "",
            More = "", Shield = "", Add = "", Close = "";
    }

    /// <summary>
    /// Ícones desenhados à mão, no mesmo tamanho dos glifos do Windows (a fonte de ícones a 10 pt): todos ocupam a
    /// mesma caixa quadrada e têm o traço da mesma espessura, então ficam do mesmo tamanho lado a lado.
    /// </summary>
    static class DrawnIcon
    {
        static float Em(Control c) => Dpi.F(c, 10f * 96f / 72f);
        static float Stroke(Control c) => Math.Max(1f, Em(c) / 13f);

        /// <summary>Tela dividida: uma janela com a divisória no meio. half: 0 nada, 1 esquerda, 2 direita preenchida.</summary>
        public static void Split(Graphics g, Rectangle area, Color color, Control c, int half)
        {
            float e = Em(c), w = e, h = e * 0.8f, pen = Stroke(c);
            float x = area.X + (area.Width - w) / 2f, y = area.Y + (area.Height - h) / 2f;
            using (var p = new Pen(color, pen))
            using (var path = IconButton.Rounded(new RectangleF(x, y, w, h), e * 0.16f))
            {
                if (half > 0)
                {
                    var r = new RectangleF(half == 1 ? x + pen / 2 : x + w / 2f, y + pen / 2, w / 2f - pen / 2, h - pen);
                    using (var b = new SolidBrush(Color.FromArgb(100, color))) g.FillRectangle(b, r);
                }
                g.DrawPath(p, path);
                g.DrawLine(p, x + w / 2f, y, x + w / 2f, y + h);
            }
        }

        /// <summary>Modo leitura: óculos.</summary>
        public static void Glasses(Graphics g, Rectangle area, Color color, Control c)
        {
            // Mais largos que a caixa: baixinhos, com a mesma largura dos outros, pareceriam menores.
            float e = Em(c), r = e * 0.255f, cx = area.X + area.Width / 2f, cy = area.Y + area.Height / 2f + e * 0.08f;
            float off = e * 0.3f;
            using (var p = new Pen(color, Stroke(c)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawEllipse(p, cx - off - r, cy - r, 2 * r, 2 * r);
                g.DrawEllipse(p, cx + off - r, cy - r, 2 * r, 2 * r);
                // Ponte entre as lentes e as hastes subindo para os lados.
                float inner = off - r;
                g.DrawArc(p, cx - inner, cy - e * 0.09f, 2 * inner, e * 0.14f, 200, 140);
                g.DrawLine(p, cx - off - r, cy - e * 0.02f, cx - e * 0.6f, cy - e * 0.3f);
                g.DrawLine(p, cx + off + r, cy - e * 0.02f, cx + e * 0.6f, cy - e * 0.3f);
            }
        }
    }

    /// <summary>Escala da tela (150% no seu notebook). O Akauan usa a escala do sistema, lida uma vez.</summary>
    static class Dpi
    {
        static float _scale;
        static float Scale
        {
            get
            {
                if (_scale > 0) return _scale;
                try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) _scale = g.DpiX / 96f; } catch { _scale = 1f; }
                if (_scale <= 0) _scale = 1f;
                return _scale;
            }
        }
        public static int S(Control c, int px) => (int)Math.Round(px * Scale);
        public static float F(Control c, float px) => px * Scale;
    }

    /// <summary>Botão plano com ícone, desenhado à mão (leve e consistente nos dois temas).</summary>
    sealed class IconButton : Control
    {
        public Theme Theme;
        public string Glyph;
        public Color? GlyphColor;
        public Color? Back;
        /// <summary>
        /// Onde o botão aparece, quando a área de clique é maior que o desenho (o Voltar vai até a borda da
        /// janela: com ela maximizada, jogar o mouse no canto esquerdo e clicar acerta o botão).
        /// </summary>
        public Rectangle? Visual;
        /// <summary>Texto no lugar do ícone (o botão "PDF").</summary>
        public string Label;
        /// <summary>Imagem no lugar do símbolo (ícone de uma extensão), já no tamanho de desenho.</summary>
        public Image Picture;
        /// <summary>Contador no canto do ícone (o "12" dos bloqueadores), com as cores que a extensão escolheu.</summary>
        public string Badge = "";
        public Color? BadgeBack, BadgeInk;
        public Action<Graphics, Rectangle, Color> Draw; // ícone desenhado à mão (área, cor), no lugar do glifo
        /// <summary>
        /// Apagado e sem efeito ao clicar, mas ainda recebe o mouse (um botão Enabled = false não pode ser arrastado
        /// para outro lugar da barra).
        /// </summary>
        public bool Inactive { get => _inactive; set { if (_inactive != value) { _inactive = value; Invalidate(); } } }
        /// <summary>O clique que termina um arrasto não aciona o botão.</summary>
        public bool SwallowClick;
        bool _hover, _down, _inactive;
        bool On => Enabled && !_inactive;
        readonly ToolTip _tip;

        public IconButton(string glyph, string tooltip, ToolTip tip)
        {
            Glyph = glyph;
            _tip = tip;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Cursor = Cursors.Default;
            SetTip(tooltip);
        }

        public void SetTip(string t) => _tip.SetToolTip(this, t);

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; SwallowClick = false; Invalidate(); base.OnMouseDown(e); }
        protected override void OnClick(EventArgs e)
        {
            if (SwallowClick || _inactive) { SwallowClick = false; return; }
            if (e is MouseEventArgs me && me.Button != MouseButtons.Left) return; // botão direito abre o menu, não age
            base.OnClick(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Theme == null) return;
            var g = e.Graphics;
            g.Clear(Back ?? Theme.Toolbar);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var vis = Visual ?? ClientRectangle;
            if (On && (_hover || _down))
            {
                using (var b = new SolidBrush(_down ? ControlPaint.Dark(Theme.Hover, 0.05f) : Theme.Hover))
                using (var path = Rounded(new RectangleF(vis.X + 1, vis.Y + 1, vis.Width - 2, vis.Height - 2), Dpi.F(this, 6)))
                    g.FillPath(b, path);
            }
            var color = !On ? Theme.Muted : (GlyphColor ?? Theme.Text);
            if (Draw != null) { Draw(g, vis, color); return; }
            if (Picture != null)
            {
                int pw = Picture.Width, ph = Picture.Height;
                var dst = new Rectangle(vis.X + (vis.Width - pw) / 2, vis.Y + (vis.Height - ph) / 2, pw, ph);
                if (On) g.DrawImage(Picture, dst);
                else ControlPaint.DrawImageDisabled(g, Picture, dst.X, dst.Y, Theme.Toolbar);
                PaintBadge(g, vis);
                return;
            }
            if (!string.IsNullOrEmpty(Label))
            {
                TextRenderer.DrawText(g, Label, Fonts.Get("Segoe UI", 7.5f, FontStyle.Bold), vis, color,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                PaintBadge(g, vis);
                return;
            }
            var f = Fonts.Get(Theme.IconFont, 10f);
                TextRenderer.DrawText(g, Glyph, f, vis, color,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        void PaintBadge(Graphics g, Rectangle vis)
        {
            if (string.IsNullOrEmpty(Badge)) return;
            var text = Badge.Length > 4 ? Badge.Substring(0, 4) : Badge;
            var font = Fonts.Get("Segoe UI", 6.5f, FontStyle.Bold);
            const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            int h = Dpi.S(this, 12), w = Math.Max(h, TextRenderer.MeasureText(g, text, font, new Size(200, 50), flags).Width + Dpi.S(this, 5));
            var r = new Rectangle(vis.Right - w - Dpi.S(this, 1), vis.Bottom - h - Dpi.S(this, 3), w, h);
            var back = BadgeBack ?? Color.FromArgb(0x5f, 0x63, 0x68);
            using (var b = new SolidBrush(back)) using (var path = Rounded(r, Dpi.F(this, 3))) g.FillPath(b, path);
            // Sem cor de letra escolhida: a que dá para ler sobre o fundo.
            var ink = BadgeInk ?? (back.R * 0.299 + back.G * 0.587 + back.B * 0.114 > 160 ? Color.Black : Color.White);
            TextRenderer.DrawText(g, text, font, r, ink, flags);
        }

        public static GraphicsPath Rounded(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    /// <summary>Indicador à esquerda da barra: cadeado, "Não seguro", "Endereço suspeito".</summary>
    sealed class SiteChip : Control
    {
        public Theme Theme;
        public Color Back;
        public string Glyph = Pluma.Glyph.Info;
        public string Label = "";
        public Color Ink;
        bool _hover;

        public SiteChip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Cursor = Cursors.Hand;
        }

        public int PreferredWidth()
        {
            int w = Dpi.S(this, 30);
            if (!string.IsNullOrEmpty(Label))
                w += TextRenderer.MeasureText(Label, Fonts.Get("Segoe UI", 9f, FontStyle.Bold), new Size(int.MaxValue, 100), TextFormatFlags.NoPadding).Width + Dpi.S(this, 8);
            return w;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Theme == null) return;
            var g = e.Graphics;
            g.Clear(Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_hover)
                using (var b = new SolidBrush(Theme.Hover))
                using (var p = IconButton.Rounded(new RectangleF(1, 1, Width - 2, Height - 2), Height / 2f - 1))
                    g.FillPath(b, p);
            int icon = Dpi.S(this, 30);
            var f = Fonts.Get(Theme.IconFont, 9.5f);
                TextRenderer.DrawText(g, Glyph, f, new Rectangle(0, 0, icon, Height), Ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (!string.IsNullOrEmpty(Label))
                TextRenderer.DrawText(g, Label, Fonts.Get("Segoe UI", 9f, FontStyle.Bold), new Rectangle(icon - Dpi.S(this, 4), 0, Width - icon, Height), Ink,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>
    /// Caixa da barra de endereço que, ao copiar o endereço inteiro, copia a versão sem rastreio
    /// (utm_, fbclid...), como o "copiar link sem rastreio" do Safari. Copiar só um pedaço não muda nada.
    /// </summary>
    sealed class CleanCopyTextBox : TextBox
    {
        const int WM_COPY = 0x0301;
        public Func<string, string> CleanForCopy;

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Ctrl+C e Ctrl+Insert passam pelo mesmo caminho do "Copiar" do menu.
            if ((keyData == (Keys.Control | Keys.C) || keyData == (Keys.Control | Keys.Insert)) && TryCopyClean()) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        bool TryCopyClean()
        {
            if (CleanForCopy == null || TextLength == 0 || SelectionLength != TextLength) return false;
            string clean = null;
            try { clean = CleanForCopy(Text); } catch { }
            if (clean == null) return false;
            try { Clipboard.SetText(clean); } catch { }
            return true;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_COPY && TryCopyClean()) return; // "Copiar" do menu do clique direito
            base.WndProc(ref m);
        }
    }

    /// <summary>Barra de endereço: indicador do site, caixa de texto, aviso de pop-up e estrela.</summary>
    sealed class AddressBox : Control
    {
        public readonly TextBox Box = new CleanCopyTextBox();
        public readonly IconButton Star, Popup, Shop, Translate;
        public readonly SiteChip Chip = new SiteChip();
        public Theme Theme;

        public AddressBox(ToolTip tip)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Box.BorderStyle = BorderStyle.None;
            Box.Font = Fonts.Get("Segoe UI", 11f);
            // Tudo precisa existir antes: adicionar controles já dispara o cálculo de layout.
            Star = new IconButton(Glyph.Star, L.T("Adicionar aos favoritos (Ctrl+D)"), tip);
            Popup = new IconButton(Glyph.Popup, L.T("Pop-up bloqueado"), tip) { Visible = false };
            Shop = new IconButton(Glyph.Tag, L.T("Comparar preço e procurar cupom"), tip) { Visible = false };
            Controls.Add(Chip);
            Controls.Add(Shop);
            Translate = new IconButton(Glyph.Globe, L.T("Traduzir página para o português"), tip) { Visible = false };
            Controls.Add(Translate);
            Controls.Add(Box);
            Controls.Add(Popup);
            Controls.Add(Star);
            Box.GotFocus += (s, e) => { ApplyColors(); BeginInvoke((Action)(() => Box.SelectAll())); };
            Box.LostFocus += (s, e) => ApplyColors();
            Box.MouseUp += (s, e) => { if (Box.SelectionLength == 0 && _selectOnClick) Box.SelectAll(); _selectOnClick = false; };
            Box.MouseDown += (s, e) => { _selectOnClick = !Box.Focused; };
        }
        bool _selectOnClick;

        public void ApplyColors()
        {
            if (Theme == null) return;
            Box.BackColor = Box.Focused ? Theme.AddressFocus : Theme.Address;
            Box.ForeColor = Theme.Text;
            foreach (var b in new[] { Star, Popup, Shop, Translate }) { b.Theme = Theme; b.Back = Box.BackColor; b.Invalidate(); }
            Chip.Theme = Theme;
            Chip.Back = Box.BackColor;
            Chip.Invalidate();
            Invalidate();
        }

        public void SetChip(string glyph, string label, Color ink)
        {
            Chip.Glyph = glyph;
            Chip.Label = label ?? "";
            Chip.Ink = ink;
            PerformLayout();
            Chip.Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Star == null || Popup == null || Shop == null || Translate == null || Chip == null || Box == null) return;
            int btn = Dpi.S(this, 30), bh = Dpi.S(this, 26), gap = Dpi.S(this, 2);
            int y = (Height - bh) / 2;
            if (Chip.Visible) Chip.SetBounds(Dpi.S(this, 4), y, Chip.PreferredWidth(), bh);
            int right = Width - Dpi.S(this, 4);
            Star.SetBounds(right - btn, y, btn, bh);
            right -= btn + gap;
            if (Translate.Visible) { Translate.SetBounds(right - btn, y, btn, bh); right -= btn + gap; }
            if (Shop.Visible) { Shop.SetBounds(right - btn, y, btn, bh); right -= btn + gap; }
            if (Popup.Visible) { Popup.SetBounds(right - btn, y, btn, bh); right -= btn + gap; }
            int x = Chip.Visible ? Chip.Right + Dpi.S(this, 4) : Dpi.S(this, 14);
            Box.Location = new Point(x, (Height - Box.Height) / 2);
            Box.Width = Math.Max(10, right - x - Dpi.S(this, 4));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Theme == null) return;
            var g = e.Graphics;
            g.Clear(Theme.Toolbar);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = IconButton.Rounded(r, Height / 2f - 1))
            {
                using (var b = new SolidBrush(Box.Focused ? Theme.AddressFocus : Theme.Address)) g.FillPath(b, path);
                if (Box.Focused) using (var p = new Pen(Theme.Accent, Dpi.F(this, 1.5f))) g.DrawPath(p, path);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e) { Box.Focus(); base.OnMouseDown(e); }
    }

    /// <summary>Barra de abas nativa (sem processo de renderização extra, ao contrário do Edge).</summary>
    sealed class TabStrip : Control
    {
        public Theme Theme;
        public List<BrowserTab> Tabs;
        public BrowserTab Active;
        public event Action<BrowserTab> TabClicked;
        public event Action<BrowserTab> TabCloseClicked;
        public event Action<BrowserTab, Point> TabRightClicked; // clique direito (ponto na tela)
        public Func<BrowserTab, bool> Paired;       // a aba faz parte da tela dividida?
        public event Action NewTabClicked;
        public event Action TabsReordered;          // a ordem das abas mudou (arrastar)

        // A faixa das abas também é a barra de título da janela (como no Edge).
        public Func<bool> Maximized;                // a janela está maximizada?
        public Func<int> TopResizeBand;             // faixa no topo que redimensiona a janela (0 quando maximizada)
        public bool WindowActive = true;
        public enum Part { None, Tab, TabClose, Plus, Min, Max, Close, Caption, ResizeTop }
        bool _hoverMin, _hoverMax, _hoverWinClose, _pressMax;

        int _hoverIndex = -1;
        // Arrastar abas: a aba segue o mouse e as outras abrem espaço, como no Edge.
        BrowserTab _pressTab;
        Point _pressAt;
        int _grabOffset, _dragX;
        bool _dragging;
        public bool IsDragging => _dragging;
        bool _hoverClose, _hoverPlus;
        readonly ToolTip _tip = new ToolTip { InitialDelay = 700 };
        string _tipText;

        public TabStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            // Arrastando uma imagem ou arquivo (de uma página ou do computador): parar sobre uma aba abre essa aba,
            // como no Edge. Assim dá para levar a imagem até o WhatsApp Web aberto em outra aba e soltar lá.
            AllowDrop = true;
            _dragHover.Tick += (s, e) =>
            {
                _dragHover.Stop();
                var t = _dragHoverTab;
                if (t != null && t != Active && Tabs != null && Tabs.Contains(t)) TabClicked?.Invoke(t);
            };
        }

        readonly Timer _dragHover = new Timer { Interval = 500 };

        /// <summary>Janela anônima fechando: a faixa de abas libera a dica e o temporizador do arraste.</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _tip.Dispose(); } catch { }
                try { _dragHover.Stop(); _dragHover.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
        BrowserTab _dragHoverTab;

        protected override void OnDragEnter(DragEventArgs e) { OnDragOver(e); base.OnDragEnter(e); }

        protected override void OnDragOver(DragEventArgs e)
        {
            e.Effect = DragDropEffects.None; // solta-se na página, não na faixa de abas
            int h = HitTab(PointToClient(new Point(e.X, e.Y)));
            var tab = h >= 0 && Tabs != null ? Tabs[h] : null;
            if (tab != _dragHoverTab)
            {
                _dragHoverTab = tab;
                _dragHover.Stop();
                if (tab != null && tab != Active) _dragHover.Start();
            }
            base.OnDragOver(e);
        }

        protected override void OnDragLeave(EventArgs e) { _dragHover.Stop(); _dragHoverTab = null; base.OnDragLeave(e); }

        protected override void OnDragDrop(DragEventArgs e) { _dragHover.Stop(); _dragHoverTab = null; base.OnDragDrop(e); }

        int TabWidth()
        {
            int n = Math.Max(1, Tabs?.Count ?? 1);
            // Sobra sempre um espaço livre antes dos botões da janela, para poder arrastá-la.
            int avail = Width - Dpi.S(this, 8) - PlusSize - Dpi.S(this, 8) - 3 * CaptionW - Dpi.S(this, 40);
            return Math.Max(Dpi.S(this, 44), Math.Min(Dpi.S(this, 230), avail / n));
        }
        int PlusSize => Dpi.S(this, 30);
        int CaptionW => Dpi.S(this, 46);

        /// <summary>Botões da janela: 0 minimizar, 1 maximizar/restaurar, 2 fechar.</summary>
        Rectangle CaptionRect(int k) => new Rectangle(Width - (3 - k) * CaptionW, 0, CaptionW, Height);

        /// <summary>O que está no ponto p (usado pelo mouse e pelo Windows, para saber onde arrastar a janela).</summary>
        public Part HitPart(Point p)
        {
            if (!ClientRectangle.Contains(p)) return Part.None;
            int band = TopResizeBand?.Invoke() ?? 0;
            if (band > 0 && p.Y < band) return Part.ResizeTop;
            if (CaptionRect(2).Contains(p)) return Part.Close;
            if (CaptionRect(1).Contains(p)) return Part.Max;
            if (CaptionRect(0).Contains(p)) return Part.Min;
            int h = HitTab(p);
            if (h >= 0)
            {
                var r = TabRect(h);
                return ShowClose(h, r) && CloseRect(r).Contains(p) ? Part.TabClose : Part.Tab;
            }
            if (HitPlus(p)) return Part.Plus;
            return Part.Caption;
        }

        /// <summary>Estado do botão maximizar, que o Windows controla (para o menu de layouts do Windows 11).</summary>
        public void SetMaxState(bool hover, bool pressed)
        {
            if (hover == _hoverMax && pressed == _pressMax) return;
            _hoverMax = hover; _pressMax = pressed;
            Invalidate(CaptionRect(1));
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84, HTCLIENT = 1, HTTRANSPARENT = -1;
            if (m.Msg == WM_NCHITTEST && !_dragging)
            {
                base.WndProc(ref m);
                if (m.Result.ToInt64() != HTCLIENT) return;
                long lp = m.LParam.ToInt64();
                var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                var part = HitPart(p);
                // Espaço vazio, borda de cima e maximizar: quem responde é a janela (arrastar, redimensionar, layouts).
                if (part == Part.Caption || part == Part.ResizeTop || part == Part.Max) m.Result = (IntPtr)HTTRANSPARENT;
                return;
            }
            base.WndProc(ref m);
        }

        void DrawCaptionButtons(Graphics g)
        {
            bool max = Maximized?.Invoke() ?? false;
            var color = WindowActive ? Theme.Text : Theme.SubText;
            var f = Fonts.Get(Theme.IconFont, 7.5f);
            {
                for (int k = 0; k < 3; k++)
                {
                    var r = CaptionRect(k);
                    bool hover = k == 0 ? _hoverMin : k == 1 ? _hoverMax : _hoverWinClose;
                    var fg = color;
                    if (hover && k == 2)
                    {
                        using (var b = new SolidBrush(Color.FromArgb(0xc4, 0x2b, 0x1c))) g.FillRectangle(b, r);
                        fg = Color.White;
                    }
                    else if (hover || (k == 1 && _pressMax))
                        using (var b = new SolidBrush(_pressMax && k == 1 ? Theme.Border : Theme.Hover)) g.FillRectangle(b, r);
                    string glyph = k == 0 ? Glyph.Minimize : k == 1 ? (max ? Glyph.Restore : Glyph.Maximize) : Glyph.WinClose;
                    TextRenderer.DrawText(g, glyph, f, r, fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
        }
        int Top0 => Dpi.S(this, 6);

        Rectangle TabRect(int i)
        {
            int w = TabWidth();
            return new Rectangle(Dpi.S(this, 6) + i * w, Top0, w, Height - Top0);
        }

        Rectangle CloseRect(Rectangle tab)
        {
            int s = Dpi.S(this, 20);
            return new Rectangle(tab.Right - s - Dpi.S(this, 8), tab.Top + (tab.Height - s) / 2, s, s);
        }

        Rectangle PlusRect()
        {
            int n = Tabs?.Count ?? 0;
            var last = n > 0 ? TabRect(n - 1) : new Rectangle(Dpi.S(this, 6), Top0, 0, Height - Top0);
            return new Rectangle(last.Right + Dpi.S(this, 4), Top0 + (Height - Top0 - PlusSize) / 2, PlusSize, PlusSize);
        }

        bool ShowClose(int i, Rectangle r) => r.Width >= Dpi.S(this, 80) || (Tabs[i] == Active && r.Width >= Dpi.S(this, 44));

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Theme == null) return;
            var g = e.Graphics;
            g.Clear(Theme.Strip);
            if (Tabs == null) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var font = Fonts.Get("Segoe UI", 9f);
            var icon = Fonts.Get(Theme.IconFont, 7f);
            {
                // Só o que está na área a redesenhar: o ícone girando de uma aba, ou a aba sob o mouse, não
                // redesenha (nem mede texto de) todas as outras.
                var clip = e.ClipRectangle;
                int dragIndex = _dragging ? Tabs.IndexOf(_pressTab) : -1;
                for (int i = 0; i < Tabs.Count; i++)
                {
                    if (i == dragIndex) continue;
                    var r = TabRect(i);
                    var area = r; area.Inflate(Dpi.S(this, 2), 0);
                    if (!clip.IntersectsWith(area)) continue;
                    DrawTab(g, i, r, font, icon, false);
                }
                if (dragIndex >= 0)
                {
                    var r0 = TabRect(dragIndex);
                    DrawTab(g, dragIndex, new Rectangle(_dragX, r0.Y, r0.Width, r0.Height), font, icon, true);
                }

                if (clip.Right > Width - 3 * CaptionW)
                {
                    g.SmoothingMode = SmoothingMode.None;
                    DrawCaptionButtons(g);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                }

                var pr = PlusRect();
                if (_hoverPlus)
                    using (var b = new SolidBrush(Theme.Hover)) g.FillEllipse(b, pr);
                var pf = Fonts.Get(Theme.IconFont, 9f);
                    TextRenderer.DrawText(g, Glyph.Add, pf, pr, Theme.Text,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }


        void DrawTab(Graphics g, int i, Rectangle r, Font font, Font icon, bool lifted)
        {
            var t = Tabs[i];
            bool active = t == Active || lifted;
            if (active || (!_dragging && i == _hoverIndex))
            {
                var rr = new RectangleF(r.X + 1, r.Y, r.Width - 2, r.Height + 8);
                using (var path = IconButton.Rounded(rr, Dpi.F(this, 8)))
                using (var b = new SolidBrush(active ? Theme.Toolbar : Theme.Hover))
                    g.FillPath(b, path);
            }
            else if (!_dragging && i + 1 < Tabs.Count && Tabs[i + 1] != Active && i + 1 != _hoverIndex)
            {
                using (var p = new Pen(Theme.Border))
                    g.DrawLine(p, r.Right - 1, r.Top + Dpi.S(this, 9), r.Right - 1, r.Bottom - Dpi.S(this, 9));
            }

            // Tela dividida: as duas abas do par ganham um traço colorido em cima.
            if (Paired != null && Paired(t))
                using (var b = new SolidBrush(Theme.Accent))
                    g.FillRectangle(b, r.X + Dpi.S(this, 10), r.Y + Dpi.S(this, 3), Math.Max(0, r.Width - Dpi.S(this, 20)), Dpi.S(this, 2));

            int x = r.X + Dpi.S(this, 12);
            int iconSize = Dpi.S(this, 16);
            var iconRect = new Rectangle(x, r.Y + (r.Height - iconSize) / 2, iconSize, iconSize);
            if (t.Loading)
            {
                using (var p = new Pen(Theme.Accent, Dpi.F(this, 2f)))
                    g.DrawArc(p, iconRect.X + 2, iconRect.Y + 2, iconRect.Width - 4, iconRect.Height - 4,
                        (Environment.TickCount / 3) % 360, 270);
            }
            else if (t.Favicon != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(t.Favicon, iconRect);
            }
            else
            {
                using (var b = new SolidBrush(Theme.Muted))
                    g.FillEllipse(b, iconRect.X + 3, iconRect.Y + 3, iconRect.Width - 6, iconRect.Height - 6);
            }
            // Aba de outra conta: bolinha colorida com o número, no canto do ícone.
            if (t.Account != null && t.Account != BrowserTab.PdfAccount)
            {
                int d = Dpi.S(this, 11);
                var br = new Rectangle(iconRect.Right - d + Dpi.S(this, 4), iconRect.Bottom - d + Dpi.S(this, 3), d, d);
                using (var b = new SolidBrush(BrowserTab.AccountColor(t.Account))) g.FillEllipse(b, br);
                // (Fonte do cache, compartilhada: nunca dentro de using, senão a próxima pintura usaria uma fonte já liberada.)
                TextRenderer.DrawText(g, t.Account, Fonts.Get("Segoe UI", 6.5f, FontStyle.Bold), br, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
            x = iconRect.Right + Dpi.S(this, 8);

            bool showClose = ShowClose(i, r);
            var cr = CloseRect(r);
            int textRight = showClose ? cr.Left - Dpi.S(this, 4) : r.Right - Dpi.S(this, 8);
            if (r.Width >= Dpi.S(this, 60))
            {
                var textRect = new Rectangle(x, r.Y, Math.Max(0, textRight - x), r.Height);
                var color = t.IsSleeping ? Theme.SubText : Theme.Text;
                TextRenderer.DrawText(g, t.DisplayTitle, font, textRect, color,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
            if (showClose)
            {
                if (!_dragging && i == _hoverIndex && _hoverClose)
                    using (var b = new SolidBrush(Theme.Dark ? Color.FromArgb(0x55, 0x55, 0x58) : Color.FromArgb(0xcc, 0xcc, 0xd2)))
                        g.FillEllipse(b, cr);
                TextRenderer.DrawText(g, Glyph.Close, icon, cr, Theme.SubText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        // A aba e as linhas divisórias dos lados (que dependem de qual aba está em destaque).
        void InvalidateTab(int i)
        {
            if (Tabs == null || i < 0 || i >= Tabs.Count) return;
            var r = TabRect(i);
            r.Inflate(Dpi.S(this, 2), 0);
            Invalidate(r);
        }

        /// <summary>Redesenha só os ícones de carregamento (bem mais barato que a faixa toda).</summary>
        /// <summary>Redesenha só a aba indicada (título ou ícone novo), e não a faixa inteira.</summary>
        public void InvalidateTab(BrowserTab t)
        {
            int i = Tabs?.IndexOf(t) ?? -1;
            if (i < 0) { Invalidate(); return; }
            Invalidate(TabRect(i));
        }

        public void InvalidateSpinners()
        {
            if (Tabs == null) return;
            int size = Dpi.S(this, 16) + 2;
            for (int i = 0; i < Tabs.Count; i++)
            {
                if (!Tabs[i].Loading) continue;
                var r = TabRect(i);
                Invalidate(new Rectangle(r.X + Dpi.S(this, 12) - 1, r.Y + (r.Height - size) / 2, size, size));
            }
        }

        // A área de clique de cada aba vai até o topo da janela (como no Edge): com a janela
        // maximizada, basta jogar o mouse para cima e clicar. Com a janela restaurada, a faixa
        // fina do topo continua sendo a borda de redimensionar (HitPart confere isso antes).
        int HitTab(Point p)
        {
            if (Tabs == null || p.Y < 0 || p.Y >= Height) return -1;
            // Margem à esquerda da primeira aba (até a borda da janela): conta como a primeira aba. Com a janela
            // maximizada, mouse no canto superior esquerdo + clique = primeira aba.
            if (Tabs.Count > 0 && p.X >= 0 && p.X < TabRect(0).Left) return 0;
            for (int i = 0; i < Tabs.Count; i++)
            {
                var r = TabRect(i);
                if (p.X >= r.Left && p.X < r.Right) return i;
            }
            return -1;
        }

        bool HitPlus(Point p)
        {
            var r = PlusRect();
            return p.X >= r.Left && p.X < r.Right && p.Y >= 0 && p.Y < r.Bottom;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_pressTab != null && (e.Button & MouseButtons.Left) != 0)
            {
                if (!_dragging && Math.Abs(e.X - _pressAt.X) >= SystemInformation.DragSize.Width)
                {
                    _dragging = true;
                    Capture = true;
                    _tip.Hide(this);
                    _hoverIndex = -1;
                }
                if (_dragging) { DragTo(e.X); return; }
            }
            int h = HitTab(e.Location);
            bool hc = h >= 0 && ShowClose(h, TabRect(h)) && CloseRect(TabRect(h)).Contains(e.Location);
            bool hp = HitPlus(e.Location);
            var part = HitPart(e.Location);
            bool hmin = part == Part.Min, hwc = part == Part.Close;
            if (h != _hoverIndex || hc != _hoverClose || hp != _hoverPlus || hmin != _hoverMin || hwc != _hoverWinClose)
            {
                // Redesenha só o que mudou (a aba que perdeu e a que ganhou o destaque, e os botões),
                // em vez da faixa inteira.
                if (h != _hoverIndex) { InvalidateTab(_hoverIndex); InvalidateTab(h); }
                else if (hc != _hoverClose) InvalidateTab(h);
                if (hp != _hoverPlus) Invalidate(PlusRect());
                if (hmin != _hoverMin) Invalidate(CaptionRect(0));
                if (hwc != _hoverWinClose) Invalidate(CaptionRect(2));
                _hoverIndex = h; _hoverClose = hc; _hoverPlus = hp; _hoverMin = hmin; _hoverWinClose = hwc;
                var tip = h >= 0 ? Tabs[h].DisplayTitle : hp ? L.T("Nova aba (Ctrl+T)") : hmin ? L.T("Minimizar") : hwc ? L.T("Fechar") : null;
                if (tip != _tipText) { _tipText = tip; _tip.SetToolTip(this, tip); }
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverIndex = -1; _hoverClose = false; _hoverPlus = false; _hoverMin = false; _hoverWinClose = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int h = HitTab(e.Location);
            if (e.Button == MouseButtons.Left && h >= 0)
            {
                var r = TabRect(h);
                if (!(ShowClose(h, r) && CloseRect(r).Contains(e.Location)))
                {
                    _pressTab = Tabs[h];
                    _pressAt = e.Location;
                    _grabOffset = e.X - r.X;
                    TabClicked?.Invoke(Tabs[h]);
                }
            }
            base.OnMouseDown(e);
        }

        /// <summary>Move a aba arrastada para a posição sob o mouse; as outras se reorganizam na hora.</summary>
        void DragTo(int mouseX)
        {
            int cur = Tabs?.IndexOf(_pressTab) ?? -1;
            if (cur < 0) { EndDrag(false); return; } // a aba foi fechada no meio do arraste
            int w = TabWidth();
            int left = TabRect(0).X, right = TabRect(Tabs.Count - 1).X;
            _dragX = Math.Max(left, Math.Min(right, mouseX - _grabOffset));
            int target = Math.Max(0, Math.Min(Tabs.Count - 1, (int)Math.Round((_dragX - left) / (double)w)));
            if (target != cur)
            {
                Tabs.RemoveAt(cur);
                Tabs.Insert(target, _pressTab);
            }
            Invalidate();
        }

        void EndDrag(bool commit)
        {
            bool was = _dragging;
            _dragging = false;
            _pressTab = null;
            if (Capture) Capture = false;
            if (was)
            {
                Invalidate();
                if (commit) TabsReordered?.Invoke();
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            // Perdeu o mouse (Alt+Tab, janela que surgiu): a aba fica onde estava no momento.
            if (_dragging && !Capture) EndDrag(true);
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _pressTab != null)
            {
                bool dragged = _dragging;
                EndDrag(true);
                if (dragged) { base.OnMouseUp(e); return; }
            }
            if (e.Button == MouseButtons.Left)
            {
                var part = HitPart(e.Location);
                if (part == Part.Min) { var f = FindForm(); if (f != null) f.WindowState = FormWindowState.Minimized; base.OnMouseUp(e); return; }
                if (part == Part.Close) { FindForm()?.Close(); base.OnMouseUp(e); return; }
            }
            int h = HitTab(e.Location);
            if (h >= 0)
            {
                var r = TabRect(h);
                if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && ShowClose(h, r) && CloseRect(r).Contains(e.Location)))
                    TabCloseClicked?.Invoke(Tabs[h]);
                else if (e.Button == MouseButtons.Right)
                    TabRightClicked?.Invoke(Tabs[h], PointToScreen(e.Location));
            }
            else if (e.Button == MouseButtons.Left && HitPlus(e.Location)) NewTabClicked?.Invoke();
            base.OnMouseUp(e);
        }
    }

    /// <summary>Cores do menu em tema escuro.</summary>
    sealed class MenuColors : ProfessionalColorTable
    {
        readonly Theme _t;
        public MenuColors(Theme t) { _t = t; UseSystemColors = false; }
        public override Color ToolStripDropDownBackground => _t.Toolbar;
        public override Color ImageMarginGradientBegin => _t.Toolbar;
        public override Color ImageMarginGradientMiddle => _t.Toolbar;
        public override Color ImageMarginGradientEnd => _t.Toolbar;
        public override Color MenuItemSelected => _t.Hover;
        public override Color MenuItemSelectedGradientBegin => _t.Hover;
        public override Color MenuItemSelectedGradientEnd => _t.Hover;
        public override Color MenuItemBorder => _t.Hover;
        public override Color MenuBorder => _t.Border;
        public override Color SeparatorDark => _t.Border;
        public override Color SeparatorLight => _t.Toolbar;
        public override Color CheckBackground => _t.Hover;
        public override Color CheckSelectedBackground => _t.Hover;
        public override Color CheckPressedBackground => _t.Hover;
    }
}
