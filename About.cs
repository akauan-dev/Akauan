// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Pluma
{
    /// <summary>Endereços do projeto. Vazio = o link correspondente não aparece no "Sobre".</summary>
    static class Project
    {
        public const string Author = "os autores do Akauan";
        /// <summary>Site do navegador (página inicial, política de privacidade e página de apoio).</summary>
        public const string SiteUrl = "https://akauan.app";
        /// <summary>
        /// E-mail de suporte. Preenchido, as janelas de relatório (diagnóstico da página, picos de processador) dizem
        /// para onde mandar o relatório quando a pessoa precisa de ajuda. Vazio, só oferecem copiar e salvar.
        /// </summary>
        public const string SupportEmail = "support@akauan.app";
        /// <summary>
        /// Página de apoio (doação). Só o link: os meios de doação ficam na
        /// página, fora do programa (políticas 10.8.2 e 10.8.3 da Microsoft Store; ver Loja/COMO-PUBLICAR.txt).
        /// </summary>
        public const string SupportUrl = "https://akauan.app/apoie";
        /// <summary>Código-fonte público (GitHub).</summary>
        public const string SourceUrl = "https://github.com/akauan-dev/Akauan";
    }

    /// <summary>
    /// Janela "Sobre": versão, motor, listas, onde ficam os dados, a licença (GPL) e o link discreto de apoio.
    /// Os links abrem em uma aba nova do próprio Akauan; licença e avisos abrem no Bloco de Notas.
    /// </summary>
    sealed class AboutForm : Form
    {
        public AboutForm(string info, Action<string> openInTab)
        {
            Text = L.T("Sobre o ") + Channel.Name;
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(S(18), S(16), S(18), S(14));

            var f = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
            f.Controls.Add(new Label { Text = info, AutoSize = true, MaximumSize = new Size(S(520), 0), Margin = new Padding(0, 0, 0, S(10)) });
            f.Controls.Add(new Label
            {
                Text = "Copyright © 2026 " + L.T(Project.Author) + L.T(". Software livre: você pode usar, estudar, modificar e ") +
                       L.T("redistribuir o ") + Channel.Name + L.T(" nos termos da Licença Pública Geral GNU (GPL), versão 3 ou posterior. ") +
                       L.T("Ele vem sem garantia de qualquer tipo."),
                AutoSize = true, MaximumSize = new Size(S(520), 0), ForeColor = SystemColors.GrayText, Margin = new Padding(0, 0, 0, S(8)),
            });

            var links = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, MaximumSize = new Size(S(520), 0), Margin = Padding.Empty };
            void Add(string text, Action a)
            {
                var l = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(0, 0, S(16), S(4)), LinkBehavior = LinkBehavior.HoverUnderline };
                l.LinkClicked += (s, e) => a();
                links.Controls.Add(l);
            }
            if (Project.SiteUrl.Length > 0) Add(L.T("Site"), () => { Close(); openInTab(Project.SiteUrl); });
            Add(L.T("Licença"), () => OpenFile("LICENSE.txt"));
            Add(L.T("Avisos de terceiros"), () => OpenFile("THIRD-PARTY-NOTICES.txt"));
            Add(L.T("Leia-me"), () => OpenFile(L.Pt ? "LEIA-ME.txt" : "README.txt"));
            if (Project.SourceUrl.Length > 0) Add(L.T("Código-fonte"), () => { Close(); openInTab(Project.SourceUrl); });
            if (Project.SupportUrl.Length > 0) Add(L.T("Apoie o ") + Channel.Name, () => { Close(); openInTab(Project.SupportUrl); });
            f.Controls.Add(links);

            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Size = new Size(S(90), S(28)), Margin = new Padding(0, S(10), 0, 0) };
            var bottom = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, MinimumSize = new Size(S(520), 0), Margin = Padding.Empty };
            bottom.Controls.Add(ok);
            f.Controls.Add(bottom);
            AcceptButton = CancelButton = ok;
            Controls.Add(f);
        }

        int S(int px) => Dpi.S(this, px);

        void OpenFile(string name)
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
            if (!File.Exists(path))
            {
                MessageBox.Show(this, L.T("O arquivo ") + name + L.T(" não está na pasta do ") + Channel.Name + ".", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { Process.Start(new ProcessStartInfo("notepad.exe", "\"" + path + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("Abrir " + name + ": " + ex.Message); }
        }
    }
}
