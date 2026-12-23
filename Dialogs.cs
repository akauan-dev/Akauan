// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pluma
{
    /// <summary>Editar um favorito ou pasta: nome, endereço, pasta onde fica, remover.</summary>
    sealed class EditFavoriteForm : Form
    {
        readonly TextBox _name, _url;
        readonly ComboBox _folder;
        public bool Removed { get; private set; }

        public EditFavoriteForm(FavoritesStore store, FavNode node, bool isNew)
        {
            Text = node.IsFolder ? (isNew ? L.T("Nova pasta") : L.T("Editar pasta")) : (isNew ? L.T("Favorito adicionado") : L.T("Editar favorito"));
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            int S(int px) => Dpi.S(this, px);
            ClientSize = new Size(S(420), node.IsFolder ? S(170) : S(215));

            int y = S(14);
            Controls.Add(new Label { Text = L.T("Nome"), AutoSize = true, Location = new Point(S(14), y + S(3)) });
            _name = new TextBox { Text = node.Title ?? "", Location = new Point(S(90), y), Width = S(316) };
            Controls.Add(_name);
            y += S(36);
            if (!node.IsFolder)
            {
                Controls.Add(new Label { Text = L.T("Endereço"), AutoSize = true, Location = new Point(S(14), y + S(3)) });
                _url = new TextBox { Text = node.Url ?? "", Location = new Point(S(90), y), Width = S(316) };
                Controls.Add(_url);
                y += S(36);
            }
            Controls.Add(new Label { Text = L.T("Pasta"), AutoSize = true, Location = new Point(S(14), y + S(3)) });
            _folder = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(S(90), y), Width = S(316) };
            var parent = store.ParentOf(node) ?? store.Data.Bar;
            foreach (var kv in store.AllFolders())
            {
                if (kv.Value == node) continue;
                int i = _folder.Items.Add(new FolderItem { Path = kv.Key, Node = kv.Value });
                if (kv.Value == parent) _folder.SelectedIndex = i;
            }
            if (_folder.SelectedIndex < 0 && _folder.Items.Count > 0) _folder.SelectedIndex = 0;
            Controls.Add(_folder);
            y += S(48);

            var ok = new Button { Text = isNew ? L.T("Concluído") : L.T("Salvar"), DialogResult = DialogResult.OK, Location = new Point(S(220), y), Size = new Size(S(90), S(30)) };
            var remove = new Button { Text = L.T("Remover"), Location = new Point(S(316), y), Size = new Size(S(90), S(30)) };
            remove.Click += (s, e) => { Removed = true; store.Remove(node); store.Commit(); DialogResult = DialogResult.OK; };
            ok.Click += (s, e) =>
            {
                node.Title = _name.Text.Trim();
                if (_url != null)
                {
                    var u = _url.Text.Trim();
                    if (u.Length > 0) node.Url = u.Contains("://") ? u : "https://" + u;
                }
                if (_folder.SelectedItem is FolderItem fi)
                {
                    if (store.ParentOf(node) == null) fi.Node.Children.Add(node); // item novo
                    else store.Move(node, fi.Node);
                }
                store.Commit();
            };
            AcceptButton = ok;
            CancelButton = new Button { DialogResult = DialogResult.Cancel, Visible = false };
            Controls.AddRange(new Control[] { ok, remove, (Control)CancelButton });
            Shown += (s, e) => { _name.Focus(); _name.SelectAll(); };
        }

        sealed class FolderItem
        {
            public string Path;
            public FavNode Node;
            public override string ToString() => Path;
        }
    }

    /// <summary>Importar dados de outro navegador.</summary>
    sealed class ImportForm : Form
    {
        readonly ListBox _sources;
        readonly CheckBox _favs, _hist, _icons, _engine;
        readonly Button _go, _html, _close;
        readonly Label _status;
        public ImportResult Result { get; private set; }
        public string ResultSource { get; private set; }

        public ImportForm(History history, string preselectBrowser = null)
        {
            Text = L.T("Importar dados de outro navegador");
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            int S(int px) => Dpi.S(this, px);
            ClientSize = new Size(S(460), S(420));

            Controls.Add(new Label { Text = L.T("De onde importar?"), AutoSize = true, Location = new Point(S(14), S(12)), Font = new Font(Font, FontStyle.Bold) });
            _sources = new ListBox { Location = new Point(S(14), S(36)), Size = new Size(S(432), S(120)), IntegralHeight = false };
            foreach (var s in Importer.Detect()) _sources.Items.Add(s);
            if (_sources.Items.Count == 0) _sources.Items.Add(L.T("(nenhum navegador encontrado)"));
            for (int i = 0; i < _sources.Items.Count; i++)
                if (_sources.Items[i] is ImportSource src && (preselectBrowser == null || src.Browser == preselectBrowser)) { _sources.SelectedIndex = i; break; }
            Controls.Add(_sources);

            Controls.Add(new Label { Text = L.T("O que importar"), AutoSize = true, Location = new Point(S(14), S(166)), Font = new Font(Font, FontStyle.Bold) });
            _favs = new CheckBox { Text = L.T("Favoritos (com pastas)"), Checked = true, AutoSize = true, Location = new Point(S(14), S(190)) };
            _hist = new CheckBox { Text = L.T("Histórico de navegação (melhora as sugestões da barra)"), Checked = true, AutoSize = true, Location = new Point(S(14), S(214)) };
            _icons = new CheckBox { Text = L.T("Ícones dos sites favoritos"), Checked = true, AutoSize = true, Location = new Point(S(14), S(238)) };
            _engine = new CheckBox { Text = L.T("Buscador padrão (Google, Bing ou DuckDuckGo)"), Checked = true, AutoSize = true, Location = new Point(S(14), S(262)) };
            Controls.AddRange(new Control[] { _favs, _hist, _icons, _engine });
            Controls.Add(new Label
            {
                Text = L.T("Senhas e logins não podem ser importados: entre uma vez em cada site e aceite salvar a senha."),
                AutoSize = true, MaximumSize = new Size(S(432), 0), ForeColor = SystemColors.GrayText, Location = new Point(S(14), S(290)),
            });

            _status = new Label { AutoSize = true, MaximumSize = new Size(S(432), 0), Location = new Point(S(14), S(326)) };
            Controls.Add(_status);

            _html = new Button { Text = L.T("Arquivo HTML…"), Location = new Point(S(14), S(376)), Size = new Size(S(120), S(30)) };
            _go = new Button { Text = L.T("Importar"), Location = new Point(S(250), S(376)), Size = new Size(S(96), S(30)) };
            _close = new Button { Text = L.T("Cancelar"), DialogResult = DialogResult.Cancel, Location = new Point(S(350), S(376)), Size = new Size(S(96), S(30)) };
            Controls.AddRange(new Control[] { _html, _go, _close });
            CancelButton = _close;
            AcceptButton = _go;

            _go.Click += async (s, e) =>
            {
                if (!(_sources.SelectedItem is ImportSource src)) { _status.Text = L.T("Escolha um navegador da lista."); return; }
                SetBusy(true);
                bool favs = _favs.Checked, hist = _hist.Checked, icons = _icons.Checked, engine = _engine.Checked;
                var r = await Task.Run(() => Importer.Run(src, favs, hist, icons, engine, history,
                    msg => BeginInvoke((Action)(() => _status.Text = msg))));
                Done(r, src.Browser);
            };
            _html.Click += async (s, e) =>
            {
                using (var dlg = new OpenFileDialog { Filter = L.T("Favoritos exportados (*.html;*.htm)|*.html;*.htm"), Title = L.T("Arquivo de favoritos") })
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    SetBusy(true);
                    var path = dlg.FileName;
                    var r = await Task.Run(() =>
                    {
                        try { return Importer.ParseHtml(System.IO.File.ReadAllText(path)); }
                        catch (Exception ex) { var x = new ImportResult(); x.Problems.Add(ex.Message); return x; }
                    });
                    Done(r, "arquivo");
                }
            };
        }

        void SetBusy(bool busy)
        {
            _go.Enabled = _html.Enabled = _sources.Enabled = !busy;
            UseWaitCursor = busy;
            if (busy) _status.Text = L.T("Importando…");
        }

        void Done(ImportResult r, string source)
        {
            SetBusy(false);
            Result = r;
            ResultSource = source;
            int favCount = 0;
            void Count(IEnumerable<FavNode> ns) { foreach (var n in ns) { if (n.IsFolder) Count(n.Children); else favCount++; } }
            Count(r.Bar); Count(r.Other);
            var pt = L.Culture;
            var parts = new List<string>();
            if (favCount > 0) parts.Add(favCount.ToString("N0", pt) + L.T(" favoritos"));
            if (r.History > 0) parts.Add(r.History.ToString("N0", pt) + L.T(" páginas do histórico"));
            if (r.Icons > 0) parts.Add(r.Icons.ToString("N0", pt) + L.T(" ícones"));
            if (r.Engine != null) parts.Add(L.T("buscador"));
            _status.Text = (parts.Count > 0 ? L.T("Pronto: ") + string.Join(", ", parts) + "." : L.T("Nada foi importado.")) +
                           (r.Problems.Count > 0 ? "\n" + string.Join("\n", r.Problems) : "");
            _go.Visible = false;
            _html.Visible = false;
            _close.Text = L.T("Concluir");
            _close.DialogResult = DialogResult.OK;
            AcceptButton = _close;
        }
    }

    /// <summary>Histórico: busca, abrir, excluir, limpar.</summary>
    sealed class HistoryForm : Form
    {
        readonly History _history;
        readonly WordFilter _filter;
        readonly TextBox _search;
        readonly ListView _list;
        readonly Timer _debounce = new Timer { Interval = 200 };
        public event Action<string> OpenRequested;
        /// <summary>Limpar: true = cookies, cache e dados dos sites; false = o histórico (a parte do motor).</summary>
        public event Action<bool> Cleared;

        public HistoryForm(History history, WordFilter filter)
        {
            _history = history;
            _filter = filter;
            Text = L.T("Histórico");
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            int S(int px) => Dpi.S(this, px);
            ClientSize = new Size(S(760), S(520));
            MinimumSize = new Size(S(480), S(300));

            _search = new TextBox { Dock = DockStyle.Top };
            SetCue(_search, L.T("Pesquisar no histórico"));
            _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false };
            _list.Columns.Add(L.T("Título"), S(330));
            _list.Columns.Add(L.T("Endereço"), S(260));
            _list.Columns.Add(L.T("Última visita"), S(130));
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(S(6)) };
            var clear = new Button { Text = L.T("Limpar todo o histórico"), AutoSize = true };
            var del = new Button { Text = L.T("Excluir selecionados"), AutoSize = true };
            var open = new Button { Text = L.T("Abrir"), AutoSize = true };
            var site = new Button { Text = L.T("Limpar cookies e cache"), AutoSize = true };
            buttons.Controls.AddRange(new Control[] { clear, site, del, open });
            Controls.Add(_list);
            Controls.Add(_search);
            Controls.Add(buttons);

            _search.TextChanged += (s, e) => { _debounce.Stop(); _debounce.Start(); };
            _debounce.Tick += (s, e) => { _debounce.Stop(); if (!IsDisposed) Fill(); };
            FormClosed += (s, e) => { _debounce.Stop(); _debounce.Dispose(); }; // fechada logo depois de digitar
            _list.DoubleClick += (s, e) => OpenSelected();
            open.Click += (s, e) => OpenSelected();
            del.Click += (s, e) => DeleteSelected();
            _list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) DeleteSelected(); else if (e.KeyCode == Keys.Enter) OpenSelected(); };
            clear.Click += (s, e) =>
            {
                if (MessageBox.Show(this, L.T("Apagar todo o histórico de navegação do Akauan (e os preços que ele anotou dos produtos que você abriu)?"), L.T("Histórico"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                _history.Clear();
                PriceBook.Clear(); // a memória de preços também é um registro do que você abriu
                DomainAge.Clear();
                Cleared?.Invoke(false); // o que o motor e o registro de erros anotaram dos sites
                Fill();
            };
            site.Click += (s, e) =>
            {
                if (MessageBox.Show(this, L.T("Apagar os cookies, o cache e os dados que os sites guardaram?\n\nVocê sai das contas em que entrou nos sites. Senhas, cartões, favoritos e histórico ficam."), L.T("Histórico"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) Cleared?.Invoke(true);
            };
            Shown += (s, e) => { Fill(); _search.Focus(); };
        }

        static void SetCue(TextBox box, string text)
        {
            box.HandleCreated += (s, e) => SendMessage(box.Handle, 0x1501, (IntPtr)1, text); // EM_SETCUEBANNER
        }
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        void Fill()
        {
            var pt = L.Culture;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var e in _history.Recent(_search.Text, 1000))
            {
                var title = _filter.Matches(e.Title) ? Url.SiteKey(Url.Host(e.Url)) : (string.IsNullOrEmpty(e.Title) ? e.Url : e.Title);
                var when = new DateTime(e.Last, DateTimeKind.Utc).ToLocalTime().ToString("g", pt);
                _list.Items.Add(new ListViewItem(new[] { title, e.Url, when }) { Tag = e.Url });
            }
            _list.EndUpdate();
        }

        void OpenSelected()
        {
            foreach (ListViewItem it in _list.SelectedItems) OpenRequested?.Invoke((string)it.Tag);
        }

        void DeleteSelected()
        {
            var urls = _list.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).ToList();
            foreach (var u in urls) _history.Remove(u);
            Fill();
        }
    }

    /// <summary>
    /// Relatório técnico (diagnóstico da página, picos de processador) numa janela própria: o texto inteiro com
    /// rolagem, e botões para copiar ou salvar num arquivo .txt. Nada vai para a área de transferência sem a pessoa
    /// pedir (antes o relatório era copiado sozinho, por cima do que ela tivesse copiado).
    /// </summary>
    sealed class ReportForm : Form
    {
        public ReportForm(string title, string intro, string report, string fileName)
        {
            Text = title;
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true; MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            int S(int px) => Dpi.S(this, px);
            ClientSize = new Size(S(640), S(460));
            MinimumSize = new Size(S(420), S(300));
            Padding = new Padding(S(14), S(12), S(14), S(12));

            if (Project.SupportEmail.Length > 0)
                intro += L.T(" Se precisar de ajuda, copie ou salve o relatório e envie para ") + Project.SupportEmail + ".";
            else
                intro += L.T(" Se precisar de ajuda, copie ou salve o relatório para mandar junto com a sua dúvida.");
            var top = new Label { Text = intro, Dock = DockStyle.Top, AutoSize = false, Height = S(46), Padding = new Padding(0, 0, 0, S(6)), ForeColor = SystemColors.GrayText };
            var box = new TextBox
            {
                Text = (report ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n"),
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
                Dock = DockStyle.Fill, Font = new Font("Consolas", 9f), BackColor = SystemColors.Window,
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(0, S(10), 0, 0) };
            var close = new Button { Text = L.T("Fechar"), DialogResult = DialogResult.OK, Size = new Size(S(96), S(30)) };
            var save = new Button { Text = L.T("Salvar…"), Size = new Size(S(96), S(30)) };
            var copy = new Button { Text = L.T("Copiar"), Size = new Size(S(96), S(30)) };
            copy.Click += (s, e) =>
            {
                try { Clipboard.SetText(box.Text); copy.Text = L.T("Copiado"); }
                catch { copy.Text = L.T("Não copiou"); }
            };
            save.Click += (s, e) =>
            {
                using (var d = new SaveFileDialog { FileName = fileName, Filter = L.T("Texto (*.txt)|*.txt"), DefaultExt = "txt", AddExtension = true })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    try { System.IO.File.WriteAllText(d.FileName, box.Text, new System.Text.UTF8Encoding(true)); save.Text = L.T("Salvo"); }
                    catch (Exception ex) { MessageBox.Show(this, L.T("Não deu para salvar: ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                }
            };
            buttons.Controls.Add(close);
            buttons.Controls.Add(save);
            buttons.Controls.Add(copy);
            Controls.Add(box);
            Controls.Add(buttons);
            Controls.Add(top);
            AcceptButton = CancelButton = close;
            Shown += (s, e) => { box.SelectionStart = 0; box.SelectionLength = 0; close.Focus(); };
        }

        /// <summary>Nome de arquivo sugerido: "akauan-diagnostico-2026-12-05-1530.txt".</summary>
        public static string FileNameFor(string kind) => "akauan-" + kind + "-" + DateTime.Now.ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture) + ".txt";
    }
}
