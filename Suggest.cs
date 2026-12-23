// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pluma
{
    /// <summary>Sugestões de pesquisa do buscador (as frases que aparecem enquanto você digita).</summary>
    static class SearchSuggest
    {
        // Sem cookies: o buscador não liga o que você digita aqui (nem o que digita na anônima) ao resto da navegação.
        static readonly HttpClient Http = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 256 * 1024 };

        static SearchSuggest()
        {
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Akauan/1.1");
        }

        static string Endpoint(string engine, string q)
        {
            var e = Uri.EscapeDataString(q);
            switch (engine)
            {
                case "bing": return "https://api.bing.com/osjson.aspx?query=" + e;
                case "duckduckgo": return "https://duckduckgo.com/ac/?type=list&q=" + e;
                default: return "https://suggestqueries.google.com/complete/search?client=firefox&hl=" + (L.Pt ? "pt-BR" : "en") + "&ie=utf-8&oe=utf-8&q=" + e;
            }
        }

        /// <summary>Resposta no formato OpenSearch: ["consulta", ["sugestão 1", "sugestão 2", ...]].</summary>
        public static async Task<List<string>> FetchAsync(string engine, string q, CancellationToken ct)
        {
            var list = new List<string>();
            try
            {
                using (var resp = await Http.GetAsync(Endpoint(engine, q), ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return list;
                    var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    list = Parse(Encoding.UTF8.GetString(bytes));
                }
            }
            catch { }
            return list;
        }

        public static List<string> Parse(string json)
        {
            var list = new List<string>();
            try
            {
                if (Json.S.DeserializeObject(json) is object[] arr && arr.Length >= 2 && arr[1] is object[] items)
                    foreach (var it in items)
                        if (it is string s && s.Length > 0 && s.Length < 200) list.Add(s);
            }
            catch { }
            return list;
        }

        /// <summary>Endereços (inclusive de intranet) não são enviados ao buscador.</summary>
        public static bool ShouldQuery(string text)
        {
            var t = (text ?? "").Trim();
            if (t.Length < 2 || t.Length > 120) return false;
            if (t.IndexOf("://", StringComparison.Ordinal) >= 0) return false;
            if (t.IndexOf(' ') < 0 && (t.IndexOf('.') > 0 || t.IndexOf('/') >= 0 || t.IndexOf(':') > 0)) return false;
            return true;
        }
    }

    /// <summary>
    /// Lista de sugestões sob a barra de endereço. Janela nativa que não rouba o foco:
    /// você continua digitando enquanto ela se atualiza.
    /// </summary>
    sealed class SuggestPopup : Form
    {
        public Theme Theme;
        public readonly List<Suggestion> Items = new List<Suggestion>();
        public int Selected = -1;
        public event Action<Suggestion, bool> Chosen; // (item, abrir em nova aba)
        int _hover = -1;

        public SuggestPopup()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80, CS_DROPSHADOW = 0x20000;
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                cp.ClassStyle |= CS_DROPSHADOW;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }

        int RowHeight => Dpi.S(this, 38);
        int Pad => Dpi.S(this, 6);

        public void ShowUnder(Control anchor)
        {
            if (IsDisposed) return;
            if (Items.Count == 0) { HideList(); return; }
            var p = anchor.PointToScreen(new Point(0, anchor.Height + Dpi.S(this, 4)));
            var size = new Size(anchor.Width, Items.Count * RowHeight + Pad * 2);
            Bounds = new Rectangle(p, size);
            if (!Visible) Show(anchor.FindForm());
            Invalidate();
        }

        public void HideList()
        {
            Selected = -1;
            _hover = -1;
            if (Visible) Hide();
        }

        /// <summary>Setas para cima/baixo. Passar do fim volta ao texto digitado (nenhum item marcado).</summary>
        public void StepSelection(int dir)
        {
            if (Items.Count == 0) return;
            if (dir > 0) Selected = Selected + 1 >= Items.Count ? -1 : Selected + 1;
            else Selected = Selected - 1 < -1 ? Items.Count - 1 : Selected - 1;
            Invalidate();
        }

        public Suggestion Current => Selected >= 0 && Selected < Items.Count ? Items[Selected] : null;

        int RowAt(Point p)
        {
            int i = (p.Y - Pad) / RowHeight;
            return p.Y < Pad || i < 0 || i >= Items.Count ? -1 : i;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int r = RowAt(e.Location);
            if (r != _hover) { _hover = r; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            int r = RowAt(e.Location);
            if (r >= 0 && (e.Button == MouseButtons.Left || e.Button == MouseButtons.Middle))
                Chosen?.Invoke(Items[r], e.Button == MouseButtons.Middle || (ModifierKeys & Keys.Control) != 0);
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Theme == null) return;
            var g = e.Graphics;
            g.Clear(Theme.AddressFocus);
            using (var border = new Pen(Theme.Border)) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var font = Fonts.Get("Segoe UI", 10f);
            var small = Fonts.Get("Segoe UI", 8.5f);
            var icons = Fonts.Get(Theme.IconFont, 10f);
            {
                for (int i = 0; i < Items.Count; i++)
                {
                    var it = Items[i];
                    var r = new Rectangle(Pad, Pad + i * RowHeight, Width - Pad * 2, RowHeight);
                    if (i == Selected || i == _hover)
                        using (var b = new SolidBrush(i == Selected ? Theme.Hover : Color.FromArgb(Theme.Dark ? 0x30 : 0xf0, Theme.Hover)))
                        using (var path = IconButton.Rounded(r, Dpi.F(this, 6)))
                            g.FillPath(b, path);
                    var glyph = it.Kind == Suggestion.Kinds.Search ? "" : it.Kind == Suggestion.Kinds.Favorite ? "" : "";
                    var iconRect = new Rectangle(r.X + Dpi.S(this, 8), r.Y, Dpi.S(this, 24), r.Height);
                    TextRenderer.DrawText(g, glyph, icons, iconRect, it.Kind == Suggestion.Kinds.Favorite ? Theme.Accent : Theme.SubText,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    int x = iconRect.Right + Dpi.S(this, 10);
                    var main = it.Text ?? "";
                    var mainSize = TextRenderer.MeasureText(g, main, font, new Size(int.MaxValue, r.Height), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                    int mainW = Math.Min(mainSize.Width, (r.Right - x) * 6 / 10);
                    if (string.IsNullOrEmpty(it.Sub)) mainW = r.Right - x - Dpi.S(this, 8);
                    TextRenderer.DrawText(g, main, font, new Rectangle(x, r.Y, mainW, r.Height), Theme.Text,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                    if (!string.IsNullOrEmpty(it.Sub))
                    {
                        int sx = x + mainW + Dpi.S(this, 10);
                        TextRenderer.DrawText(g, History.KeyOf(it.Sub), small, new Rectangle(sx, r.Y, Math.Max(0, r.Right - sx - Dpi.S(this, 8)), r.Height),
                            Theme.Accent, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                    }
                }
            }
        }
    }
}
