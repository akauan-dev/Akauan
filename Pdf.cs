// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace Pluma
{
    /// <summary>
    /// Salvar a página em PDF (botão "PDF" na barra e "Salvar página em PDF" no botão direito). Quem gera o
    /// arquivo é o próprio motor, com a mesma função do "Imprimir > Salvar como PDF", sem a janela de impressão.
    /// Nada roda antes do clique.
    /// </summary>
    static class PdfSaver
    {
        /// <summary>Nome do arquivo a partir do título da página (ou do site), sem caracteres que o Windows recusa.</summary>
        public static string FileName(string title, string url)
        {
            var name = (title ?? "").Trim();
            if (name.Length == 0) name = Url.SiteKey(Url.Host(url ?? ""));
            if (name.Length == 0) name = L.T("página");
            const string bad = "\\/:*?\"<>|"; // os que o Windows recusa em nomes de arquivo
            var sb = new StringBuilder(name.Length);
            foreach (var c in name) sb.Append(bad.IndexOf(c) >= 0 || char.IsControl(c) ? ' ' : c);
            name = string.Join(" ", sb.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.');
            if (name.Length > 120) name = name.Substring(0, 120).TrimEnd(' ', '.');
            if (name.Length == 0) name = L.T("página");
            // Nomes reservados do Windows (CON, PRN, AUX, NUL, COM1...).
            var upper = name.ToUpperInvariant();
            if (upper == "CON" || upper == "PRN" || upper == "AUX" || upper == "NUL" ||
                ((upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal)) && upper.Length == 4 && char.IsDigit(upper[3])))
                name = "_" + name;
            return name + ".pdf";
        }

        /// <summary>Caminho livre na pasta: "nome.pdf", "nome (2).pdf", "nome (3).pdf"...</summary>
        public static string Unique(string folder, string file)
        {
            var path = Path.Combine(folder, file);
            if (!File.Exists(path)) return path;
            var stem = Path.GetFileNameWithoutExtension(file);
            for (int i = 2; i < 1000; i++)
            {
                path = Path.Combine(folder, stem + " (" + i + ").pdf");
                if (!File.Exists(path)) return path;
            }
            return Path.Combine(folder, stem + " " + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".pdf");
        }

        public static string Downloads()
        {
            try
            {
                var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                if (Directory.Exists(d)) return d;
            }
            catch { }
            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        public static void Open(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("Abrir PDF: " + ex.Message); }
        }

        public static void ShowInFolder(string path)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("Abrir pasta do PDF: " + ex.Message); }
        }
    }

    /// <summary>
    /// Aviso discreto logo acima da página (texto e até três ações), que some sozinho depois de alguns segundos.
    /// A página encolhe para dar lugar a ele, não fica coberta.
    /// </summary>
    sealed class NoticeBar : Panel
    {
        readonly Label _text = new Label { AutoSize = true, Margin = Padding.Empty };
        readonly LinkLabel[] _links = new LinkLabel[3];
        readonly Action[] _actions = new Action[3];
        readonly Timer _hide = new Timer();
        Theme _theme;

        public NoticeBar()
        {
            Dock = DockStyle.Top;
            Visible = false;
            _text.Font = Fonts.Get("Segoe UI", 9.5f);
            Controls.Add(_text);
            for (int i = 0; i < _links.Length; i++)
            {
                int k = i;
                _links[i] = new LinkLabel { AutoSize = true, Visible = false, Font = Fonts.Get("Segoe UI", 9.5f, i == 0 ? FontStyle.Bold : FontStyle.Regular) };
                _links[i].LinkClicked += (s, e) => { var a = _actions[k]; Visible = false; _hide.Stop(); a?.Invoke(); };
                Controls.Add(_links[i]);
            }
            _hide.Tick += (s, e) => { _hide.Stop(); Visible = false; };
            Resize += (s, e) => Relayout();
        }

        public void ApplyTheme(Theme t)
        {
            _theme = t;
            BackColor = t.Dark ? Color.FromArgb(0x1f, 0x33, 0x4d) : Color.FromArgb(0xe8, 0xf1, 0xfd);
            _text.ForeColor = t.Text;
            foreach (var l in _links)
            {
                l.LinkColor = l.ActiveLinkColor = l.VisitedLinkColor = t.Dark ? Color.FromArgb(0x8a, 0xb4, 0xf8) : Color.FromArgb(0x0b, 0x57, 0xd0);
                l.LinkBehavior = LinkBehavior.HoverUnderline;
            }
        }

        /// <summary>Mostra o aviso. seconds = 0: fica até a pessoa agir (ou outro aviso tomar o lugar).</summary>
        public void Show(string text, int seconds, params (string label, Action action)[] links)
        {
            _hide.Stop();
            _text.Text = text;
            for (int i = 0; i < _links.Length; i++)
            {
                bool on = links != null && i < links.Length;
                _links[i].Visible = on;
                _links[i].Text = on ? links[i].label : "";
                _actions[i] = on ? links[i].action : null;
            }
            Height = Dpi.S(this, 34);
            Padding = new Padding(Dpi.S(this, 12), 0, Dpi.S(this, 8), 0);
            Visible = true;
            Relayout();
            if (seconds > 0) { _hide.Interval = seconds * 1000; _hide.Start(); }
        }

        void Relayout()
        {
            int h = Height, gap = Dpi.S(this, 16), x = Padding.Left;
            _text.Location = new Point(x, (h - _text.PreferredHeight) / 2);
            x = _text.Right + gap;
            foreach (var l in _links)
            {
                if (!l.Visible) continue;
                l.Location = new Point(x, (h - l.PreferredHeight) / 2);
                x = l.Right + gap;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _hide.Dispose();
            base.Dispose(disposing);
        }
    }
}
