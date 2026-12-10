// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Pluma
{
    sealed partial class MainForm
    {
        /// <summary>O motor desta abertura aceita extensões? (decidido ao criar o motor; mudar exige reabrir)</summary>
        public static bool EnvExtensions;
        /// <summary>Contador de motores de página criados (abas, aquecimento, janelinhas), na ordem de criação.</summary>
        static long _viewSeq, _prewarmSeq;
        bool _pendingExtensionsDone;
        IconButton _extButton;

        CoreWebView2Profile EngineProfile()
        {
            // O perfil principal (extensões e regras do motor ficam nele; as abas de outra conta têm o delas).
            try { return (_active?.Account == null ? _active?.View?.CoreWebView2?.Profile : null) ?? _tabs.Where(t => t.Account == null).Select(t => t.View?.CoreWebView2).FirstOrDefault(c => c != null)?.Profile; }
            catch { return null; }
        }

        string EngineProd() => Extensions.ProdVersion(_env?.BrowserVersionString);

        /// <summary>Extensões baixadas com o motor sem suporte (antes de reabrir): entram agora.</summary>
        async Task AddPendingExtensionsAsync(CoreWebView2Profile profile)
        {
            if (_pendingExtensionsDone || profile == null || !EnvExtensions) return;
            _pendingExtensionsDone = true;
            bool changed = false;
            var pending = Extensions.List.Where(x => x.Pending).ToList();
            if (pending.Count == 0) return;
            HashSet<string> present;
            try { present = new HashSet<string>((await profile.GetBrowserExtensionsAsync()).Select(x => x.Id)); }
            catch { present = new HashSet<string>(); }
            foreach (var r in pending)
            {
                try
                {
                    // Já está no motor (atualização que ele aceitou sem desinstalar): nada a fazer.
                    if (present.Contains(r.Id)) { r.Pending = false; changed = true; continue; }
                    var ext = await profile.AddBrowserExtensionAsync(Extensions.Folder(r.Id));
                    r.Pending = false;
                    if (!string.IsNullOrEmpty(ext?.Name)) r.Name = ext.Name;
                    changed = true;
                }
                catch (Exception ex) { Log.Write("Ativar extensão " + r.Name + ": " + ex.Message); }
            }
            if (changed) { Extensions.Save(); UpdateExtensionButton(); }
        }

        /// <summary>Instala pela loja (link da página da extensão, ou o identificador).</summary>
        async Task InstallExtensionAsync(string id, string store)
        {
            if (Extensions.Find(id) != null) { ShowNotice(L.T("Essa extensão já está instalada."), 4); return; }
            ShowNotice(L.T("Baixando a extensão da loja…"), 0);
            ExtRecord rec;
            // A versão do motor só pode ser lida aqui (na linha da janela); o download vai para outra linha depois.
            var prod = EngineProd();
            try { rec = await Task.Run(() => Extensions.DownloadAsync(id, store, prod, Extensions.Folder(id))); }
            catch (Exception ex)
            {
                Log.Write("Instalar extensão " + id + ": " + ex);
                ShowNotice(L.T("Não deu para instalar: ") + Plain(ex) + ".", 10);
                return;
            }
            var name = rec.Name.Length > 0 ? rec.Name : id;
            if (!EnvExtensions)
            {
                rec.Pending = true;
                Extensions.List.Add(rec);
                Extensions.Save();
                _cfg.SaveEngineArgs(); // a próxima abertura já liga as extensões no motor
                ShowNotice("\"" + name + L.T("\" foi baixada. O motor precisa ser reaberto para ligar as extensões."), 0,
                    (L.T("Reabrir agora"), RestartForEngine));
                return;
            }
            var profile = EngineProfile();
            if (profile == null) { ShowNotice(L.T("Abra uma página e tente de novo."), 5); return; }
            try
            {
                var ext = await profile.AddBrowserExtensionAsync(Extensions.Folder(id));
                if (!string.IsNullOrEmpty(ext?.Name)) rec.Name = ext.Name;
                if (ext != null && ext.Id != id) Log.Write("Extensão " + name + ": o motor deu o identificador " + ext.Id + " (esperado " + id + ")");
            }
            catch (Exception ex)
            {
                Log.Write("Ativar extensão " + id + ": " + ex);
                try { Directory.Delete(Extensions.Folder(id), true); } catch { }
                ShowNotice(L.T("O motor recusou a extensão: ") + Plain(ex) + ".", 10);
                return;
            }
            Extensions.List.Add(rec);
            Extensions.Save();
            _cfg.SaveEngineArgs();
            UpdateExtensionButton();
            ShowNotice("\"" + rec.Name + L.T("\" instalada. Ela vale nas páginas abertas a partir de agora (ou recarregadas)."), 8,
                rec.Options.Length > 0 ? new (string, Action)[] { (L.T("Opções"), () => OpenExtensionPage(rec, rec.Options)) } : new (string, Action)[0]);
        }

        static string Plain(Exception ex)
        {
            var e = ex is AggregateException ag && ag.InnerException != null ? ag.InnerException : ex;
            var msg = e.Message.TrimEnd('.');
            return msg.Length > 160 ? msg.Substring(0, 160) + "…" : msg;
        }

        async Task RemoveExtensionAsync(ExtRecord r)
        {
            var profile = EngineProfile();
            if (profile != null && EnvExtensions)
            {
                try
                {
                    foreach (var x in await profile.GetBrowserExtensionsAsync())
                        if (x.Id == r.Id) await x.RemoveAsync();
                }
                catch (Exception ex) { Log.Write("Remover extensão " + r.Name + ": " + ex.Message); }
            }
            Extensions.List.Remove(r);
            Extensions.Save();
            // O motor pode estar segurando os arquivos: o que sobrar sai na próxima abertura.
            try { Directory.Delete(Extensions.Folder(r.Id), true); } catch { }
            _cfg.SaveEngineArgs();
            UpdateExtensionButton();
        }

        async Task<bool?> ExtensionEnabledAsync(string id)
        {
            var profile = EngineProfile();
            if (profile == null || !EnvExtensions) return null;
            try { return (await profile.GetBrowserExtensionsAsync()).FirstOrDefault(x => x.Id == id)?.IsEnabled; }
            catch { return null; }
        }

        async Task SetExtensionEnabledAsync(string id, bool on)
        {
            var profile = EngineProfile();
            if (profile == null || !EnvExtensions) return;
            try
            {
                var x = (await profile.GetBrowserExtensionsAsync()).FirstOrDefault(e => e.Id == id);
                if (x != null && x.IsEnabled != on) await x.EnableAsync(on);
            }
            catch (Exception ex) { Log.Write("Ligar/desligar extensão: " + ex.Message); }
        }

        void OpenExtensionPage(ExtRecord r, string page)
        {
            if (string.IsNullOrEmpty(page)) return;
            _ = NewTab("chrome-extension://" + r.Id + "/" + page.TrimStart('/'), true, _active);
        }

        // ------------------------------------------------------------------ Botões das extensões

        /// <summary>Um botão por extensão visível, junto do PDF, da leitura e do escudo (e arrastável como eles).</summary>
        readonly Dictionary<string, IconButton> _extButtons = new Dictionary<string, IconButton>();

        void CreateExtensionButton()
        {
            // Peça de quebra-cabeça: só aparece quando há extensões ocultas (o menu dela as lista).
            _extButton = new IconButton("\uEA86", L.T("Extensões ocultas"), _tip) { Visible = false };
            _extButton.Click += (s, e) => ShowHiddenExtensionsMenu();
            _toolbar.Controls.Add(_extButton);
            foreach (var r in Extensions.List) if (r.Icon.Length == 0) Extensions.Refresh(r); // listas da 1.5.0/1.5.1
            UpdateExtensionButton();
        }

        /// <summary>Refaz os botões das extensões (instalou, removeu, ocultou ou mostrou alguma).</summary>
        void UpdateExtensionButton()
        {
            if (_extButton == null) return;
            var visible = Extensions.List.Where(r => !r.Hidden).ToList();
            _order = null; // a ordem da barra é refeita (cada botão só ganha os eventos de arrastar uma vez)
            foreach (var id in _extButtons.Keys.ToList())
            {
                if (visible.Any(r => r.Id == id)) continue;
                var old = _extButtons[id];
                _extButtons.Remove(id);
                _toolbar.Controls.Remove(old);
                old.Picture?.Dispose();
                old.Dispose();
            }
            foreach (var r in visible)
            {
                if (!_extButtons.TryGetValue(r.Id, out var btn))
                {
                    var rec = r;
                    btn = new IconButton("", rec.Name, _tip) { Theme = _theme };
                    btn.Click += (s, e) => OpenExtension(rec, (IconButton)s);
                    btn.MouseUp += (s, e) => { if (e.Button == MouseButtons.Right) ShowExtensionButtonMenu(rec, (IconButton)s); };
                    _extButtons[rec.Id] = btn;
                    _toolbar.Controls.Add(btn);
                }
                SetExtensionLook(btn, r);
            }
            _extButton.Visible = Extensions.List.Any(r => r.Hidden);
            LayoutToolbar();
        }

        void SetExtensionLook(IconButton btn, ExtRecord r)
        {
            btn.Theme = _theme;
            btn.Inactive = r.Pending;
            btn.SetTip(r.Name + (r.Pending ? L.T(" (reabra o Akauan para ligar)") : "") + L.T(" · botão direito: opções"));
            if (btn.Picture == null)
            {
                btn.Picture = LoadExtensionIcon(r);
                if (btn.Picture == null) btn.Label = r.Name.Length > 0 ? r.Name.Substring(0, 1).ToUpperInvariant() : "?";
            }
            btn.Invalidate();
        }

        /// <summary>Ícone da extensão no tamanho do botão (lido para a memória: o arquivo fica livre).</summary>
        Image LoadExtensionIcon(ExtRecord r)
        {
            if (string.IsNullOrEmpty(r.Icon)) return null;
            try
            {
                // Só de dentro da pasta da extensão: um "../" no manifest não leva a outro arquivo do computador.
                var root = Path.GetFullPath(Extensions.Folder(r.Id)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var path = Path.GetFullPath(Path.Combine(root, r.Icon.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
                using (var ms = new MemoryStream(File.ReadAllBytes(path)))
                using (var src = Image.FromStream(ms))
                {
                    int size = Dpi.S(this, 16);
                    var bmp = new Bitmap(size, size);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        g.DrawImage(src, new Rectangle(0, 0, size, size));
                    }
                    return bmp;
                }
            }
            catch (Exception ex) { Log.Write("Ícone da extensão " + r.Name + ": " + ex.Message); return null; }
        }

        /// <summary>Clique na extensão: a janelinha dela; sem janelinha, as opções.</summary>
        void OpenExtension(ExtRecord r, IconButton anchor)
        {
            if (r.Pending) { ShowNotice("\"" + r.Name + L.T("\" liga na próxima abertura do Akauan."), 6, (L.T("Reabrir agora"), RestartForEngine)); return; }
            if (r.Popup.Length > 0) ShowExtensionPopup(r, anchor);
            else if (r.Options.Length > 0) OpenExtensionPage(r, r.Options);
            else ShowNotice("\"" + r.Name + L.T("\" não tem janela nem opções: ela age sozinha nas páginas."), 5);
        }

        void ShowExtensionButtonMenu(ExtRecord r, IconButton anchor)
        {
            var m = ThemedMenu();
            var opt = new ToolStripMenuItem(L.T("Opções")) { ForeColor = _theme.Text, Enabled = r.Options.Length > 0 && !r.Pending };
            opt.Click += (s, e) => OpenExtensionPage(r, r.Options);
            m.Items.Add(opt);
            var hide = new ToolStripMenuItem(L.T("Ocultar extensão")) { ForeColor = _theme.Text };
            hide.Click += (s, e) => { r.Hidden = true; Extensions.Save(); UpdateExtensionButton(); };
            m.Items.Add(hide);
            m.Items.Add(new ToolStripSeparator());
            var manage = new ToolStripMenuItem(L.T("Gerenciar extensões…")) { ForeColor = _theme.SubText };
            manage.Click += (s, e) => OpenExtensionsWindow();
            m.Items.Add(manage);
            m.Show(anchor, new Point(anchor.Width, anchor.Height + Dpi.S(this, 4)), ToolStripDropDownDirection.BelowLeft);
        }

        /// <summary>Peça de quebra-cabeça: as extensões ocultas (abrir ou voltar para a barra).</summary>
        void ShowHiddenExtensionsMenu()
        {
            var m = ThemedMenu();
            foreach (var r in Extensions.List.Where(x => x.Hidden).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var rec = r;
                var it = new ToolStripMenuItem(rec.Name) { ForeColor = _theme.Text };
                it.Click += (s, e) => OpenExtension(rec, _extButton);
                var show = new ToolStripMenuItem(L.T("Mostrar na barra")) { ForeColor = _theme.Text };
                show.Click += (s, e) => { rec.Hidden = false; Extensions.Save(); UpdateExtensionButton(); };
                it.DropDownItems.Add(show);
                m.Items.Add(it);
            }
            m.Items.Add(new ToolStripSeparator());
            var manage = new ToolStripMenuItem(L.T("Gerenciar extensões…")) { ForeColor = _theme.SubText };
            manage.Click += (s, e) => OpenExtensionsWindow();
            m.Items.Add(manage);
            m.Show(_extButton, new Point(_extButton.Width, _extButton.Height + Dpi.S(this, 4)), ToolStripDropDownDirection.BelowLeft);
        }

        ExtensionPopup _popup;

        /// <summary>A janelinha da extensão (o motor do WebView2 não desenha a dela): uma janela pequena logo abaixo do botão.</summary>
        void ShowExtensionPopup(ExtRecord r, IconButton anchorButton)
        {
            if (_env == null) return;
            try { _popup?.Close(); } catch { }
            ++_viewSeq; // a própria janelinha também é um motor de página
            _popup = new ExtensionPopup(_env, "chrome-extension://" + r.Id + "/" + r.Popup.TrimStart('/'), _theme,
                url => _ = NewTab(url, true, _active), TabsForExtensions());
            var a = anchorButton != null && anchorButton.Visible ? anchorButton : (Control)_menuButton;
            var anchor = a.PointToScreen(new Point(a.Width, a.Height + Dpi.S(this, 4)));
            _popup.Location = new Point(Math.Max(0, anchor.X - _popup.Width), anchor.Y);
            _popup.Show(this);
        }

        /// <summary>
        /// As páginas do Akauan na ordem em que o motor as criou, com a aba atual marcada: a janelinha usa isso para
        /// saber qual das "abas" do motor é a que você está vendo (para o motor, cada página é uma janela à parte).
        /// </summary>
        string TabsForExtensions()
        {
            var views = new List<(long seq, Dictionary<string, object> info)>();
            foreach (var t in _tabs)
            {
                // Abas de outra conta são de outro perfil do motor: as extensões não as enxergam (e elas
                // desalinhariam a lista do motor com a do Akauan).
                if (t.View?.CoreWebView2 == null || t.ViewSeq == 0 || t.Account != null) continue;
                views.Add((t.ViewSeq, new Dictionary<string, object>
                {
                    // Endereço e título só da aba atual (a janelinha só usa esses; as outras não precisam aparecer).
                    { "active", t == _active }, { "url", t == _active ? t.Url ?? "" : "" }, { "title", t == _active ? t.DisplayTitle ?? "" : "" },
                }));
            }
            if (_prewarm != null && _prewarmSeq > 0)
                views.Add((_prewarmSeq, new Dictionary<string, object> { { "active", false }, { "url", "" }, { "title", "" } }));
            return Json.Of(views.OrderBy(v => v.seq).Select(v => v.info).ToList());
        }

        void OpenExtensionsWindow()
        {
            using (var f = new ExtensionsForm(this, _theme)) f.ShowDialog(this);
            UpdateExtensionButton();
        }

        /// <summary>Página de uma extensão na loja: oferece instalar no Akauan.</summary>
        void OfferExtensionInstall(BrowserTab t)
        {
            if (t != _active) return;
            var hit = Extensions.Parse(t.Url);
            if (hit == null || Extensions.Find(hit.Value.id) != null) return;
            if (_lastOfferedExtension == hit.Value.id) return;
            _lastOfferedExtension = hit.Value.id;
            ShowNotice(L.T("Instalar esta extensão no Akauan?"), 20,
                (L.T("Instalar"), () => _ = InstallExtensionAsync(hit.Value.id, hit.Value.store)));
        }
        string _lastOfferedExtension;

        // ------------------------------------------------------------------ Janela de gerenciamento

        sealed class ExtensionsForm : Form
        {
            readonly MainForm _main;
            readonly FlowLayoutPanel _rows;
            readonly TextBox _link;

            int S(int px) => Dpi.S(this, px);

            public ExtensionsForm(MainForm main, Theme theme)
            {
                _main = main;
                Text = L.T("Extensões");
                Font = new Font("Segoe UI", 9f);
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = MinimizeBox = false;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.CenterParent;
                ClientSize = new Size(S(620), S(500));

                var top = new Label
                {
                    Text = L.T("Cole o link de uma extensão da Chrome Web Store (ou dos Complementos do Edge). Também dá para abrir a ") +
                           L.T("página da extensão na loja aqui no Akauan: aparece \"Instalar\" no alto da página."),
                    Location = new Point(S(14), S(12)), Size = new Size(S(592), S(36)),
                };
                _link = new TextBox { Location = new Point(S(14), S(52)), Width = S(470) };
                var install = new Button { Text = L.T("Instalar"), Location = new Point(S(492), S(50)), Size = new Size(S(114), S(27)) };
                install.Click += async (s, e) =>
                {
                    var hit = Extensions.Parse(_link.Text);
                    if (hit == null) { MessageBox.Show(this, L.T("Esse link não é da página de uma extensão na loja."), Text); return; }
                    install.Enabled = false;
                    await _main.InstallExtensionAsync(hit.Value.id, hit.Value.store);
                    install.Enabled = true;
                    _link.Clear();
                    Fill();
                };
                AcceptButton = install;
                var store = new LinkLabel { Text = L.T("Abrir a Chrome Web Store"), AutoSize = true, Location = new Point(S(14), S(84)) };
                store.LinkClicked += (s, e) => { Close(); _ = _main.NewTab("https://chromewebstore.google.com/", true, _main._active); };

                _rows = new FlowLayoutPanel
                {
                    Location = new Point(S(14), S(110)), Size = new Size(S(592), S(300)), AutoScroll = true,
                    FlowDirection = FlowDirection.TopDown, WrapContents = false, BorderStyle = BorderStyle.FixedSingle,
                };
                var note = new Label
                {
                    Text = L.T("Ligar e desligar vale na hora; páginas já abertas pegam a mudança ao recarregar. Versões novas são ") +
                           L.T("baixadas uma vez por semana e entram na próxima abertura do Akauan. Extensões do formato antigo ") +
                           L.T("(Manifest V2, como o uBlock Origin clássico) não funcionam mais no motor."),
                    Location = new Point(S(14), S(416)), Size = new Size(S(470), S(76)), ForeColor = SystemColors.GrayText,
                };
                var close = new Button { Text = L.T("Fechar"), DialogResult = DialogResult.OK, Location = new Point(S(492), S(460)), Size = new Size(S(114), S(28)) };
                CancelButton = close;
                Controls.AddRange(new Control[] { top, _link, install, store, _rows, note, close });
                Shown += (s, e) => Fill();
            }

            async void Fill()
            {
                _rows.SuspendLayout();
                _rows.Controls.Clear();
                var rows = new List<(ExtRecord, CheckBox)>();
                if (Extensions.List.Count == 0)
                    _rows.Controls.Add(new Label { Text = L.T("Nenhuma extensão instalada."), AutoSize = true, Margin = new Padding(S(8)), ForeColor = SystemColors.GrayText });
                foreach (var r in Extensions.List.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList())
                {
                    var rec = r;
                    var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(S(6), S(6), 0, S(2)) };
                    var on = new CheckBox { AutoSize = true, Checked = true, Margin = new Padding(0, S(3), S(4), 0) };
                    var name = new Label
                    {
                        AutoSize = false, Size = new Size(S(300), S(22)), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
                        Text = rec.Name + "  " + rec.Version + (rec.Pending ? L.T("  (reabra o Akauan)") : rec.UpdateReady.Length > 0 ? "  (" + rec.UpdateReady + L.T(" na próxima abertura)") : ""),
                    };
                    row.Controls.Add(on);
                    row.Controls.Add(name);
                    void Link(string text, Action a)
                    {
                        var l = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(S(6), S(4), 0, 0) };
                        l.LinkClicked += (s, e) => a();
                        row.Controls.Add(l);
                    }
                    if (rec.Options.Length > 0 && !rec.Pending) Link(L.T("Opções"), () => { Close(); _main.OpenExtensionPage(rec, rec.Options); });
                    Link(rec.Hidden ? L.T("Mostrar na barra") : L.T("Ocultar da barra"), () =>
                    {
                        rec.Hidden = !rec.Hidden;
                        Extensions.Save();
                        _main?.UpdateExtensionButton();
                        Fill();
                    });
                    Link(L.T("Loja"), () => { Close(); _ = _main.NewTab(Extensions.StorePage(rec), true, _main._active); });
                    Link(L.T("Remover"), async () =>
                    {
                        if (MessageBox.Show(this, L.T("Remover \"") + rec.Name + L.T("\"? As configurações dela se perdem."), Text,
                                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                        await _main.RemoveExtensionAsync(rec);
                        Fill();
                    });
                    on.Enabled = !rec.Pending;
                    _rows.Controls.Add(row);
                    rows.Add((rec, on));
                }
                _rows.ResumeLayout();
                // Estado de cada uma vem do motor (ligada ou desligada) depois que a lista já está na tela.
                foreach (var (rec, on) in rows)
                {
                    bool? state = null;
                    try { if (_main != null) state = await _main.ExtensionEnabledAsync(rec.Id); } catch { }
                    if (state.HasValue) on.Checked = state.Value;
                    on.CheckedChanged += async (s, e) => await _main.SetExtensionEnabledAsync(rec.Id, on.Checked);
                }
            }
        }
    }

    /// <summary>Janelinha de uma extensão: um WebView2 pequeno, sem moldura, que fecha ao clicar fora.</summary>
    sealed class ExtensionPopup : Form
    {
        readonly WebView2 _view = new WebView2 { Dock = DockStyle.Fill };

        public ExtensionPopup(CoreWebView2Environment env, string url, Theme theme, Action<string> openTab, string tabsJson)
        {
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ControlBox = false;
            Text = "";
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(Dpi.S(this, 400), Dpi.S(this, 560));
            BackColor = theme.Dark ? Color.FromArgb(0x20, 0x20, 0x20) : Color.White;
            Controls.Add(_view);
            // Fecha ao clicar fora, mas não quando o foco vai para uma lista suspensa ou janela do próprio motor
            // (o "select" da página abre numa janela à parte).
            Deactivate += (s, e) => BeginInvoke((Action)(() =>
            {
                try { if (!IsDisposed && !OwnedByEngine(GetForegroundWindow())) Close(); } catch { }
            }));
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            Load += async (s, e) =>
            {
                try
                {
                    await _view.EnsureCoreWebView2Async(env);
                    _view.CoreWebView2.WindowCloseRequested += (a, b) => Close(); // window.close() da extensão
                    // Links e janelas que a extensão abre (login, ajuda): numa aba do Akauan.
                    _view.CoreWebView2.NewWindowRequested += (a, b) =>
                    {
                        b.Handled = true;
                        var u = b.Uri;
                        BeginInvoke((Action)(() => { openTab(u); Close(); }));
                    };
                    try { await _view.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(Shim.Replace("/*PLUMA_TABS*/[]", tabsJson ?? "[]")); }
                    catch (Exception ex) { Log.Write("Janelinha: " + ex.Message); }
                    _view.CoreWebView2.Navigate(url);
                }
                catch (Exception ex) { Log.Write("Janelinha da extensão: " + ex.Message); Close(); }
            };
        }

        /// <summary>
        /// Para o motor, cada página do Akauan é uma janela com uma aba só, e a própria janelinha é outra: "a aba ativa
        /// da janela atual" acabava sendo a janelinha. Este trecho entra antes da extensão e responde com a aba que
        /// você está vendo (o número de verdade, para a extensão conseguir conversar com a página), com endereço e
        /// título, como o Chrome faz quando você clica no botão de uma extensão.
        /// </summary>
        const string Shim = @"(() => {
  try {
    const t = window.chrome && chrome.tabs;
    if (!t || !t.query || t.__pluma) return;
    const VIEWS = /*PLUMA_TABS*/[];
    const orig = t.query.bind(t);
    let mapping;
    const map = async () => {
      if (mapping) return mapping;
      mapping = [];
      try {
        const all = await orig({});
        let me = null;
        try { me = await t.getCurrent(); } catch (e) {}
        const pages = all.filter(x => !me || x.id !== me.id).sort((a, b) => a.id - b.id);
        if (pages.length === VIEWS.length) mapping = pages.map((tab, i) => ({ tab, v: VIEWS[i] }));
        else if (pages.length > VIEWS.length) mapping = pages.slice(pages.length - VIEWS.length).map((tab, i) => ({ tab, v: VIEWS[i] }));
      } catch (e) {}
      return mapping;
    };
    const dress = (x) => Object.assign({}, x.tab, x.v.active ? { url: x.v.url, title: x.v.title, active: true, highlighted: true } : { active: false, highlighted: false });
    const query = async (info) => {
      info = info || {};
      const m = await map();
      if (m.length) {
        const keys = Object.keys(info);
        const onlyWindowAndActive = keys.every(k => ['active', 'currentWindow', 'lastFocusedWindow', 'highlighted', 'windowType', 'status'].includes(k));
        if (onlyWindowAndActive && (info.active === true || info.currentWindow || info.lastFocusedWindow || info.highlighted)) {
          const hit = m.find(x => x.v.active);
          if (hit) return [dress(hit)];
        }
        if (keys.length === 0 || (keys.length === 1 && info.windowType)) return m.map(dress);
      }
      return orig(info);
    };
    t.query = function (info, cb) {
      const p = query(info);
      if (typeof cb === 'function') { p.then(r => cb(r), () => cb([])); return; }
      return p;
    };
    Object.defineProperty(t, '__pluma', { value: true });
  } catch (e) {}
})();";

        /// <summary>Resultado do último teste: o que a janelinha enxerga ao perguntar pelas abas.</summary>

        /// <summary>A janela da frente é esta janelinha ou uma janela do motor (lista suspensa, diálogo da página)?</summary>
        bool OwnedByEngine(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            if (hwnd == Handle) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return false; // a janela do Akauan: fecha
            try { using (var p = System.Diagnostics.Process.GetProcessById((int)pid)) return p.ProcessName.StartsWith("msedgewebview2", StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        protected override void Dispose(bool disposing)
        {
            if (disposing) _view.Dispose();
            base.Dispose(disposing);
        }
    }
}
