// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace Pluma
{
    sealed partial class MainForm : Form
    {
        readonly Config _cfg;
        // Listas, favoritos e histórico: uma cópia só, dividida com as janelas anônimas (Private.cs).
        readonly FilterEngine _filters;
        readonly FavoritesStore _favs;
        readonly History _history;
        readonly List<BrowserTab> _tabs = new List<BrowserTab>();
        readonly List<SessionTab> _closed = new List<SessionTab>();
        readonly List<string> _startupUrls;
        readonly Task<string> _agentTemplate; // montado em outro núcleo enquanto a janela é criada

        Task<CoreWebView2Environment> _envTask;
        CoreWebView2Environment _env;
        BrowserTab _active;
        Theme _theme;
        WordFilter _titleFilter;
        bool _onBattery;
        int _housekeepingTicks;
        readonly Optimizer _optimizer = new Optimizer();
        bool _optimizing;
        readonly HashSet<BrowserTab> _optimizerRefused = new HashSet<BrowserTab>();

        // Interface
        readonly ToolTip _tip = new ToolTip { InitialDelay = 500 };
        TabStrip _strip;
        Panel _toolbar, _line, _content;
        IconButton _back, _forward, _reload, _shield, _menuButton, _reader, _pdf;
        NoticeBar _notice;
        AddressBox _address;
        FavoritesBar _favBar;
        SuggestPopup _suggest;
        ContextMenuStrip _menu;
        ToolStripMenuItem _miBlockSite, _miFavBar, _miSplit, _miShowButtons;

        // Sugestões da barra de endereço
        readonly System.Windows.Forms.Timer _suggestTimer = new System.Windows.Forms.Timer { Interval = 120 };
        CancellationTokenSource _suggestCts;
        List<string> _webSuggestions = new List<string>();
        string _webFor;
        bool _suppressSuggest, _lastKeyDelete;
        readonly System.Windows.Forms.Timer _warmTimer = new System.Windows.Forms.Timer { Interval = 150 };
        string _warmHost;
        readonly HashSet<string> _iconsSaved = new HashSet<string>(StringComparer.Ordinal);

        // Temporizadores (todos leves; o de animação só roda enquanto alguma aba carrega)
        readonly System.Windows.Forms.Timer _housekeeping = new System.Windows.Forms.Timer { Interval = 15000 };
        readonly System.Windows.Forms.Timer _spinner = new System.Windows.Forms.Timer { Interval = 100 };
        readonly System.Windows.Forms.Timer _saveSession = new System.Windows.Forms.Timer { Interval = 3000 };
        readonly System.Windows.Forms.Timer _saveConfig = new System.Windows.Forms.Timer { Interval = 2000 };
        /// <summary>Títulos novos esperando ficar parados antes de ir ao histórico (só roda enquanto há algum).</summary>
        readonly System.Windows.Forms.Timer _titleCommit = new System.Windows.Forms.Timer { Interval = 2000 };
        /// <summary>Script novo indo às abas fora da tela, uma por vez (só roda durante a troca; ver RefreshAgents).</summary>
        readonly System.Windows.Forms.Timer _agentTrickle = new System.Windows.Forms.Timer { Interval = 250 };

        // Tela cheia
        bool _fullscreen;
        FormWindowState _prevState;
        FormBorderStyle _prevBorder;

        static readonly string[] EmbedHosts =
        {
            "youtube.com", "youtu.be", "vimeo.com", "twitter.com", "x.com", "instagram.com", "facebook.com",
            "tiktok.com", "spotify.com", "soundcloud.com", "google.com",
        };

        public MainForm(string[] args) : this(args, null, null) { }

        static Icon _appIcon;

        /// <summary>
        /// O ícone do Akauan, lido do próprio programa (recurso embutido, com todos os tamanhos). Antes vinha de
        /// Icon.ExtractAssociatedIcon, que carrega partes do Explorer (shell32) e lê o .exe de novo na abertura.
        /// </summary>
        static Icon AppIcon()
        {
            if (_appIcon != null) return _appIcon;
            using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("Pluma.pluma.ico"))
                // No tamanho que o Windows usa nesta escala de tela (48 px em 150%, por exemplo). Sem o tamanho, vinha o
                // de 32 px, que a barra de tarefas ampliava: ícone menor e borrado ao lado dos outros.
                _appIcon = s != null ? new Icon(s, SystemInformation.IconSize) : Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            return _appIcon;
        }

        public MainForm(string[] args, Config cfg, Task<CoreWebView2Environment> engine, bool background = false, MainForm privateOf = null)
        {
            // Janela anônima (Private.cs): usa o motor, as listas, os favoritos e o histórico da janela principal,
            // mas nada do que acontece nela é gravado.
            _private = privateOf != null;
            _root = privateOf ?? this;
            _filters = privateOf?._filters ?? new FilterEngine();
            _favs = privateOf?._favs ?? new FavoritesStore();
            _history = privateOf?._history ?? new History();
            if (_private) _env = privateOf._env;
            _startHidden = background && !_private;
            if (_startHidden) Idle.Away = true; // esperando escondido desde o login: as tarefas de fundo podem rodar
            _startupUrls = (args ?? new string[0]).Where(a => !a.StartsWith("-", StringComparison.Ordinal)).Select(Url.FromArg).Where(u => u != null).ToList();
            _cfg = cfg ?? Config.Load();
            _envTask = engine;
            _theme = _private ? Theme.Private() : Theme.Current();
            _titleFilter = new WordFilter(_cfg.FilteredWords);
            _agentTemplate = _private ? privateOf._agentTemplate : Task.Run((Func<string>)LoadAgentTemplate);
            // As listas começam a ser lidas já, em outro núcleo (antes: só depois da janela montada). Com o motor ligando
            // mais cedo, elas têm de estar prontas mais cedo: as regras delas entram no script da primeira página.
            _onFiltersChanged = () => { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)OnFiltersChanged); } catch (InvalidOperationException) { } };
            _filters.Changed += _onFiltersChanged;
            if (!_private)
            {
                _filters.DeferDomains = _cfg.EngineBlocking && EngineBlock.LikelyActive();
                if (_cfg.ListMalware) _malwareReady = Task.Run((Action)MalwareGuard.Load); // a primeira página também é conferida
                if (!background) _filters.HoldUntil = _listsMayLoad.Task;
                _filters.Start(_cfg);
            }
            _onBattery = OnBattery();
            if (!_private)
                Task.Run(async () =>
                {
                    await Task.WhenAny(_filters.SignatureKnown, Task.Delay(1500)).ConfigureAwait(false);
                    if (_filters.EarlyScriptlets == null && !_filters.Ready.IsCompleted) return; // sem as regras +js seria montado de novo
                    try { BuildAgent(); } catch (Exception ex) { Log.Write("Adiantar o script: " + ex.Message); }
                });
            EarlyEngine.Pump(); // (o motor está ligando: ver Early.cs)
            if (!_private)
            {
                _favs.Load();
                _history.ScheduleLoad(); // na fila de folga (ou já, se você for digitar no endereço)
            }

            Text = _private ? Channel.Title + L.T(" (anônimo)") : Channel.Title;
            try { Icon = AppIcon(); } catch { }
            AutoScaleMode = AutoScaleMode.Dpi;
            var work = Screen.PrimaryScreen.WorkingArea;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(Math.Min(Dpi.S(this, 1280), work.Width * 9 / 10), Math.Min(Dpi.S(this, 820), work.Height * 9 / 10));
            MinimumSize = new Size(Dpi.S(this, 480), Dpi.S(this, 320));
            WindowState = FormWindowState.Maximized;

            EarlyEngine.Pump();
            if (!_private) Startup.Mark("janela começada");
            BuildUi();
            if (!_private) Startup.Mark("peças montadas");
            EarlyEngine.Pump();
            ApplyTheme();
            EarlyEngine.Pump();

            _housekeeping.Tick += (s, e) => Housekeeping();
            _spinner.Tick += (s, e) =>
            {
                // Redesenha só os ícones que estão girando (antes: a faixa inteira, 12 vezes por segundo).
                // (Minimizado ou coberto por outra janela, o relógio nem roda: SyncMinimized o para e o religa.)
                if (!_tabs.Any(t => t.Loading)) { _spinner.Stop(); _strip.Invalidate(); }
                else if (_minimized) _spinner.Stop();
                else _strip.InvalidateSpinners();
            };
            _saveSession.Tick += (s, e) => { _saveSession.Stop(); SaveSession(); };
            _saveConfig.Tick += (s, e) => { _saveConfig.Stop(); _cfg.Save(); };
            _titleCommit.Tick += (s, e) => CommitTitles(false);
            _agentTrickle.Tick += (s, e) => TrickleAgents();
            _suggestTimer.Tick += (s, e) => FetchWebSuggestions();
            _warmTimer.Tick += (s, e) => { _warmTimer.Stop(); WarmHost(_warmHost); };
            _onFavsChanged = () => { try { if (!IsDisposed) { _favBar.Relayout(); UpdateStar(); } } catch (ObjectDisposedException) { } };
            _favs.Changed += _onFavsChanged;
            Deactivate += (s, e) => { _suggest.HideList(); _strip.WindowActive = false; _strip.Invalidate(); };
            Activated += (s, e) => { _strip.WindowActive = true; _strip.Invalidate(); };
            Resize += (s, e) => _strip.Invalidate(); // troca maximizar/restaurar
            Move += (s, e) => _suggest.HideList();
            Resize += (s, e) => _suggest.HideList();
            if (!_startHidden) _housekeeping.Start(); // esperando escondido desde o login: começa ao aparecer

            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            if (!_private) Startup.Mark("janela montada");
        }

        // ================================================================== Interface

        void BuildUi()
        {
            _strip = new TabStrip { Dock = DockStyle.Top, Height = Dpi.S(this, 40), Tabs = _tabs };
            _strip.TabClicked += t => _ = Activate(t);
            _strip.TabCloseClicked += CloseTab;
            _strip.NewTabClicked += () => _ = NewTab(null, true);
            _strip.TabsReordered += ScheduleSave;
            _strip.TabRightClicked += ShowTabMenu;
            _strip.Paired = t => IsPaired(t);
            _strip.Maximized = () => IsHandleCreated && Frame.IsZoomed(Handle);
            EarlyEngine.Pump();
            _strip.TopResizeBand = () => CustomFrame && IsHandleCreated && !Frame.IsZoomed(Handle)
                ? Math.Max(Dpi.S(this, 4), Math.Min(Frame.Thickness(), Dpi.S(this, 6))) : 0;

            _toolbar = new Panel { Dock = DockStyle.Top, Height = Dpi.S(this, 44) };
            _back = new IconButton(Glyph.Back, L.T("Voltar (Alt+←)"), _tip);
            _forward = new IconButton(Glyph.Forward, L.T("Avançar (Alt+→)"), _tip);
            _reload = new IconButton(Glyph.Refresh, L.T("Recarregar (F5)"), _tip);
            _shield = new IconButton(Glyph.Shield, L.T("Bloqueio de anúncios"), _tip);
            _menuButton = new IconButton(Glyph.More, L.T("Menu"), _tip);
            EarlyEngine.Pump();
            _address = new AddressBox(_tip);
            _address.Star.Click += (s, e) => ToggleFavoriteCurrent();
            _address.Chip.Click += (s, e) => ShowSiteMenu();
            _address.Popup.Click += (s, e) => ShowPopupMenu();
            _address.Translate.Click += (s, e) => ToggleTranslate(_active);
            // Clique: os preços que você já viu e o "Comparar" (produto visto pela primeira vez: compara na hora).
            // Botão direito: silenciar a loja.
            _address.Shop.MouseUp += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) OnShopTagClick();
                else if (e.Button == MouseButtons.Right) ShowShopMenu();
            };
            _reader = new IconButton(Glyph.Reader, L.T("Modo leitura (F9)"), _tip);
            _reader.Draw = (g, area, color) => DrawnIcon.Glasses(g, area, color, _reader);
            _reader.Click += (s, e) => _ = ToggleReader(_active);
            EarlyEngine.Pump();
            _pdf = new IconButton("", L.T("Salvar a página em PDF"), _tip) { Label = "PDF", Inactive = true };
            _pdf.Click += (s, e) =>
            {
                if (_active != null && _active.IsPdf) _ = EditPdfOfTab(_active); // PDF aberto: editar (PdfEditor.cs)
                else _ = SavePdf(_active);
            };
            _splitBtn = new IconButton("", L.T("Dividir a tela"), _tip) { Draw = DrawSplitIcon };
            _splitBtn.Click += (s, e) => { if (e is MouseEventArgs me && me.Button != MouseButtons.Left) return; ToggleSplit(); };
            EarlyEngine.Pump();
            _downloadsBtn = new IconButton(Glyph.Download, L.T("Abrir a pasta de downloads (botão direito: mais opções)"), _tip);
            _downloadsBtn.Click += (s, e) => OpenDownloadsFolder();
            EarlyEngine.Pump();
            _toolbar.Controls.AddRange(new Control[] { _back, _forward, _reload, _address, _pdf, _reader, _splitBtn, _downloadsBtn, _shield, _menuButton });
            if (!_private) CreateExtensionButton(); // extensões não rodam na janela anônima
            EarlyEngine.Pump();
            InitToolbarEditing(); // barra montável (Toolbar.cs): arrastar itens e mudar a largura do endereço
            HookItemMenus();      // botão direito nos botões: opções e "Ocultar este botão"
            _toolbar.Layout += (s, e) => LayoutToolbar();

            _back.Click += (s, e) => { try { _active?.View?.CoreWebView2?.GoBack(); } catch { } };
            _forward.Click += (s, e) => { try { _active?.View?.CoreWebView2?.GoForward(); } catch { } };
            _reload.Click += (s, e) => ReloadOrStop();
            _shield.Click += (s, e) => ToggleBlockingForSite();
            _menuButton.Click += (s, e) => MainMenu().Show(_menuButton, new Point(_menuButton.Width, _menuButton.Height), ToolStripDropDownDirection.BelowLeft);

            _address.Box.KeyDown += OnAddressKeyDown;
            // Vai digitar: as sugestões precisam do histórico (se a fila de folga ainda não o leu, lê já, sem descanso).
            // Só tecla e clique contam: o foco automático da aba nova não é você digitando.
            _address.Box.KeyDown += (s, e) => { _addressKeys++; _history.Start(); };
            _address.Box.MouseDown += (s, e) => _history.Start();
            ((CleanCopyTextBox)_address.Box).CleanForCopy = (t) =>
            {
                var u = (t ?? "").Trim();
                return _cfg.CleanLinks && Url.IsWeb(u) && !_cfg.IsProtected(Url.Host(u)) ? LinkCleaner.Clean(u) : null;
            };
            _address.Box.TextChanged += OnAddressTextChanged;
            _address.Box.LostFocus += (s, e) => _suggest.HideList();
            EarlyEngine.Pump();
            _suggest = new SuggestPopup();
            _suggest.Chosen += ChooseSuggestion;

            EarlyEngine.Pump();
            _favBar = new FavoritesBar { Dock = DockStyle.Top, Height = Dpi.S(this, 34), Store = _favs, Visible = _cfg.ShowFavoritesBar, WidthMode = _cfg.FavWidth };
            _favBar.Open = (url, background) =>
            {
                if (background || _active == null) _ = NewTab(url, !background, _active);
                else { Navigate(_active, url); _active.View?.Focus(); }
            };
            _favBar.Edit = n => { using (var f = new EditFavoriteForm(_favs, n, false)) f.ShowDialog(this); };
            _favBar.AddCurrent = () => ToggleFavoriteCurrent();
            _favBar.NewFolder = () =>
            {
                var folder = FavNode.Folder(L.T("Nova pasta"));
                _favs.Data.Bar.Children.Add(folder);
                _favs.Commit();
                using (var f = new EditFavoriteForm(_favs, folder, true)) f.ShowDialog(this);
            };
            _favBar.HideBar = ToggleFavoritesBar;
            _favBar.Hovered = url => { if (_cfg.PreloadConnections) WarmHost(Url.Host(url)); };

            EarlyEngine.Pump();
            _line = new Panel { Dock = DockStyle.Top, Height = 1 };
            _content = new Panel { Dock = DockStyle.Fill };

            // Ordem importa para o encaixe: o último adicionado fica no topo.
            Controls.Add(_content);
            EarlyEngine.Pump();
            InitSplitUi(); // tela dividida (Split.cs): a divisória e a marca da metade atual
            Controls.Add(_line);
            Controls.Add(_favBar);
            EarlyEngine.Pump();
            Controls.Add(_toolbar);
            EarlyEngine.Pump();
            Controls.Add(_strip);
            EarlyEngine.Pump();

        }

        ToolStripRenderer _menuRenderer;

        /// <summary>O menu (⋯) é montado no primeiro clique, e não na abertura (são uns 30 itens).</summary>
        ContextMenuStrip MainMenu()
        {
            if (_menu == null)
            {
                BuildMenu();
                _menu.Renderer = _menuRenderer;
                _menu.BackColor = _theme.Toolbar;
            }
            return _menu;
        }

        void BuildMenu()
        {
            _menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true, Font = Fonts.Get("Segoe UI", 9.5f) };
            ToolStripMenuItem Item(string text, string keys, Action a)
            {
                var it = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = keys };
                it.Click += (s, e) => a();
                _menu.Items.Add(it);
                return it;
            }
            Item(L.T("Nova aba"), "Ctrl+T", () => _ = NewTab(null, true));
            Item(L.T("Nova janela anônima"), "Ctrl+Shift+N", () => OpenPrivateWindow());
            if (!_private)
            {
                var acc = new ToolStripMenuItem(L.T("Nova aba com outra conta"));
                foreach (var a in BrowserTab.Accounts)
                {
                    var id = a;
                    acc.DropDownItems.Add(new ToolStripMenuItem(L.T("Conta ") + id, null, (s, e) => _ = NewTab(null, true, _active, id)));
                }
                _menu.Items.Add(acc);
            }
            Item(L.T("Reabrir aba fechada"), "Ctrl+Shift+T", ReopenClosed);
            _menu.Items.Add(new ToolStripSeparator());
            Item(L.T("Histórico"), "Ctrl+H", OpenHistory);
            _miFavBar = Item(L.T("Mostrar barra de favoritos"), "Ctrl+Shift+B", ToggleFavoritesBar);
            _miSplit = Item(L.T("Dividir a tela"), null, ToggleSplit);
            _miShowButtons = Item(L.T("Mostrar botões ocultos"), null, ShowAllHiddenItems);
            if (!_private) Item(L.T("Importar dados de outro navegador…"), null, () => OpenImport(null));
            _menu.Items.Add(new ToolStripSeparator());
            Item(L.T("Esconder elemento…"), null, () => RunAgent("startPicker", true));
            Item(L.T("Mostrar conteúdo oculto nesta página"), null, () => RunAgent("toggleShow", false));
            _miBlockSite = Item(L.T("Bloqueio neste site"), null, ToggleBlockingForSite);
            _menu.Items.Add(new ToolStripSeparator());
            // Ferramentas de análise num submenu (como o "Mais ferramentas" do Chrome): o menu principal fica com o
            // que se usa no dia a dia.
            var tools = new ToolStripMenuItem(L.T("Mais ferramentas"));
            ToolStripMenuItem Tool(string text, string keys, Action a)
            {
                var it = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = keys };
                it.Click += (s, e) => a();
                tools.DropDownItems.Add(it);
                return it;
            }
            Tool(L.T("Gerenciador de tarefas"), "Shift+Esc", OpenTaskManager);
            Tool(L.T("Testar DNS…"), null, () => { using (var f = new DnsTestForm()) f.ShowDialog(this); });
            tools.DropDownItems.Add(new ToolStripSeparator());
            Tool(L.T("Diagnóstico desta página"), null, () => _ = ShowDiagnostics());
            _miCpuRec = Tool(L.T("Gravar picos de processador (10 min)"), null, ToggleCpuRecorder);
            _menu.Items.Add(tools);
            if (!_private) Item(L.T("Extensões…"), null, OpenExtensionsWindow); // extensões não rodam na janela anônima
            Item(L.T("Senhas…"), null, () => { using (var f = new PasswordsForm(url => _ = NewTab(url, true, _active))) f.ShowDialog(this); });
            Item(L.T("Cartões…"), null, OpenCardsWindow);
            Item(L.T("Editar um PDF do computador…"), null, EditPdfFromDisk);
            Item(L.T("Atualizar listas de bloqueio"), null, () => _ = UpdateListsNow());
            Item(L.T("Configurações"), null, OpenSettings);
            Item(L.T("Sobre o Akauan"), null, ShowAbout);
            // Com a inicialização rápida, fechar a janela deixa o Akauan esperando escondido: aqui ele sai de vez.
            if (!_private) _miQuit = Item(L.T("Sair do Akauan"), null, QuitForReal);
            _menu.Opening += (s, e) =>
            {
                bool web = _active?.View?.CoreWebView2 != null && SiteOf(_active).Length > 0;
                foreach (ToolStripItem it in _menu.Items)
                {
                    it.ForeColor = _theme.Text;
                    if (it is ToolStripMenuItem mi && mi.HasDropDownItems)
                    {
                        // Submenus (outra conta, mais ferramentas): mesmas cores do menu.
                        mi.DropDown.Renderer = _menuRenderer;
                        mi.DropDown.BackColor = _theme.Toolbar;
                        if (mi.DropDown is ToolStripDropDownMenu dd) dd.ShowImageMargin = false;
                        foreach (ToolStripItem c in mi.DropDownItems) c.ForeColor = _theme.Text;
                    }
                }
                _miBlockSite.Enabled = web;
                _miBlockSite.Checked = web && !_cfg.IsBlockingDisabled(SiteOf(_active));
                _miFavBar.Checked = _cfg.ShowFavoritesBar;
                _miSplit.Text = InSplit ? L.T("Desfazer a tela dividida") : L.T("Dividir a tela");
                _miShowButtons.Visible = _cfg.HiddenToolbarItems.Count > 0;
                _miCpuRec.Text = CpuRecording ? L.T("Parar a gravação de picos e ver o relatório") : L.T("Gravar picos de processador (10 min)");
                if (_miQuit != null) _miQuit.Visible = _cfg.QuickStart;
            };
        }

        void ApplyTheme()
        {
            BackColor = _theme.Strip;
            _strip.Theme = _theme;
            if (_splitBar != null) { _splitBar.BackColor = _theme.Strip; _splitMark.BackColor = _theme.Accent; }
            _toolbar.BackColor = _theme.Toolbar;
            _line.BackColor = _theme.Border;
            _content.BackColor = _theme.Toolbar;
            foreach (var b in new[] { _back, _forward, _reload, _reader, _pdf, _splitBtn, _downloadsBtn, _shield, _menuButton }.Concat(_extButtons.Values).Concat(_extButton != null ? new[] { _extButton } : new IconButton[0]))
            { b.Theme = _theme; b.BackColor = _theme.Toolbar; b.Invalidate(); }
            _notice?.ApplyTheme(_theme);
            ThemeSidePanel();
            _address.Theme = _theme;
            _favBar.Theme = _theme;
            _favBar.BackColor = _theme.Toolbar;
            _favBar.ThemeChanged();
            ThemeUpdateBar();
            _suggest.Theme = _theme;
            _address.BackColor = _theme.Toolbar;
            _address.ApplyColors();
            _menuRenderer = new ToolStripProfessionalRenderer(new MenuColors(_theme));
            if (_menu != null) { _menu.Renderer = _menuRenderer; _menu.BackColor = _theme.Toolbar; }
            if (IsHandleCreated) Native.SetDarkTitleBar(Handle, _theme.Dark);
            UpdateShield();
            _strip.Invalidate();
        }

        void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General) return;
            ForgetTaskbarTheme(); // a barra de tarefas pode ter mudado de clara para escura (ou o contrário)
            if (_private || !IsHandleCreated) return; // a anônima é sempre escura
            BeginInvoke((Action)(() =>
            {
                var t = Theme.Current();
                if (t.Dark != _theme.Dark) { _theme = t; ApplyTheme(); }
                if (_mediaTab != null) UpdateMediaBar(); // ícones da miniatura na cor nova
            }));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.SetDarkTitleBar(Handle, _theme.Dark);
            Frame.Refresh(Handle); // aplica a janela sem barra de título
        }

        // ================================================================== Janela sem barra de título
        // Como no Edge: as abas ocupam o lugar da barra de título. A janela continua sendo uma
        // janela normal do Windows (bordas, sombra, cantos arredondados, encaixe nas laterais,
        // Win+setas); só a faixa do título deixa de existir e passa a ser desenhada pelo Akauan.

        bool CustomFrame => !_fullscreen && FormBorderStyle == FormBorderStyle.Sizable;

        protected override void WndProc(ref Message m)
        {
            if (HandleMediaMessage(ref m)) return; // botões de música na miniatura da barra de tarefas (MediaBar.cs)
            if (!CustomFrame) { base.WndProc(ref m); return; }
            switch (m.Msg)
            {
                case Frame.WM_NCCALCSIZE:
                    if (m.WParam == IntPtr.Zero) break;
                    {
                        // Deixa o Windows calcular as bordas e devolve o topo para a área da janela.
                        var before = Frame.ReadRect(m.LParam);
                        base.WndProc(ref m);
                        var after = Frame.ReadRect(m.LParam);
                        after.Top = before.Top + (Frame.IsZoomed(Handle) ? Frame.Thickness() : 0); // maximizada: não cortar o topo
                        Frame.WriteRect(m.LParam, after);
                        m.Result = IntPtr.Zero;
                        return;
                    }
                case Frame.WM_NCHITTEST:
                    {
                        base.WndProc(ref m);
                        if (m.Result.ToInt64() != Frame.HTCLIENT) return; // bordas laterais e de baixo: o Windows cuida
                        long lp = m.LParam.ToInt64();
                        m.Result = (IntPtr)FrameHit(PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF))));
                        return;
                    }
                // O botão maximizar é do Windows (assim aparece o menu de layouts do Windows 11),
                // mas quem o desenha e trata o clique é o Akauan.
                case Frame.WM_NCMOUSEMOVE:
                    if (m.WParam.ToInt64() == Frame.HTMAXBUTTON)
                    {
                        _strip.SetMaxState(true, (Control.MouseButtons & MouseButtons.Left) != 0 && _maxPressed);
                        Frame.TrackLeave(Handle);
                        m.Result = IntPtr.Zero;
                        return;
                    }
                    _strip.SetMaxState(false, false);
                    break;
                case Frame.WM_NCMOUSELEAVE:
                    _strip.SetMaxState(false, false);
                    _maxPressed = false;
                    break;
                case Frame.WM_NCLBUTTONDOWN:
                case Frame.WM_NCLBUTTONDBLCLK:
                    if (m.WParam.ToInt64() == Frame.HTMAXBUTTON)
                    {
                        _maxPressed = true;
                        _strip.SetMaxState(true, true);
                        m.Result = IntPtr.Zero;
                        return;
                    }
                    break;
                case Frame.WM_NCLBUTTONUP:
                    if (m.WParam.ToInt64() == Frame.HTMAXBUTTON)
                    {
                        bool was = _maxPressed;
                        _maxPressed = false;
                        _strip.SetMaxState(true, false);
                        if (was) WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                        m.Result = IntPtr.Zero;
                        return;
                    }
                    break;
            }
            base.WndProc(ref m);
        }

        bool _maxPressed;

        /// <summary>Para um ponto da área da janela: arrastar, redimensionar pelo topo, maximizar ou normal.</summary>
        int FrameHit(Point p)
        {
            if (!_strip.Visible || !_strip.Bounds.Contains(p)) return Frame.HTCLIENT;
            switch (_strip.HitPart(new Point(p.X - _strip.Left, p.Y - _strip.Top)))
            {
                case TabStrip.Part.ResizeTop:
                    int corner = Frame.Thickness() * 2;
                    return p.X < corner ? Frame.HTTOPLEFT : p.X >= ClientSize.Width - corner ? Frame.HTTOPRIGHT : Frame.HTTOP;
                case TabStrip.Part.Caption: return Frame.HTCAPTION;
                case TabStrip.Part.Max: return Frame.HTMAXBUTTON;
                default: return Frame.HTCLIENT;
            }
        }

        // ================================================================== Inicialização

        Task _startPage;

        /// <summary>
        /// Abertura, chamada por Main antes de mostrar a janela: abas, motor e página primeiro. A janela é criada peça por
        /// peça, e entre uma e outra o motor é atendido (pump): se ele ficar pronto nesse meio-tempo, a página é pedida na
        /// hora. Antes, ele esperava a janela inteira ficar pronta: uns 0,1 s em toda abertura.
        /// </summary>
        public void BeginOpening(Action pump)
        {
            _ = Handle; // (os avisos que vêm de outros núcleos chegam por ela)
            Startup.Mark("alça da janela");
            pump();
            PrepareStartTabs();
            pump();
            StartEarlyView();
            _startPage = OpenStartPageAsync();
            Startup.Mark("abas montadas");
            pump();
            CreatePieces(pump);
            Startup.Mark("peças da janela");
            // O motor ficou pronto antes da janela e a página já foi pedida: ele vai perguntar se pode abri-la, e só a busca
            // depois da resposta. Uns poucos ms; desenhar a janela primeiro custaria uns 30 a ela.
            if (_startPage != null && _startTab?.View != null)
                for (var w = System.Diagnostics.Stopwatch.StartNew(); !_pageAsked && w.ElapsedMilliseconds < 30; System.Threading.Thread.Sleep(1)) pump();
        }

        bool _pageAsked; // o motor já perguntou se pode abrir a primeira página
        // Só na abertura. Quem espera continua depois de o motor receber a resposta, nunca no meio dela.
        TaskCompletionSource<bool> _asked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task OpenStartPageAsync()
        {
            if (_prewarmTask == null) return;
            try { await _prewarmTask; } catch (Exception ex) { Log.Write("Motor da primeira aba: " + ex.Message); return; }
            var page = RequestStartPage(); // (null se a janela já chegou nela primeiro)
            if (page != null) await page;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (_envTask == null) _envTask = EngineBoot.CreateEnvironmentAsync(_cfg);
            _envTask.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) _env = t.Result; },
                TaskScheduler.FromCurrentSynchronizationContext());
            // A janela já existe, mas ainda não apareceu: as abas entram agora (aparecem já no primeiro desenho) e o
            // motor da primeira começa a ser montado enquanto a janela é desenhada (antes: só depois de ela aparecer).
            if (!_private && !_startHidden)
            {
                Startup.Mark("janela criada");
                PrepareStartTabs();
                StartEarlyView();
            }
        }

        bool _startPrepared;
        BrowserTab _startTab;

        /// <summary>
        /// O que abrir: as abas da última vez (padrão), uma página em branco ou uma página escolhida, mais os links
        /// pedidos. As abas restauradas só carregam quando você clica nelas. Monta as abas sem ativar nenhuma.
        /// </summary>
        void PrepareStartTabs()
        {
            if (_startPrepared) return;
            _startPrepared = true;
            // Reabrir pela atualização do motor sempre volta às mesmas abas.
            bool restoreOnce = File.Exists(Paths.RestoreOnce);
            if (restoreOnce) { try { File.Delete(Paths.RestoreOnce); } catch { } }
            bool restore = restoreOnce || (_cfg.StartupMode != "branco" && _cfg.StartupMode != "pagina");
            BrowserTab toActivate = null;
            if (restore)
            {
                var session = LoadSession();
                var missing = new List<BrowserTab>();
                foreach (var st in session.Tabs)
                    if (!string.IsNullOrEmpty(st.Url))
                    {
                        // Ícone só da memória: os que estão no disco chegam logo depois (a janela não espera o disco).
                        var bt = new BrowserTab { Url = st.Url, Title = st.Title ?? "", Account = BrowserTab.ValidAccount(st.Account) };
                        if (FaviconCache.TryPeek(st.Url, out var ic)) bt.Favicon = CloneImage(ic); else missing.Add(bt);
                        _tabs.Add(bt);
                    }
                if (_tabs.Count > 0) toActivate = _tabs[Math.Max(0, Math.Min(session.Active, _tabs.Count - 1))];
                if (missing.Count > 0)
                    FaviconCache.LoadInBackground(missing.Select(t => t.Url), () =>
                    {
                        try
                        {
                            BeginInvoke((Action)(() =>
                            {
                                foreach (var t in missing)
                                    if (t.Favicon == null && _tabs.Contains(t) && FaviconCache.TryPeek(t.Url, out var img)) t.Favicon = CloneImage(img);
                                _strip.Invalidate();
                            }));
                        }
                        catch { }
                    });
            }
            foreach (var u in _startupUrls)
            {
                var t = new BrowserTab { Url = u, Title = "" };
                _tabs.Add(t);
                toActivate = t;
            }
            _startupUrls.Clear();
            if (_tabs.Count == 0)
            {
                // Nenhuma aba para voltar: a aba nova da abertura (a mesma que NewTab montaria).
                string target = null;
                if (_cfg.StartupMode == "pagina" && !string.IsNullOrWhiteSpace(_cfg.StartupPage)) target = Url.FromInput(_cfg.StartupPage, _cfg);
                else if (_cfg.StartupMode == "branco") target = "about:blank";
                if (target == null) target = string.IsNullOrWhiteSpace(_cfg.HomePage) ? "about:blank" : Url.FromInput(_cfg.HomePage, _cfg);
                toActivate = new BrowserTab { Url = target ?? "about:blank", Title = "" };
                _tabs.Add(toActivate);
            }
            _startTab = toActivate;
            _strip.Active = toActivate;
            _strip.Invalidate();
        }

        Task _prewarmTask;

        /// <summary>
        /// Abertura: o motor da primeira aba começa a ser montado já, escondido, pelo mesmo caminho da inicialização
        /// rápida (o motor aquecido vira a primeira aba). O motor trabalha em outro processo: ele e a janela andam juntos.
        /// Primeira aba de outra conta: não adianta (o aquecido é da conta principal), fica como antes.
        /// </summary>
        void StartEarlyView()
        {
            if (_private || _prewarm != null || _prewarmTask != null || _envTask == null) return;
            if (_startTab != null && _startTab.Account != null) { EarlyEngine.Take()?.Discard(); return; }
            _prewarmTask = WarmViewAsync();
        }

        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr hwnd, IntPtr parent);

        /// <summary>Um motor escondido (1×1), pronto para virar a próxima aba da conta principal.</summary>
        async Task WarmViewAsync()
        {
            var early = EarlyEngine.Take(); // na abertura: o que Main já deixou ligando, antes de esta janela existir
            var env = await _envTask;
            if (IsDisposed || _prewarm != null) { early?.Discard(); return; }
            var v = early?.View ?? new WebView2 { Visible = false, Size = new Size(1, 1) };
            _content.Controls.Add(v);
            if (early != null)
            {
                if (GetParent(v.Handle) != _content.Handle) SetParent(v.Handle, _content.Handle);
                v.Size = _content.ClientSize; // já no tamanho da página: a primeira não é desenhada duas vezes
            }
            _prewarm = v;
            _prewarmSeq = ++_viewSeq;
            await (early?.Ready ?? v.EnsureCoreWebView2Async(env));
            Startup.Mark("motor da primeira aba");
            if (_env == null) _env = env;
            await PrepareWarmAsync(v);
        }

        /// <summary>
        /// Janela na tela, motor ainda ligando: as listas são conferidas e o script das páginas é montado nessa espera.
        /// Quando o motor fica pronto, é só registrar.
        /// </summary>
        async Task PrebuildAgentAsync()
        {
            try { await ListsGate(); BuildAgent(); }
            catch (Exception ex) { Log.Write("Adiantar o script: " + ex.Message); }
        }

        readonly TaskCompletionSource<bool> _firstPage = new TaskCompletionSource<bool>();

        BrowserTab _loadedEarly;
        bool _finishedEarly; // terminou, bem ou mal

        /// <summary>
        /// A primeira aba acabou de ir para a frente. Se a página dela chegou antes disso, os avisos que só valem para a aba
        /// da frente (endereço que imita marca, extensão na loja) não tinham onde aparecer: vão agora.
        /// </summary>
        void CatchUp()
        {
            bool finished = _finishedEarly;
            var loaded = _loadedEarly;
            _finishedEarly = false;
            _loadedEarly = null;
            if (finished) Startup.Finish("janela e página prontas");
            var src = _active?.View?.CoreWebView2?.Source;
            if (src == null) return;
            OfferExtensionInstall(_active);
            if (loaded == _active) CheckLookalike(_active, src);
        }

        bool _arrived;
        readonly TaskCompletionSource<bool> _firstLoaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// A primeira página começou a chegar: o que esperava por ela (ler as listas inteiras, ligar as extensões) começa quando
        /// ela terminar de abrir e for desenhada, ou 0,3 s depois, se for uma página demorada.
        /// </summary>
        async Task SettleAsync()
        {
            if (await Task.WhenAny(_firstLoaded.Task, Task.Delay(300)) == _firstLoaded.Task) await Task.Delay(50);
            _firstPage.TrySetResult(true);
        }

        /// <summary>
        /// A primeira página da abertura já chegou (ou se passaram 0,8 s): até lá, extensões e conferência das regras do
        /// motor esperam. O motor pergunta ao Akauan antes de abrir a página, e ele tem de estar livre para responder.
        /// </summary>
        async Task FirstPageOrSoonAsync() { if (!_firstPage.Task.IsCompleted) { await Task.WhenAny(_firstPage.Task, Task.Delay(800)); _firstPage.TrySetResult(true); } }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _shownOnce = true;
            if (!_housekeeping.Enabled) _housekeeping.Start();
            if (_private) { await ShowPrivateAsync(); return; }
            Startup.Mark("janela na tela");
            if (_pageAsked) _listsMayLoad.TrySetResult(false);
            StartCoverWatch();
            if (_cfg.QuickStart) SingleInstance.SetAutoStart(true); // mantém o caminho certo, se a pasta mudou

            // Abas montadas na criação da janela (OnLoad); vindo da inicialização rápida, agora.
            PrepareStartTabs();
            StartEarlyView();
            var toActivate = _startTab;
            // Aba nova: o endereço já recebe o que você digitar, antes de o motor terminar de montar a página.
            if (toActivate != null && Url.Display(toActivate.Url).Length == 0) { _address.Box.Text = ""; FocusAddress(); }

            try
            {
                _env = await _envTask;
            }
            catch (WebView2RuntimeNotFoundException)
            {
                MessageBox.Show(this, L.T("O componente WebView2 do Windows não foi encontrado.\n\n") +
                    L.T("Instale o \"Microsoft Edge WebView2 Runtime\" pelo site da Microsoft e abra o Akauan de novo."),
                    L.T("Akauan"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
                return;
            }
            catch (Exception ex)
            {
                Log.Write("Falha ao iniciar o motor: " + ex);
                MessageBox.Show(this, L.T("Não foi possível iniciar o motor do navegador.\n\n") + ex.Message +
                    L.T("\n\nSe outra janela do Akauan estiver aberta com configurações diferentes, feche-a e tente de novo."),
                    L.T("Akauan"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
                return;
            }

            _ = PrebuildAgentAsync();
            if (_prewarm != null && !_prewarm.Visible && _prewarm.Width > 1) _prewarm.Size = _content.ClientSize; // (agora maximizada)

            if (toActivate == null || !_tabs.Contains(toActivate)) await NewTab(null, true); // (fechada enquanto o motor ligava)
            else
            {
                _strip.Invalidate();
                if (toActivate.Creating && _startPage != null) await _startPage; // pedida antes da janela, ainda entrando
                await Activate(toActivate);
            }
            CatchUp();
            _opening.TrySetResult(true);
            WatchEngineUpdates();
            _ = RefreshEngineBlockAsync(); // regras no motor (em segundo plano; o bloqueio antigo vale até o teste passar)
            OfferImportOnce();
            ScheduleBackgroundWork(); // ícones, extensões e senhas, na fila de folga
            _ = Idle.Enqueue("sites maliciosos", MalwareGuard.Load, 1500); // lista de malware também para a página aberta
            if (_cfg.PreloadConnections)
            {
                // Aquece os sites da barra de favoritos alguns segundos depois de abrir, em segundo plano.
                var hosts = FavoriteBarHosts();
                _ = Idle.Enqueue("endereços dos favoritos", () => DnsWarm.WarmMany(hosts), 4000, 1500);
            }
        }

        // ================================================================== Inicialização rápida

        bool _startHidden, _shownOnce;
        FormWindowState _lastState = FormWindowState.Maximized; // para voltar de minimizado como estava

        protected override void OnResize(EventArgs e)
        {
            if (WindowState != FormWindowState.Minimized) _lastState = WindowState;
            base.OnResize(e);
            SyncMinimized();
        }

        // ================================================================== Janela minimizada

        bool _minimized, _pageHadFocus;

        /// <summary>
        /// Minimizar não avisa o motor sozinho: a aba ativa continuaria "na tela", desenhando animações e
        /// decodificando cada quadro de vídeo que ninguém vê. Escondida, a página para de ser desenhada, os relógios
        /// dela ficam limitados e o Windows baixa a prioridade do processo. Áudio (música, chamadas) e envios em
        /// andamento continuam: a página não é congelada.
        /// </summary>
        void SyncMinimized()
        {
            // Minimizado, ou coberto por inteiro por outra janela (Covered.cs): a página não aparece, então não desenha.
            bool min = WindowState == FormWindowState.Minimized || _covered;
            UpdateAway();
            if (min == _minimized) return;
            _minimized = min;
            SyncSidePanel();
            // O giro das abas carregando: parado fora da vista (antes acordava 10 vezes por segundo para não desenhar
            // nada); de volta à vista, segue de onde estiver.
            if (min) _spinner.Stop();
            else
            {
                if (_tabs.Any(x => x.Loading)) _spinner.Start();
                _strip.Invalidate();
            }
            var t = _active;
            if (t == null) return;
            var v = t.View;
            if (v == null || t.Creating) return;
            try
            {
                if (min)
                {
                    // Esconder um controle com o foco o passa adiante (para a barra de endereço): guarda para devolver.
                    _pageHadFocus = v.ContainsFocus || ActiveControl == v;
                    v.Visible = false;
                    if (InSplit && Partner(t)?.View != null) Partner(t).View.Visible = false;
                }
                else
                {
                    v.Visible = true;
                    v.BringToFront();
                    if (InSplit) LayoutSplit();
                    if (_pageHadFocus) v.Focus(); // espaço, setas e o S/D voltam a valer para a página
                }
            }
            catch (Exception ex) { Log.Write("Minimizar: " + ex.Message); }
        }
        WebView2 _prewarm;

        /// <summary>A fila de folga (Idle.cs) conta a janela principal fora da vista como você parado.</summary>
        void UpdateAway()
        {
            if (_private) return;
            Idle.Away = !Visible || _parked || WindowState == FormWindowState.Minimized || _covered;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            UpdateAway();
        }

        /// <summary>Com a inicialização rápida, o Akauan nasce escondido no login e só aparece quando chamado.</summary>
        protected override void SetVisibleCore(bool value)
        {
            if (_startHidden && value)
            {
                if (!IsHandleCreated)
                {
                    CreateHandle();
                    _ = PrewarmAsync();
                }
                value = false;
            }
            base.SetVisibleCore(value);
        }

        /// <summary>
        /// Deixa o motor pronto enquanto o Akauan espera escondido: os arquivos dele saem do disco para a memória e
        /// o processo principal fica de pé. Começa uns segundos depois do login, para não disputar com o Windows.
        /// </summary>
        async Task PrewarmAsync()
        {
            try
            {
                await Task.Delay(8000);
                if (_shownOnce || _envTask == null || _prewarmTask != null) return;
                await _envTask;
                if (_shownOnce) return;
                await (_prewarmTask = WarmViewAsync());
                if (!_shownOnce)
                {
                    await Idle.Enqueue("adiantar a abertura", HiddenWarm.Run);
                    if (!_shownOnce && !_firstShow) CreatePieces(null);
                    if (!_shownOnce) RestWarm(); // esperando desde o login: memória no mínimo, como depois de fechar
                }
                Log.Write("Inicialização rápida: motor pronto, esperando");
            }
            catch (Exception ex) { Log.Write("Inicialização rápida: " + ex.Message); }
        }

        /// <summary>A primeira aba de verdade ficou pronta: o motor de aquecimento não é mais necessário.</summary>
        void DropPrewarm()
        {
            var p = _prewarm;
            if (p == null) return;
            _prewarm = null;
            _prewarmTask = null;
            if (ReferenceEquals(_preparedView, p)) _preparedView = null;
            BeginInvoke((Action)(() => { try { _content.Controls.Remove(p); p.Dispose(); } catch { } }));
        }

        /// <summary>Alguém abriu o Akauan de novo (ícone, link de outro programa): mostra esta janela.</summary>
        public void ActivateFromOtherInstance(string[] urls)
        {
            // Outra cópia do Akauan (outra pasta ou versão) quer assumir: se esta só esperava escondida, ela sai.
            if (urls != null && urls.Length > 0 && urls[0] == SingleInstance.TakeOverLine)
            {
                if (ExitForOtherCopy()) return;
                urls = urls.Skip(1).ToArray(); // com a janela na tela: ela só aparece, como sempre
            }
            var safe = (urls ?? new string[0]).Select(Url.FromArg).Where(u => u != null).ToList();
            if (_quickParked) { _ = UnparkQuickAsync(safe); return; } // fechada com a inicialização rápida (QuickPark.cs)
            if (_parked) { Unpark(safe); return; } // estava fora da tela esperando as janelas anônimas fecharem
            if (!_shownOnce && !_startHidden) { _ = OpenLinksAsync(safe); return; } // janela ainda sendo montada: as abas entram depois da primeira
            if (!_shownOnce)
            {
                // Estava esperando escondido: aparece agora, com as abas e os links pedidos (QuickPark.cs).
                _ = FirstShowAsync(safe);
                return;
            }
            if (WindowState == FormWindowState.Minimized) WindowState = _lastState;
            Show();
            Activate();
            BringToFront();
            _ = OpenLinksAsync(safe);
        }

        /// <summary>Links chegando enquanto a primeira aba ainda abre: esperam por ela, e o último pedido fica na frente.</summary>
        async Task OpenLinksAsync(List<string> urls)
        {
            if (urls.Count == 0) return;
            if (!_opening.Task.IsCompleted) await Task.WhenAny(_opening.Task, Task.Delay(20000));
            if (IsDisposed) return;
            foreach (var u in urls) _ = NewTab(u, true, _active);
        }

        /// <summary>A abertura em andamento (terminada quando a primeira aba está na tela).</summary>
        TaskCompletionSource<bool> _opening = new TaskCompletionSource<bool>();

        readonly TaskCompletionSource<bool> _listsMayLoad = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); // true: a página espera por elas (FilterEngine.HoldUntil)
        Task _malwareReady;
        Task _listsGate;

        /// <summary>
        /// A primeira página espera as listas de bloqueio ficarem prontas (no máximo 2 s; quase sempre já estão).
        /// Sem isso, os anúncios dela passavam. Feito uma vez só, logo antes de configurar a primeira aba.
        /// </summary>
        Task ListsGate() => _listsGate ?? (_listsGate = WaitListsOnce());

        async Task WaitListsOnce()
        {
            if (!_filters.Ready.IsCompleted)
            {
                // Bloqueio dentro do motor já instalado: o motor bloqueia com as regras que já tem, e a página não
                // precisa esperar (o 1,6 s da abertura em que as listas foram reinterpretadas). Só o filtro do Akauan
                // depende das listas carregadas.
                if (!(_cfg.EngineBlocking && EngineBlock.LikelyActive())) await Task.WhenAny(_filters.Ready, Task.Delay(2000));
                else
                {
                    await Task.WhenAny(_filters.SignatureKnown, _filters.Ready, Task.Delay(1000));
                    // As regras das listas para os scripts dos sites (+js) só valem na primeira página se já estiverem no
                    // script dela. Quase sempre há uma cópia só delas; sem a cópia, um instante de tolerância.
                    if (_filters.EarlyScriptlets == null && !_filters.Ready.IsCompleted) await Task.WhenAny(_filters.Ready, Task.Delay(150));
                }
                Startup.Mark(_filters.Ready.IsCompleted ? "esperou as listas" : "listas depois (o motor já bloqueia)");
            }
            PreactivateEngineBlock();
            // O motor não começou bloqueando: quem filtra é o Akauan, e a primeira página espera os domínios.
            // (Com as listas ainda carregando, o que está em uso é o conjunto inicial, de umas dezenas de domínios.)
            if (!_engine.Active)
            {
                await DomainsForPageAsync();
                Startup.Mark("domínios das listas");
            }
            if (_malwareReady != null && !_malwareReady.IsCompleted) await Task.WhenAny(_malwareReady, Task.Delay(500));
        }

        // ================================================================== Adiantar conexões

        List<string> AllFavoriteUrls()
        {
            var urls = new List<string>();
            void Walk(FavNode n) { if (n == null) return; if (n.IsFolder) { foreach (var c in n.Children) Walk(c); } else if (!string.IsNullOrEmpty(n.Url)) urls.Add(n.Url); }
            Walk(_favs.Data.Bar);
            Walk(_favs.Data.Other);
            return urls;
        }

        List<string> FavoriteBarHosts()
        {
            var hosts = new List<string>();
            void Add(FavNode n) { var h = Url.Host(n.Url); if (h.Length > 0 && !hosts.Contains(h)) hosts.Add(h); }
            foreach (var n in _favs.Data.Bar.Children)
            {
                if (!n.IsFolder) Add(n);
                else foreach (var c in n.Children) if (!c.IsFolder) Add(c);
                if (hosts.Count >= 40) break;
            }
            return hosts;
        }

        /// <summary>Para onde o Enter vai levar: o site digitado/autocompletado, a sugestão principal ou o buscador.</summary>
        string PredictHost()
        {
            var text = _address.Box.Text;
            if (!SearchSuggest.ShouldQuery(text))
            {
                var url = Url.FromInput(text, _cfg);
                return url == null ? null : Url.Host(url);
            }
            var top = _suggest.Items.FirstOrDefault(i => i.Kind != Suggestion.Kinds.Search);
            if (top != null && top.Score > 3) return Url.Host(top.Url);
            return Url.Host(_cfg.SearchUrl("x")); // vai pesquisar: adianta a conexão com o buscador
        }

        void ScheduleWarm(string host)
        {
            if (string.IsNullOrEmpty(host)) return;
            _warmHost = host;
            _warmTimer.Stop();
            _warmTimer.Start();
        }

        void WarmHost(string host)
        {
            host = (host ?? "").ToLowerInvariant();
            if (_private || !DnsWarm.Valid(host)) return; // anônima: nada vai para o cache de nomes do Windows antes da hora
            DnsWarm.Warm(host);
            // Antes, o Akauan também colocava um aviso de "conectar já" dentro da página aberta. Só que a página
            // consegue ver o que entra nela: descobriria o site que você está digitando ou o favorito sob o mouse.
            // Agora o adiantamento fica só no DNS do Windows, fora da página.
        }

        static Image CloneImage(Image i) => i == null ? null : new Bitmap(i);

        /// <summary>Na primeira vez, oferece trazer favoritos e histórico do Edge.</summary>
        void OfferImportOnce()
        {
            if (_cfg.ImportOffered) return;
            _cfg.ImportOffered = true;
            _cfg.Save();
            if (!_favs.IsEmpty) return;
            var sources = Importer.Detect();
            var preferred = sources.FirstOrDefault(x => x.Browser == "Edge") ?? sources.FirstOrDefault();
            if (preferred == null) return;
            BeginInvoke((Action)(() =>
            {
                if (MessageBox.Show(this, L.T("Quer trazer seus favoritos e o histórico do ") + preferred.Browser + L.T(" para o Akauan?\n\n") +
                        L.T("Dá para fazer isso depois pelo menu ⋯ > Importar dados de outro navegador."),
                        L.T("Akauan"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    OpenImport(preferred.Browser);
            }));
        }

        /// <summary>
        /// Senha que só o script do Akauan conhece (nova a cada abertura). O código por página (AgentNonce) não serve para os
        /// quadros internos: eles não se apresentam, e o Akauan nunca lhes responde.
        /// </summary>
        static readonly string AgentKey = NewKey();
        static string NewKey()
        {
            var b = new byte[16];
            using (var r = new System.Security.Cryptography.RNGCryptoServiceProvider()) r.GetBytes(b); // (o Create() genérico lê a configuração do .NET do disco)
            return BitConverter.ToString(b).Replace("-", "");
        }
        static bool HasKey(Dictionary<string, object> m) => m.TryGetValue("key", out var k) && k as string == AgentKey;

        static string LoadAgentTemplate()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Pluma.agent.js"))
            using (var r = new StreamReader(s))
                return ScriptText.Latin1(ScriptText.Compact(L.Js(r.ReadToEnd())));
        }

        /// <summary>O script das páginas. (Na abertura é montado em outro núcleo; quem precisar dele antes espera o fim.)</summary>
        string BuildAgent() { lock (_agentGate) return BuildAgentNow(); }
        readonly object _agentGate = new object();

        string BuildAgentNow()
        {
            var cfg = new Dictionary<string, object>
            {
                { "key", AgentKey },
                { "track", _cfg.CleanLinks ? LinkCleaner.ParamNames : null },
                { "blockAv1", _cfg.BlockAv1 },
                { "ytLite", _cfg.YouTubeLite },
                { "blockAutoplay", _cfg.BlockAutoplay },
                { "autoplayAllow", _cfg.AutoplayAllowedSites.Select(s => Url.SiteKey((s ?? "").Trim().ToLowerInvariant())).Where(s => s.Length > 0).ToList() },
                { "embeds", _cfg.EmbedsOnDemand },
                { "embedHosts", EmbedHosts },
                { "prefetch", _cfg.Prefetch && !_onBattery },
                { "words", WordFilter.ForAgent(_cfg.FilteredWords) },
                { "protectedSites", _cfg.ProtectedSites.Select(s => Url.SiteKey((s ?? "").Trim().ToLowerInvariant())).Where(s => s.Length > 0).ToList() },
                { "speed", 1.0 },
                { "ytAds", _cfg.YouTubeAds && !Packaged.Yes }, // versão da Loja: só o que as listas gerais fazem (ver FilterEngine.OwnRules)
                { "shop", _cfg.ShopHints || _cfg.StoreAgeAlert }, // (o alerta de loja recém-criada também usa a página de produto)
                { "cards", _cfg.CardFill || _cfg.CardSaveOffer },
                { "prerender", !_cfg.PrerenderOff },
                { "private", _private },
                { "clipGuard", true },
                { "payCheck", _cfg.PaymentCheck },
                { "blockOff", _cfg.BlockingDisabledSites.Select(s => Url.SiteKey((s ?? "").Trim().ToLowerInvariant())).Where(s => s.Length > 0).ToList() },
            };
            // Montado uma vez e reaproveitado em cada aba nova enquanto nada mudar (antes: uma cópia de ~200 KB por aba).
            var json = ScriptText.Latin1(Json.Of(cfg)); // (palavras filtradas e sites com letras de outros alfabetos)
            var sl = ScriptletPart();
            if (_agentBuilt != null && json == _agentCfg && ReferenceEquals(sl, _agentSl)) return _agentBuilt;
            _agentCfg = json; _agentSl = sl;
            return _agentBuilt = _agentTemplate.Result.Replace("/*PLUMA_CONFIG*/{}", json) + sl;
        }
        string _agentBuilt, _agentCfg, _agentSl;

        string _slData, _slOff, _slScript = "";

        /// <summary>Regras +js das listas, no mesmo script do agente (precisam rodar antes do site). Montado uma vez.</summary>
        string ScriptletPart()
        {
            // Current nunca é null: antes de as listas carregarem, é o conjunto inicial, sem regra +js nenhuma.
            var data = _filters.Current?.ScriptletData ?? _filters.EarlyScriptlets ?? "";
            if (data.Length == 0) return "";
            var off = _cfg.ProtectedSites.Concat(_cfg.BlockingDisabledSites)
                .Select(x => Url.SiteKey((x ?? "").Trim().ToLowerInvariant())).Where(x => x.Length > 0).Distinct().ToList();
            var offKey = string.Join("\n", off);
            // Pelo conteúdo: as mesmas regras chegam duas vezes na abertura (adiantadas e, depois, com as listas).
            if (offKey == _slOff && string.Equals(data, _slData, StringComparison.Ordinal)) { _slData = data; return _slScript; }
            _slScript = "\n;" + Scriptlets.Script(data, off); // ";" separa os dois scripts com segurança
            _slData = data;
            _slOff = offKey;
            return _slScript;
        }

        // ================================================================== Abas

        async Task NewTab(string url, bool activate, BrowserTab after = null, string account = null)
        {
            var target = url ?? (string.IsNullOrWhiteSpace(_cfg.HomePage) ? "about:blank" : Url.FromInput(_cfg.HomePage, _cfg));
            var t = new BrowserTab { Url = target, Title = "", Account = _private ? null : BrowserTab.ValidAccount(account) };
            int idx = after != null ? _tabs.IndexOf(after) + 1 : _tabs.Count;
            _tabs.Insert(Math.Max(0, Math.Min(idx, _tabs.Count)), t);
            _strip.Invalidate();
            if (activate) await Activate(t);
            else await EnsureView(t, true);
        }

        async Task Activate(BrowserTab tab)
        {
            if (tab == null || !_tabs.Contains(tab)) return;
            _suggest?.HideList();
            var prev = _active;
            _active = tab;
            tab.LastActive = DateTime.Now;
            if (tab.MemLow)
            {
                tab.MemLow = false;
                try { if (tab.View?.CoreWebView2 != null) tab.View.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal; } catch { }
            }
            if (prev != null && prev != tab)
            {
                prev.LastActive = DateTime.Now;
                // Some quem saiu da tela (a aba anterior e, se ela estava dividida, a outra metade dela).
                foreach (var h in new[] { prev, Partner(prev) })
                    if (h?.View != null && !OnScreen(h)) h.View.Visible = false;
            }
            _strip.Active = tab;
            _strip.Invalidate();
            UpdateToolbar();
            int keys0 = _addressKeys;
            // Aba nova ainda sem motor: o endereço já recebe o que você digitar.
            if (tab.View == null && Url.Display(tab.Url).Length == 0 && !_address.Box.Focused) FocusAddress();

            if (tab.View == null) await EnsureView(tab, true);
            if (_active != tab || tab.View == null) return;
            try { if (tab.View.CoreWebView2 != null && tab.View.CoreWebView2.IsSuspended) tab.View.CoreWebView2.Resume(); } catch { }
            RefreshAgent(tab); // ficou com o script de antes de uma troca (estava congelada ou ainda na fila)
            tab.View.Visible = !_minimized;
            tab.View.BringToFront();
            if (InSplit) _ = ShowPartner(); else LayoutSplit();
            // Loja aberta numa aba de fundo: o aviso aparece quando você chega nela (o de preço, se houver, vem
            // primeiro e já cobre o convite genérico).
            ShowPriceNotice(tab);
            // Loja nova aberta em segundo plano: a consulta já ficou guardada, o aviso vem na hora.
            if (!_private && ShopCurrent(tab)) _ = CheckStoreAgeAsync(tab, tab.ShopUrl);
            ShowShopNotice(tab);
            ShowMalwareNotice(tab); // site malicioso barrado nesta aba enquanto ela estava em segundo plano
            // Link aberto em segundo plano (botão do meio, Ctrl+clique): o aviso de endereço suspeito vem agora.
            try { var src = tab.View.CoreWebView2?.Source; if (Url.IsWeb(src)) CheckLookalike(tab, src); } catch { }
            // Você começou a digitar no endereço enquanto a aba montava: o foco fica lá (antes, ia para a página
            // ou selecionava tudo, e a próxima tecla apagava o que já estava escrito).
            if (_addressKeys != keys0 && _address.Box.Focused) { }
            else if (Url.Display(tab.Url).Length == 0 && !tab.OpenedByPage) { if (!_address.Box.Focused) FocusAddress(); }
            else tab.View.Focus();
            UpdateToolbar();
            ExtTabActivated(tab);
        }

        int _addressKeys; // teclas na barra de endereço (para saber se você digitou enquanto a aba montava)

        async Task EnsureView(BrowserTab tab, bool navigate)
        {
            if (tab.View != null || tab.Creating) return;
            tab.Creating = true;
            WebView2 v = null;
            // O editor de PDF abre num perfil só dele: extensão que lê "todos os sites" leria também o PDF do computador ou
            // do banco (o Chrome não deixa sem uma permissão à parte). Outro endereço nessa aba: volta à conta principal.
            if (!_private && IsPdfEditorUrl(tab.Url)) tab.Account = BrowserTab.PdfAccount;
            else if (tab.Account == BrowserTab.PdfAccount) tab.Account = null;
            try
            {
                var env = await _envTask;
                // O motor escondido ainda está sendo montado (abertura ou inicialização rápida): espera por ele em vez
                // de montar um segundo (os dois disputariam o processador, e um seria jogado fora).
                var pending = _prewarmTask;
                if (!_private && tab.Account == null && pending != null && !pending.IsCompleted)
                {
                    try { await pending; } catch (Exception ex) { Log.Write("Motor da primeira aba: " + ex.Message); }
                }
                var warm = _prewarm;
                if (warm != null && !warm.IsDisposed && warm.CoreWebView2 != null && tab.Account == null) // (o aquecido é da conta principal)
                {
                    // Inicialização rápida: o motor aquecido escondido vira a primeira aba (antes era descartado e
                    // outro era montado do zero, uns 150 a 300 ms a mais para a primeira página aparecer).
                    _prewarm = null;
                    v = warm;
                    tab.ViewSeq = _prewarmSeq;
                    v.Dock = DockStyle.Fill;
                    v.DefaultBackgroundColor = Color.White;
                    v.Visible = OnScreen(tab) && !_minimized;
                    // Esperando escondido, ele ficou com a memória no mínimo: como aba, volta ao normal.
                    try { v.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal; } catch { }
                    Startup.Mark("motor reaproveitado");
                }
                else
                {
                    v = new WebView2 { Dock = DockStyle.Fill, Visible = OnScreen(tab), DefaultBackgroundColor = Color.White };
                    _content.Controls.Add(v);
                    tab.ViewSeq = ++_viewSeq; // antes de criar: o motor numera na ordem em que os pedidos chegam
                    if (_private)
                    {
                        // Perfil anônimo do motor: cookies, cache e dados dos sites ficam só na memória e somem
                        // quando a última aba anônima fecha.
                        var o = env.CreateCoreWebView2ControllerOptions();
                        o.IsInPrivateModeEnabled = true;
                        await v.EnsureCoreWebView2Async(env, o);
                    }
                    else if (tab.Account != null)
                    {
                        // Outra conta: um perfil do motor só dela (cookies e logins separados, guardados no disco).
                        var o = env.CreateCoreWebView2ControllerOptions();
                        o.ProfileName = "conta" + tab.Account;
                        await v.EnsureCoreWebView2Async(env, o);
                    }
                    else await v.EnsureCoreWebView2Async(env);
                    Startup.Mark("motor da aba");
                }
                if (IsDisposed || !_tabs.Contains(tab)) { try { _content.Controls.Remove(v); v.Dispose(); } catch { } return; }
                // As listas carregaram enquanto o motor montava a aba (antes era uma coisa depois da outra).
                await ListsGate();
                await Configure(tab, v);
                DropPrewarm();
                if (IsDisposed || !_tabs.Contains(tab)) { try { _content.Controls.Remove(v); v.Dispose(); } catch { } return; } // fechada (ou a janela) durante a criação
                tab.View = v;
                // Você pode ter trocado de aba enquanto esta era criada.
                v.Visible = OnScreen(tab) && !_minimized;
                if (tab == _active) v.BringToFront();
                // O que protege a página já está ligado (Configure): ela é pedida agora, e o resto é ligado em seguida.
                if (navigate) NavigateCore(tab, tab.Url);
                Startup.Mark("página pedida");
                if (!_firstPage.Task.IsCompleted) v.CoreWebView2.ContentLoading += (s, e) => { if (!_arrived) { _arrived = true; Startup.Mark("página chegando"); _ = SettleAsync(); } };
                if (navigate && _asked != null)
                {
                    // Abertura: antes de buscar a página, o motor pergunta se pode. Responder logo vale mais que ligar o resto
                    // (uns 25 ms na primeira vez), que fica para logo depois da resposta: a página ainda está a caminho.
                    await Task.WhenAny(_asked.Task, Task.Delay(50));
                    _asked = null;
                    if (IsDisposed || tab.View != v || !_tabs.Contains(tab)) return; // fechada nesse meio-tempo
                }
                ConfigureRest(tab, v);
                HookSplit(tab, v);
                ExtTabReady(tab);
                if (!_pendingExtensionsDone && !_extensionsStarting && !_private && tab.Account == null) _ = Guarded(StartExtensionsSoonAsync(v));
            }
            catch (Exception ex)
            {
                Log.Write("Falha ao criar aba: " + ex);
                if (v != null && tab.View == null) { _content.Controls.Remove(v); v.Dispose(); }
            }
            finally { tab.Creating = false; }
        }

        bool _extensionsStarting;

        async Task StartExtensionsSoonAsync(WebView2 v)
        {
            _extensionsStarting = true;
            try
            {
                await FirstPageOrSoonAsync();
                CoreWebView2Profile profile = null;
                try { profile = v.CoreWebView2?.Profile; } catch (ObjectDisposedException) { } // aba fechada nesse meio-tempo: a próxima tenta
                if (!IsDisposed && !_pendingExtensionsDone) await StartExtensionsAsync(profile);
            }
            finally { _extensionsStarting = false; }
        }

        // Motor aquecido já configurado (PrepareWarm): o que não depende da aba foi feito enquanto ele esperava.
        WebView2 _preparedView;
        string _preparedScript;
        Task<string> _preparedScriptId; // o motor pode ainda estar guardando o script (ver PrepareWarmAsync)

        /// <summary>A parte da configuração que não depende da aba: opções do motor e do perfil.</summary>
        static void PrepareCore(CoreWebView2 core)
        {
            var st = core.Settings;
            st.IsStatusBarEnabled = true;
            st.AreDevToolsEnabled = true;
            st.IsZoomControlEnabled = true;
            st.AreBrowserAcceleratorKeysEnabled = true;
            st.IsPasswordAutosaveEnabled = true;
            st.IsGeneralAutofillEnabled = true;
            st.IsWebMessageEnabled = true;
            st.AreHostObjectsAllowed = false; // o Akauan não expõe nada às páginas
            try
            {
                core.Profile.IsPasswordAutosaveEnabled = true;
                core.Profile.IsGeneralAutofillEnabled = true;
                core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Auto;
                // "Equilibrado", o padrão do Edge (antes: "Básico", mais fraco).
                core.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.Balanced;
            }
            catch (Exception ex) { Log.Write("Perfil: " + ex.Message); }
        }

        /// <summary>
        /// Motor aquecido (abertura ou inicialização rápida): resolve as listas e o bloqueio no motor, aplica as opções
        /// e registra o script das páginas antes de ele virar aba. Antes, isso tudo acontecia depois do clique (de 80 a
        /// 330 ms nas aberturas aquecidas do registro de abertura).
        /// </summary>
        async Task PrepareWarmAsync(WebView2 v)
        {
            try
            {
                await ListsGate();
                if (_prewarm != v || v.CoreWebView2 == null) return;
                var script = BuildAgent();
                var pending = v.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(script);
                PrepareCore(v.CoreWebView2); // enquanto o motor guarda o script (quem espera o "guardei" é Configure)
                _preparedView = v;
                _preparedScript = script;
                _preparedScriptId = pending;
                Startup.Mark("motor da primeira aba configurado");
            }
            catch (Exception ex) { Log.Write("Configurar o motor aquecido: " + ex.Message); }
        }

        async Task Configure(BrowserTab tab, WebView2 v)
        {
            var core = v.CoreWebView2;
            bool prepared = ReferenceEquals(v, _preparedView);
            var preId = prepared ? _preparedScriptId : null;
            string preScript = prepared ? _preparedScript : null;
            _preparedView = null; _preparedScript = null; _preparedScriptId = null;
            if (!prepared) PrepareCore(core);

            // Com o bloqueio dentro do motor funcionando, os pedidos nem passam pelo Akauan.
            // (Outra conta e janela anônima: o motor só assume depois de testado naquele perfil, Accounts.cs.)
            tab.FilterOn = !EngineHandles(tab);
            var domains = tab.FilterOn ? DomainsForPageAsync() : null;
            if (tab.FilterOn) SetResourceFilters(core, true);
            core.WebResourceRequested += (s, e) => OnResource(tab, e);
            core.NavigationStarting += (s, e) => OnNavigationStarting(tab, e);
            core.NavigationCompleted += (s, e) =>
            {
                if (e.NavigationId == tab.CanceledNavigationId) return; // trocada pelo endereço limpo
                if (!e.IsSuccess && e.NavigationId == tab.NavigationId) BackToShownSite(tab);
                OnNavigationCompleted(tab, e.IsSuccess);
            };
            core.SourceChanged += (s, e) => OnSourceChanged(tab);
            core.WebMessageReceived += (s, e) => OnMessage(tab, e);
            HookPdfEditor(tab, core); // editor de PDF (PdfEditor.cs): endereço interno https://pdf.akauan/
            ConfigureGuards(tab, v);

            var agent = BuildAgent();
            if (preId != null && ReferenceEquals(preScript, agent))
            {
                // O script registrado de antemão continua valendo (nada mudou nas opções nem nas listas).
                tab.AgentScriptIds.Clear();
                // Só com o "guardei" do motor o script vale com certeza para a próxima página (é o que a documentação
                // garante): a página espera por ele. O que há para ligar na aba foi ligado nessa espera.
                await AdoptAgent(tab, core, preId, ++tab.AgentGen);
            }
            else
            {
                var old = preId != null ? AdoptAgent(tab, core, preId, -1) : null; // (sai assim que o motor disser o número dele)
                await InstallAgent(tab, core, agent);
                if (old != null) await old; // a página não é pedida com os dois registrados
            }
            if (domains != null) await domains;
            // As listas (ou uma opção) mudaram nessa espera: quem troca o script das abas (RefreshAgents) ainda não via esta.
            var now = BuildAgent();
            if (!ReferenceEquals(agent, now)) await InstallAgent(tab, core, now);
        }

        /// <summary>
        /// Quem filtra esta aba é o Akauan (outra conta, janela anônima, motor ainda não testado): a página espera a lista de
        /// domínios, que fica no disco enquanto ninguém precisa dela. Uma vez por abertura do Akauan (uns 0,1 s); depois, nada.
        /// </summary>
        async Task DomainsForPageAsync()
        {
            _listsMayLoad.TrySetResult(true);
            if (!_filters.Ready.IsCompleted) await Task.WhenAny(_filters.Ready, Task.Delay(2000));
            var load = _filters.EnsureDomainsAsync();
            if (!load.IsCompleted) await Task.WhenAny(load, Task.Delay(2000)); // (arquivo estragado: as listas são relidas, e a página não fica presa)
        }

        /// <summary>
        /// Script pedido de antemão: quando o motor diz o número dele, passa a ser o da aba. Se nesse meio-tempo a aba
        /// ganhou um mais novo (gen), este sai.
        /// </summary>
        async Task AdoptAgent(BrowserTab t, CoreWebView2 core, Task<string> pending, int gen)
        {
            string id;
            try { id = await pending; }
            catch (Exception ex)
            {
                Log.Write("Registrar script: " + ex.Message);
                if (gen == t.AgentGen) try { await InstallAgent(t, core, BuildAgent()); } catch { } // de novo, para as próximas páginas da aba
                return;
            }
            if (gen == t.AgentGen) t.AgentScriptIds.Add(id);
            else try { core.RemoveScriptToExecuteOnDocumentCreated(id); } catch { }
        }

        /// <summary>
        /// O que protege a página, ligado antes de pedi-la: pop-ups, quadros internos (cartões, comando colado, Pix),
        /// permissões, certificado e downloads. O resto (ConfigureRest) pode chegar uns ms depois.
        /// </summary>
        void ConfigureGuards(BrowserTab tab, WebView2 v)
        {
            var core = v.CoreWebView2;
            core.NewWindowRequested += (s, e) => OnNewWindow(tab, e);
            HookCards(tab, core); // cartões: também nos quadros internos (onde ficam os campos dos intermediadores)
            core.PermissionRequested += (s, e) => OnPermission(tab, e);
            // Certificado recusado: a página de aviso continua sendo a do motor; aqui só fica a marca para o cadeado não mentir.
            core.ServerCertificateErrorDetected += (s, e) => { Security.MarkBadCertificate(e.RequestUri); if (tab == _active) BeginInvoke((Action)UpdateSiteChip); };
            core.ProcessFailed += (s, e) => OnProcessFailed(tab, e);
            if (_private) core.DownloadStarting += (s, e) => OnPrivateDownload(tab, e); // programa: pede confirmação (Guard.cs)
            // Numa página muito rápida, o título e o ícone podem chegar antes de ConfigureRest. (Aba ainda sem View: é o título
            // da página vazia do motor recém-criado, e o guardado da sessão não pode dar lugar a ele.)
            core.HistoryChanged += (s, e) => { if (tab == _active) UpdateToolbar(); };
            core.DocumentTitleChanged += (s, e) => { if (tab.View != null) OnTitleChanged(tab); };
            core.FaviconChanged += (s, e) => _ = LoadFavicon(tab);
        }

        /// <summary>
        /// Os avisos que só servem com a página já na tela (som, tela cheia, menu, teclas). Ligados logo depois de
        /// pedi-la: o motor já vai buscando o endereço enquanto isso.
        /// </summary>
        void ConfigureRest(BrowserTab tab, WebView2 v)
        {
            var core = v.CoreWebView2;
            // Fecha depois que o evento termina: destruir a aba dentro do próprio evento dela é arriscado.
            core.WindowCloseRequested += (s, e) => BeginInvoke((Action)(() => CloseTab(tab)));
            HookMedia(tab, core); // som tocando: botões de música na barra de tarefas
            core.ContextMenuRequested += (s, e) => OnContextMenu(tab, e);
            core.ContainsFullScreenElementChanged += (s, e) => SetFullscreen(core.ContainsFullScreenElement, Url.Host(core.Source));
            v.KeyDown += (s, e) => { if (HandleShortcut(e.KeyData, true)) { e.Handled = true; e.SuppressKeyPress = true; } };
        }

        /// <summary>
        /// Registra o script das páginas na aba, tirando todos os anteriores. Duas trocas ao mesmo tempo (aba
        /// sendo criada enquanto as listas terminam de carregar) deixavam um script velho esquecido, e ele,
        /// por rodar primeiro, impedia o novo: a aba ficava presa à configuração antiga.
        /// </summary>
        async Task InstallAgent(BrowserTab t, CoreWebView2 core, string script)
        {
            int gen = ++t.AgentGen;
            string id;
            try { id = await core.AddScriptToExecuteOnDocumentCreatedAsync(script); }
            catch (Exception ex) { Log.Write("Registrar script: " + ex.Message); return; }
            if (gen != t.AgentGen)
            {
                // Uma troca mais nova já está a caminho (ou a aba foi descarregada): esta sai.
                try { core.RemoveScriptToExecuteOnDocumentCreated(id); } catch { }
                return;
            }
            foreach (var old in t.AgentScriptIds)
                try { core.RemoveScriptToExecuteOnDocumentCreated(old); } catch { }
            t.AgentScriptIds.Clear();
            t.AgentScriptIds.Add(id);
        }

        void NavigateCore(BrowserTab tab, string url)
        {
            var core = tab.View?.CoreWebView2;
            if (core == null) { tab.Url = url; return; }
            tab.OwnUri = url;
            try { core.Navigate(url); }
            catch (ArgumentException) { try { core.Navigate(_cfg.SearchUrl(url)); } catch { } }
        }

        void Navigate(BrowserTab tab, string url)
        {
            if (tab == null || url == null) return;
            if (tab.Account == BrowserTab.PdfAccount && tab.View != null && !IsPdfEditorUrl(url)) { _ = NewTab(url, true, tab); return; } // o PDF em edição fica
            tab.Url = url;
            if (tab.View == null) _ = EnsureView(tab, true);
            else NavigateCore(tab, url);
        }

        void CloseTab(BrowserTab tab)
        {
            if (tab == null) return;
            int i = _tabs.IndexOf(tab);
            if (i < 0) return;
            if (tab.HistTitle != null && !_private) { _history.SetTitle(tab.HistUrl, tab.HistTitle); tab.HistTitle = null; }
            var url = tab.View?.CoreWebView2?.Source ?? tab.Url;
            if (Url.Display(url).Length > 0)
            {
                _closed.Add(new SessionTab { Url = url, Title = tab.Title, Account = tab.Account });
                if (_closed.Count > 25) _closed.RemoveAt(0);
            }
            // Uma das metades fechou: a outra volta a ocupar a tela inteira (e vira a atual, se a fechada era).
            BrowserTab next = null;
            if (IsPaired(tab))
            {
                var p = Partner(tab);
                bool showing = InSplit;
                _splitA = _splitB = null;
                _fsTab = null;
                if (p?.View != null) p.View.Dock = DockStyle.Fill;
                if (_splitBar != null) _splitBar.Visible = _splitMark.Visible = false;
                if (showing && tab == _active) next = p;
            }
            _tabs.RemoveAt(i);
            ExtTabGone(tab);
            DisposeView(tab);
            tab.Favicon?.Dispose();
            tab.Favicon = null;
            if (_tabs.Count == 0) { Close(); return; }
            if (tab == _active)
            {
                _active = null;
                _ = Activate(next != null && _tabs.Contains(next) ? next : _tabs[Math.Min(i, _tabs.Count - 1)]);
            }
            _strip.Invalidate();
            ScheduleSave();
        }

        void DisposeView(BrowserTab tab)
        {
            var v = tab.View;
            tab.View = null;
            tab.ExtTarget = null;
            tab.AgentScriptIds.Clear();
            tab.AgentGen++;
            tab.AgentStale = false; // o motor novo, quando vier, registra o script atual (Configure)
            tab.Loading = false;
            if (v == null) return;
            try { _content.Controls.Remove(v); v.Dispose(); } catch (Exception ex) { Log.Write("Dispose: " + ex.Message); }
            MediaTabGone(tab);
        }

        void ReopenClosed()
        {
            if (_closed.Count == 0) return;
            var last = _closed[_closed.Count - 1];
            _closed.RemoveAt(_closed.Count - 1);
            _ = NewTab(last.Url, true, _active, last.Account);
        }

        void Cycle(int dir)
        {
            if (_tabs.Count < 2 || _active == null) return;
            int i = (_tabs.IndexOf(_active) + dir + _tabs.Count) % _tabs.Count;
            _ = Activate(_tabs[i]);
        }

        // ================================================================== Eventos do motor

        void OnResource(BrowserTab tab, CoreWebView2WebResourceRequestedEventArgs e)
        {
            if (tab.BlockingOff || tab.PageHost.Length == 0) return; // antes de ler qualquer coisa do pedido
            string uri;
            try { uri = e.Request.Uri; } catch { return; }
            if (uri == null || uri.Length < 10) return;
            if (IsPdfEditorUrl(uri)) return; // arquivos do editor de PDF, do próprio Akauan
            char c0 = uri[0];
            if (c0 != 'h' && c0 != 'w') return; // só http(s) e ws(s)
            bool isDoc = e.ResourceContext == CoreWebView2WebResourceContext.Document;
            if (isDoc && uri == tab.PendingNavigationUri) return; // a própria página que você abriu
            var page = tab.PageHost;
            if (page.Length == 0 || tab.BlockingOff) return;
            var host = Url.Host(uri);
            if (!_filters.Decide(uri, host, page, TypeOf(e.ResourceContext), isDoc, _cfg.EmbedsOnDemand, out var rule))
            {
                if (e.ResourceContext == CoreWebView2WebResourceContext.Script && Url.Registrable(host) != Url.Registrable(page))
                    BrowserTab.Remember(tab.RecentAllowedScripts, host);
                return;
            }
            e.Response = BlockedResponse(e);
            tab.BlockedCount++;
            BrowserTab.Remember(tab.RecentBlocked, host);
            if (rule != null) BrowserTab.Remember(tab.RecentRules, rule.Length > 140 ? rule.Substring(0, 140) + "…" : rule);
        }

        /// <summary>O tipo do pedido no vocabulário das listas ($script, $media...).</summary>
        static ReqType TypeOf(CoreWebView2WebResourceContext c)
        {
            switch (c)
            {
                case CoreWebView2WebResourceContext.Document: return ReqType.Subdocument; // a página em si nem chega aqui
                case CoreWebView2WebResourceContext.Script: return ReqType.Script;
                case CoreWebView2WebResourceContext.Image: return ReqType.Image;
                case CoreWebView2WebResourceContext.Media: return ReqType.Media;
                case CoreWebView2WebResourceContext.Stylesheet: return ReqType.Stylesheet;
                case CoreWebView2WebResourceContext.Font: return ReqType.Font;
                case CoreWebView2WebResourceContext.XmlHttpRequest:
                case CoreWebView2WebResourceContext.Fetch: return ReqType.Xhr;
                case CoreWebView2WebResourceContext.Websocket: return ReqType.Websocket;
                case CoreWebView2WebResourceContext.Ping: return ReqType.Ping;
                default: return ReqType.Other;
            }
        }

        /// <summary>
        /// Vídeo de 1 segundo, preto e mudo (2 KB): o que o player recebe no lugar do vídeo de propaganda. Com um erro,
        /// alguns players ficam esperando; com um vídeo vazio, terminam o "anúncio" e seguem para o vídeo de verdade.
        /// </summary>
        static readonly byte[] BlankMp4 = Convert.FromBase64String(BlankMp4Base64);

        static readonly byte[] EmptyGif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");

        /// <summary>
        /// O que o site recebe no lugar do que foi bloqueado. Muitos detectores de bloqueador só observam se o
        /// script de anúncio deu erro ao carregar; por isso, como no uBlock, script e consultas recebem uma
        /// resposta vazia "bem-sucedida" e imagem recebe um pixel transparente. O conteúdo bloqueado continua
        /// sem chegar: só o erro deixa de existir.
        /// </summary>
        CoreWebView2WebResourceResponse BlockedResponse(CoreWebView2WebResourceRequestedEventArgs e)
        {
            try
            {
                switch (e.ResourceContext)
                {
                    case CoreWebView2WebResourceContext.Script:
                        return _env.CreateWebResourceResponse(new MemoryStream(new byte[0]), 200, "OK",
                            "Content-Type: application/javascript; charset=utf-8\r\nCache-Control: no-store");
                    case CoreWebView2WebResourceContext.Image:
                        return _env.CreateWebResourceResponse(new MemoryStream(EmptyGif), 200, "OK",
                            "Content-Type: image/gif\r\nCache-Control: no-store");
                    case CoreWebView2WebResourceContext.Media:
                        // Pedido de pedaço do vídeo (Range): devolve o arquivo inteiro, que é minúsculo.
                        return _env.CreateWebResourceResponse(new MemoryStream(BlankMp4), 200, "OK",
                            "Content-Type: video/mp4\r\nContent-Length: " + BlankMp4.Length + "\r\nAccept-Ranges: none\r\nAccess-Control-Allow-Origin: *\r\nCache-Control: no-store");
                    case CoreWebView2WebResourceContext.XmlHttpRequest:
                    case CoreWebView2WebResourceContext.Fetch:
                    {
                        // Consulta de outro site: a resposta precisa autorizar a página, senão o navegador a
                        // transforma em erro (e o detector de bloqueador percebe).
                        string headers = "Content-Type: text/plain\r\nCache-Control: no-store";
                        var h = e.Request.Headers;
                        if (h.Contains("Origin"))
                        {
                            var origin = (h.GetHeader("Origin") ?? "").Replace("\r", "").Replace("\n", "");
                            if (origin.Length > 0 && origin.Length < 300)
                                headers += "\r\nAccess-Control-Allow-Origin: " + origin + "\r\nAccess-Control-Allow-Credentials: true";
                        }
                        return _env.CreateWebResourceResponse(new MemoryStream(new byte[0]), 200, "OK", headers);
                    }
                }
            }
            catch (Exception ex) { Log.Write("Resposta de bloqueio: " + ex.Message); }
            return _env.CreateWebResourceResponse(null, 403, "Bloqueado", "");
        }

        /// <summary>Endereço da página montada pelo próprio Akauan (modo leitura).</summary>
        static bool IsReaderUri(string u) =>
            u != null && (u == "about:blank" || u.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase));

        void OnNavigationStarting(BrowserTab tab, CoreWebView2NavigationStartingEventArgs e)
        {
            _pageAsked = true;
            if (_shownOnce) _listsMayLoad.TrySetResult(false); // sem pressa: quem bloqueia é o motor (janela ainda não apareceu: OnShown)
            _asked?.TrySetResult(true);
            _pageStarted?.TrySetResult(true); // (a janela só esperava isto para aparecer)
            if (tab.OwnUri != null && SameAddress(tab.OwnUri, e.Uri)) { tab.OwnNavigationId = e.NavigationId; tab.OwnUri = null; }
            bool cleaned = tab.CleanUri != null && SameAddress(tab.CleanUri, e.Uri); // o pedido original já passou por aqui
            tab.CleanUri = null; // qualquer outra navegação no lugar dela: o pedido antigo não vale mais
            if (PopupLandedOnAd(tab, e) || (!cleaned && BlockTabUnder(tab, e))) return; // propaganda (Guard.cs)
            if (BlockMalwareNavigation(tab, e)) return; // site das listas de malware (Malware.cs)
            if (!tab.ReaderPending && TryCleanNavigation(tab, e)) return;
            tab.PendingNavigationUri = e.Uri;
            tab.NavigationId = e.NavigationId;
            // Só a navegação do próprio modo leitura (página montada pelo Akauan) consome o "pendente": se a página
            // original disparar outra navegação no mesmo instante, o endereço da barra não fica preso ao site antigo.
            if (tab.ReaderPending && IsReaderUri(e.Uri)) { tab.ReaderPending = false; tab.PageHost = tab.ReaderHost ?? ""; }
            else { tab.ReaderPending = false; tab.ReaderOf = null; tab.PageHost = Url.Host(e.Uri); }
            ApplySiteFlags(tab);
            SyncResourceFilter(tab);
            tab.BlockedCount = 0;
            tab.HelloSinceNav = false;
            tab.AgentExposed = false;
            tab.PageLang = ""; // página nova: o idioma vem de novo do agente
            tab.BlockedPopups.Clear();
            tab.RecentBlocked.Clear();
            tab.RecentRules.Clear();
            tab.RecentAllowedScripts.Clear();
            tab.Loading = true;
            if (!_spinner.Enabled && !_minimized) _spinner.Start();
            if (tab == _active) UpdateToolbar();
        }

        /// <summary>
        /// Link de rastreio (redirecionamento ou parâmetros utm_, fbclid...): cancela e abre o endereço limpo.
        /// Voltar, avançar e recarregar não são mexidos.
        /// Se foi a página que pediu, é ela que abre o endereço limpo (OpenFromPage). Aberto pelo Akauan, o endereço
        /// chegaria ao outro site como se você o tivesse digitado, com os cookies que o navegador só manda nesse caso
        /// (SameSite=Strict): um site malicioso poria um "utm_" no endereço de uma ação do seu banco para usar a sua sessão.
        /// </summary>
        bool TryCleanNavigation(BrowserTab tab, CoreWebView2NavigationStartingEventArgs e)
        {
            if (!_cfg.CleanLinks) return false;
            string uri = e.Uri;
            if (!Url.IsWeb(uri)) return false;
            try { if (e.NavigationKind != CoreWebView2NavigationKind.NewDocument) return false; }
            catch { } // motor antigo sem essa informação: segue
            var clean = LinkCleaner.Clean(uri);
            if (clean == null) return false;
            // Sites protegidos (bancos e afins): nada é mexido, nem na ida nem na chegada.
            if (_cfg.IsProtected(Url.Host(uri)) || _cfg.IsProtected(Url.Host(clean))) return false;
            bool own = e.NavigationId == tab.OwnNavigationId;
            if (!own)
            {
                // Redirecionamento: o endereço de destino é segredo do outro site, a página não pode ficar sabendo dele.
                // Mesmo site da página: ele já sabe de onde você veio. Nos dois casos, o parâmetro sai na chegada (agent.js).
                if (e.IsRedirected || Url.Registrable(ShownHost(tab)) == Url.Registrable(Url.Host(clean))) return false;
                // Formulário enviado: aberto de novo, perderia o que você escreveu.
                try { if (e.RequestHeaders.Contains("Content-Type") || e.RequestHeaders.Contains("Origin")) return false; } catch { }
            }
            // O site devolveu o parâmetro de novo (redirecionamento que exige o utm): deixa passar, sem laço.
            if (clean == tab.LastCleanedUrl && (DateTime.UtcNow - tab.LastCleanedAt).TotalSeconds < 10) return false;
            tab.LastCleanedUrl = clean;
            tab.LastCleanedAt = DateTime.UtcNow;
            e.Cancel = true;
            tab.CanceledNavigationId = e.NavigationId;
            BeginInvoke((Action)(() => { if (!_tabs.Contains(tab)) return; if (own) NavigateCore(tab, clean); else _ = OpenFromPage(tab, clean); }));
            return true;
        }

        /// <summary>O mesmo endereço, escrito de jeitos diferentes ("site.com" e "site.com/", acento e %C3%A1)?</summary>
        static bool SameAddress(string a, string b)
        {
            if (a == b) return true;
            try { return Uri.UnescapeDataString(new Uri(a).AbsoluteUri) == Uri.UnescapeDataString(new Uri(b).AbsoluteUri); }
            catch { return false; }
        }

        /// <summary>
        /// A página que está na tela abre o endereço, como num link dela. Sem dizer de que página veio (o link original
        /// pode ter pedido isso). Se a página atrapalhar o link, vai pelo "location", que ela não consegue trocar.
        /// </summary>
        async Task OpenFromPage(BrowserTab tab, string url)
        {
            var js = Json.Of(url);
            tab.CleanUri = url;
            try
            {
                await tab.View.CoreWebView2.ExecuteScriptAsync(
                    "(function(u){try{var a=document.createElement('a');a.rel='noreferrer';a.href=u;a.click()}catch(e){location.href=u}})(" + js + ")");
                await Task.Delay(1000);
                if (tab.CleanUri != url || !_tabs.Contains(tab) || tab.View?.CoreWebView2 == null) return; // já foi
                await tab.View.CoreWebView2.ExecuteScriptAsync("location.href=" + js);
            }
            catch (Exception ex) { Log.Write("Abrir o link limpo: " + ex.Message); }
        }

        /// <summary>
        /// O site que está na tela. PageHost muda quando a navegação começa (o bloqueio precisa dele antes de a página
        /// chegar), e a página da tela pode pedir o endereço de um banco e desistir no meio: com PageHost, ela ganharia o
        /// selo de "site protegido", os pop-ups liberados para o outro site e o silêncio dos avisos de golpe.
        /// </summary>
        static string ShownHost(BrowserTab t)
        {
            try { return t == null ? "" : Url.Host(t.ReaderOf ?? t.View?.CoreWebView2?.Source ?? ""); } catch { return ""; }
        }

        /// <summary>
        /// Site com a marca de certificado ruim que abriu: o certificado agora é bom, ou você mandou continuar mesmo assim?
        /// Pergunta ao motor, só nesse caso. "secure" é a resposta dele quando nada está errado (e quando você nunca aceitou
        /// o certificado ruim desse site: o que veio por ele pode ter ficado no cache). Sem resposta, a marca fica.
        /// </summary>
        async Task RecheckCertificateAsync(BrowserTab tab, string url)
        {
            var core = tab.View?.CoreWebView2;
            if (core == null) return;
            var got = new TaskCompletionSource<string>();
            CoreWebView2DevToolsProtocolEventReceiver r = null;
            EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> on = (s, e) => got.TrySetResult(e.ParameterObjectAsJson);
            try
            {
                r = core.GetDevToolsProtocolEventReceiver("Security.visibleSecurityStateChanged");
                r.DevToolsProtocolEventReceived += on;
                await core.CallDevToolsProtocolMethodAsync("Security.enable", "{}");
                await Task.WhenAny(got.Task, Task.Delay(2000));
                if (!got.Task.IsCompleted || core.Source != url) return;
                var state = (Json.S.DeserializeObject(got.Task.Result) as Dictionary<string, object>)?["visibleSecurityState"] as Dictionary<string, object>;
                if (state == null || state["securityState"] as string != "secure") return;
                Security.ClearBadCertificate(url);
                if (tab == _active) UpdateSiteChip();
            }
            catch (Exception ex) { Log.Write("Conferir o certificado: " + ex.Message); }
            finally
            {
                if (r != null) r.DevToolsProtocolEventReceived -= on;
                try { await core.CallDevToolsProtocolMethodAsync("Security.disable", "{}"); } catch { }
            }
        }

        /// <summary>O site da tela; numa aba que ainda não mostrou nada, o que está vindo. (Menus e botões do site.)</summary>
        static string SiteOf(BrowserTab t) { var h = ShownHost(t); return h.Length > 0 ? h : t?.PageHost ?? ""; }

        bool ShownProtected(BrowserTab t) => _cfg.IsProtected(ShownHost(t));

        /// <summary>O site da tela é protegido ou está com o bloqueio desligado por você?</summary>
        bool ShownFree(BrowserTab t) { var h = ShownHost(t); return _cfg.IsProtected(h) || _cfg.IsBlockingDisabled(h); }

        /// <summary>A navegação não deu em página nova (desistência, download, resposta vazia): a aba volta a ser a do site que ficou na tela.</summary>
        void BackToShownSite(BrowserTab tab)
        {
            var host = ShownHost(tab);
            if (host == tab.PageHost) return; // (página de erro do motor: já é o endereço pedido)
            tab.PageHost = host;
            ApplySiteFlags(tab);
            SyncResourceFilter(tab);
            OnSourceChanged(tab);
        }

        void OnNavigationCompleted(BrowserTab tab, bool success)
        {
            if (_active == null) // página rápida: terminou antes de a janela aparecer (CatchUp)
            {
                Startup.Mark("página carregada");
                _finishedEarly = true;
                if (success) _loadedEarly = tab;
            }
            else Startup.Finish("página carregada"); // só conta a primeira vez
            _firstLoaded.TrySetResult(true);
            tab.Loading = false;
            var src = tab.View?.CoreWebView2?.Source;
            if (success && src != null && Security.HasBadCertificate(src)) _ = RecheckCertificateAsync(tab, src);
            if (success && src != null && !_private) _history.Visit(src, tab.TitleFiltered ? "" : tab.Title, tab.TypedNavigation);
            if (success && _engineNeedsTest && tab == _active && tab.Account == null && Url.IsWeb(src) && !tab.BlockingOff) _ = TestEngineBlockAsync(tab);
            // (O script quase sempre já se apresentou a esta altura: aí nem há o que conferir depois.)
            if (success && !tab.HelloSinceNav && !_cfg.PrerenderOff && _cfg.Prefetch && Url.IsWeb(src) && !tab.Protected) _ = CheckPrerenderedAgentAsync(tab, src);
            tab.TypedNavigation = false;
            if (success && tab == _active && AltKey(tab) != null && Url.IsWeb(src) && !tab.BlockingOff) _ = AltEngineStepAsync(tab);
            if (success && tab == _active) CheckLookalike(tab, src); // endereço que imita marca conhecida (Lookalike.cs)
            _strip.InvalidateTab(tab); // só a aba que terminou de carregar
            ExtTabChanged(tab, ("status", "complete"));
            if (tab == _active) UpdateToolbar();
            ScheduleSave();
        }

        /// <summary>
        /// Página montada no clique (antes de aparecer): o Akauan não sabe se o motor do Edge põe o script dele
        /// nessas páginas. Se uma delas aparecer sem o script, a montagem no clique é desligada de vez (a página
        /// continua com o bloqueio de rede). No caso normal, custa nada: o script já se apresentou.
        /// </summary>
        async Task CheckPrerenderedAgentAsync(BrowserTab tab, string src)
        {
            try
            {
                await Task.Delay(2500);
                var core = tab.View?.CoreWebView2;
                if (tab.HelloSinceNav || core == null || _cfg.PrerenderOff || core.Source != src) return;
                var r = await core.ExecuteScriptAsync(
                    "(function(){var n=performance.getEntriesByType('navigation')[0];return (typeof window.__pluma)+'|'+(n&&n.activationStart>0?1:0)})()");
                if (r != "\"undefined|1\"") return;
                _cfg.PrerenderOff = true;
                _cfg.Save();
                Log.Write("Montagem no clique desligada: o motor não pôs o script do Akauan numa página montada de antemão (" + Seen(Url.Host(src)) + ")");
                await RefreshAgents();
            }
            catch (Exception ex) { Log.Write("Conferir página montada no clique: " + ex.Message); }
        }

        void OnSourceChanged(BrowserTab tab)
        {
            var src = tab.View?.CoreWebView2?.Source;
            if (src == null) return;
            if (tab.ReaderOf != null && !IsReaderUri(src)) tab.ReaderOf = null; // saiu da página de leitura
            tab.Url = tab.ReaderOf ?? src; // no modo leitura, a aba continua sendo a da notícia original
            if (tab == _active)
            {
                if (!_address.Box.Focused) _address.Box.Text = Url.Display(tab.Url);
                UpdateSiteChip();
                UpdateStar();
                UpdateShopIndicator(); // outra página: a etiqueta só volta se a nova também for de compra
                UpdateTranslateIndicator();
                OfferExtensionInstall(tab); // página de extensão na loja: "Instalar no Akauan"
            }
            ScheduleSave();
        }

        void OnTitleChanged(BrowserTab tab)
        {
            var t = tab.View?.CoreWebView2?.DocumentTitle ?? "";
            if (t == tab.Title) return; // aviso repetido: nada mudou
            tab.Title = t;
            tab.TitleFiltered = _titleFilter.Matches(t);
            ExtTabChanged(tab, ("title", t));
            // Sites de conversa e e-mail piscam o título com a aba escondida ("Fulano mandou mensagem" / "Facebook",
            // a cada segundo). Antes, cada troca ia para o histórico (e para o disco, a cada 5 s) e redesenhava a
            // faixa inteira. Agora o histórico só recebe o título que ficou parado uns segundos, e só a aba é redesenhada.
            if (!_private)
            {
                tab.HistUrl = tab.View?.CoreWebView2?.Source;
                tab.HistTitle = t;
                tab.HistTitleAt = DateTime.UtcNow;
                if (!_titleCommit.Enabled) _titleCommit.Start();
            }
            _strip.InvalidateTab(tab);
            if (tab == _active) UpdateWindowTitle();
        }

        /// <summary>Passa ao histórico os títulos que pararam de mudar (todos, com <paramref name="all"/>).</summary>
        void CommitTitles(bool all)
        {
            bool waiting = false;
            var now = DateTime.UtcNow;
            foreach (var t in _tabs)
            {
                if (t.HistTitle == null) continue;
                if (!all && (now - t.HistTitleAt).TotalSeconds < 3) { waiting = true; continue; }
                _history.SetTitle(t.HistUrl, t.HistTitle);
                t.HistTitle = t.HistUrl = null;
            }
            if (!waiting) _titleCommit.Stop();
        }

        async Task LoadFavicon(BrowserTab tab)
        {
            try
            {
                var core = tab.View?.CoreWebView2;
                if (core == null) return;
                if (tab.ReaderOf != null) return; // página de leitura: fica o ícone do site
                // Mesmo ícone de antes (navegação dentro do mesmo site): nada a buscar nem decodificar.
                var favUri = core.FaviconUri ?? "";
                if (favUri.Length > 0 && favUri == tab.FaviconUri && tab.Favicon != null) return;
                tab.FaviconUri = favUri;
                Image img = null, orig = null;
                if (!string.IsNullOrEmpty(core.FaviconUri))
                {
                    using (var s = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png))
                    {
                        if (s != null)
                        {
                            var ms = new MemoryStream();
                            await s.CopyToAsync(ms);
                            if (ms.Length > 0)
                            {
                                ms.Position = 0;
                                using (var tmp = Image.FromStream(ms)) orig = new Bitmap(tmp);
                                // Sites mandam ícones de 128 ou 256 px: reduz uma vez aqui, e a faixa de abas
                                // não precisa redimensionar a cada vez que é redesenhada.
                                img = Shrink(orig, Dpi.S(this, 16));
                            }
                        }
                    }
                }
                if (IsDisposed || !_tabs.Contains(tab)) { img?.Dispose(); if (!ReferenceEquals(orig, img)) orig?.Dispose(); return; } // fechada enquanto o ícone vinha
                var old = tab.Favicon;
                tab.Favicon = img;
                old?.Dispose();
                _strip.InvalidateTab(tab); // só a aba do ícone novo
                var host = Url.SiteKey(Url.Host(core.Source));
                if (img != null && host.Length > 0 && !_iconsSaved.Contains(host) && _favs.Hosts().Contains(host))
                {
                    _iconsSaved.Add(host);
                    if (!_private)
                    {
                        // Gravar (redimensionar, gerar o PNG, escrever no disco, às vezes esperar o antivírus) fica fora
                        // da thread da janela. Vai o original, ou uma cópia do ícone da aba (que pode ser trocado antes).
                        var src = orig != null && !ReferenceEquals(orig, img) ? orig : new Bitmap(img);
                        orig = null;
                        var url = core.Source;
                        _ = Task.Run(() =>
                        {
                            try { FaviconCache.Save(url, src); }
                            finally { src.Dispose(); }
                            try { BeginInvoke((Action)(() => { if (!IsDisposed) _favBar.Invalidate(); })); } catch { } // (janela fechando: nada a redesenhar)
                        });
                    }
                    else _favBar.Invalidate();
                }
                if (orig != null && !ReferenceEquals(orig, img)) orig.Dispose();
            }
            catch { }
        }

        /// <summary>Cópia no tamanho em que o ícone é desenhado (ou o próprio, se já for desse tamanho ou menor).</summary>
        static Image Shrink(Image src, int size)
        {
            if (src == null || (src.Width <= size && src.Height <= size)) return src;
            var b = new Bitmap(size, size);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, size, size));
            }
            return b;
        }

        async void OnNewWindow(BrowserTab opener, CoreWebView2NewWindowRequestedEventArgs e)
        {
            // Janela pedida sem clique seu: bloqueada (como no Edge), com aviso discreto na barra.
            if (_cfg.BlockPopups && !e.IsUserInitiated && !_cfg.IsPopupAllowed(ShownHost(opener)))
            {
                e.Handled = true; // o site recebe "null", como em qualquer navegador que bloqueia pop-ups
                var u = e.Uri;
                // Só endereços de site entram na lista: "abrir mesmo assim" num "data:" mostraria uma página
                // forjada pelo site com cara de outra (o Chrome também nunca abre esses).
                if (Url.IsWeb(u) && !opener.BlockedPopups.Contains(u))
                {
                    opener.BlockedPopups.Add(u);
                    if (opener.BlockedPopups.Count > 5) opener.BlockedPopups.RemoveAt(0);
                }
                if (opener == _active) UpdatePopupIndicator();
                return;
            }
            if (opener.Account == BrowserTab.PdfAccount) // link dentro do PDF: abre na conta principal
            {
                e.Handled = true;
                if (Url.IsWeb(e.Uri)) _ = NewTab(e.Uri, true, opener);
                return;
            }
            if (BlockPopupAd(opener, e)) return; // propaganda conhecida ou pop-under (Guard.cs)
            var deferral = e.GetDeferral();
            BrowserTab nt = null;
            string asked = null;
            bool background = (ModifierKeys & Keys.Control) != 0 || (MouseButtons & MouseButtons.Middle) != 0;
            try
            {
                e.Handled = true;
                nt = new BrowserTab { Url = e.Uri, Title = "", Account = opener.Account }; // link de uma aba de outra conta fica nela
                nt.PopupFrom = opener; nt.PopupFromAt = DateTime.Now;
                nt.PopupWasBlank = string.IsNullOrEmpty(e.Uri) || e.Uri == "about:blank";
                opener.PopupAt = DateTime.Now;
                int idx = _tabs.IndexOf(opener);
                _tabs.Insert(idx < 0 ? _tabs.Count : idx + 1, nt);
                _strip.Invalidate();
                await EnsureView(nt, false);
                if (nt.View?.CoreWebView2 != null)
                {
                    e.NewWindow = nt.View.CoreWebView2;
                    // Até o endereço pedido responder, a página à vista é a em branco, e o site que abriu a janela pode escrever
                    // nela. A barra não mostra o endereço pedido antes da hora: um golpe abriria "https://seubanco..." numa
                    // porta que não responde e desenharia ali a tela de login falsa. OnSourceChanged põe o endereço de verdade.
                    asked = nt.Url;
                    nt.Url = "about:blank";
                    nt.OpenedByPage = true; // o teclado vai para a janela, não para a barra
                }
            }
            catch (Exception ex) { Log.Write("Nova janela: " + ex.Message); }
            finally { deferral.Complete(); }
            // O endereço pode ter chegado enquanto a janela era entregue: aí o aviso de mudança já passou.
            if (asked != null && _tabs.Contains(nt)) OnSourceChanged(nt);
            if (nt != null && nt.View == null && _tabs.Contains(nt) && Url.IsWeb(nt.Url)) Navigate(nt, nt.Url);
            if (nt != null && !background) await Activate(nt);
        }

        // Janela anônima: velocidade de vídeo e elementos escondidos valem só enquanto ela estiver aberta.
        static readonly Dictionary<string, double> PrivateSpeeds = new Dictionary<string, double>(StringComparer.Ordinal);
        static readonly Dictionary<string, List<string>> PrivateHidden = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        /// <summary>
        /// A mensagem veio do agente do Akauan (traz o código dele), não de um script da página. Página que recebeu
        /// o "chrome.webview" de volta (AgentExposed) também consegue ler o código: aí nada dela vale.
        /// </summary>
        static bool FromAgent(BrowserTab tab, Dictionary<string, object> m) =>
            !tab.AgentExposed && !string.IsNullOrEmpty(tab.AgentNonce) && m.TryGetValue("nonce", out var n) && n as string == tab.AgentNonce;

        /// <summary>Seletor que só seleciona: sem "@import", sem fechar a regra, sem comentário.</summary>
        static bool SafeSelector(string sel) =>
            sel != null && sel.Length > 0 && sel.Length <= 1000 && sel.IndexOfAny(new[] { '{', '}', '@', ';', '<' }) < 0 && sel.IndexOf("/*", StringComparison.Ordinal) < 0;

        /// <summary>Manda à página as regras de esconder do site, os elementos que você escondeu e a velocidade de vídeo.</summary>
        void SendSiteRules(BrowserTab tab, string host, bool rescan)
        {
            var core = tab.View?.CoreWebView2;
            if (core == null || tab.AgentNonce == null || string.IsNullOrEmpty(host)) return;
            var key = Url.SiteKey(host);
            (_private ? PrivateHidden : _cfg.HiddenElements).TryGetValue(key, out var hidden);
            (_private ? PrivateSpeeds : _cfg.VideoSpeeds).TryGetValue(key, out var speed);
            if (hidden != null) hidden = hidden.Where(SafeSelector).ToList(); // (guardados por versões antigas)
            var reply = new Dictionary<string, object>
            {
                { "type", "site" },
                { "nonce", tab.AgentNonce },
                { "css", tab.BlockingOff ? "" : _filters.CosmeticCss(host) },
                { "hidden", hidden ?? new List<string>() },
                { "speed", speed },
                { "blocking", !tab.BlockingOff }, // sem bloqueio: a página nem precisa mandar classes e ids
                { "generic", !tab.BlockingOff && _filters.AllowsGeneric(host) }, // idem nos sites sem regras genéricas
                { "rescan", rescan },             // listas novas: a página reenvia suas classes e ids
            };
            try { core.PostWebMessageAsJson(Json.Of(reply)); } catch { }
        }

        /// <summary>As listas terminaram de carregar (ou foram atualizadas): as páginas abertas recebem as regras novas.</summary>
        void OnFiltersChanged()
        {
            _ = RefreshEngineBlockAsync();
            if (!_private) _ = Idle.Enqueue("sites maliciosos", MalwareGuard.Load, 3000); // relê só se as listas de malware mudaram
            // Regras +js mudaram: o script das páginas é refeito (vale a partir do próximo carregamento).
            if ((_filters.Current?.ScriptletData ?? "") != (_slData ?? "")) _ = RefreshAgents();
            foreach (var t in _tabs.ToList())
            {
                if (t.View?.CoreWebView2 == null || t.BlockingOff || t.AgentNonce == null) continue;
                string host;
                try { host = Url.Host(t.View.CoreWebView2.Source); } catch { continue; }
                if (host.Length > 0) SendSiteRules(t, host, true);
            }
        }

        void OnTokens(BrowserTab tab, string source, string msg)
        {
            var core = tab.View?.CoreWebView2;
            if (core == null || tab.BlockingOff) return;
            // "t nonce tok tok…": o agente manda até 2000 por lote. Corta ali (o resto, se houver, vira um pedaço só,
            // grande demais, e é descartado): uma mensagem enorme não vira dezenas de milhares de textos.
            var parts = msg.Split(new[] { ' ' }, 2003, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return;
            var nonce = parts[1];
            if (nonce.Length > 64 || tab.AgentExposed || nonce != tab.AgentNonce) return; // só o script do Akauan desta página
            var css = _filters.GenericCss(Url.Host(source), parts.Skip(2).Take(2000).Where(p => p.Length <= 200));
            if (css.Length == 0) return;
            // Resposta em texto simples ("g nonce css"), como a pergunta: sem montar JSON aqui nem ler JSON lá.
            try { core.PostWebMessageAsString("g " + nonce + " " + css); } catch { }
        }

        /// <summary>
        /// Texto simples mandado pela página (as classes e ids, "t nonce tok…"). WebMessageAsJson sempre funciona; o
        /// TryGetWebMessageAsString, numa mensagem que não é texto, lança uma exceção que atravessa o COM: antes, toda
        /// mensagem de objeto (apresentação, compra, cartão, clique, Pix, idioma) passava por ela. Agora o texto sai
        /// do próprio JSON ("..." sem barra invertida, o caso comum); só com escapes pergunta ao motor.
        /// null: não é texto.
        /// </summary>
        static string PlainMessage(CoreWebView2WebMessageReceivedEventArgs e, string json)
        {
            if (json == null || json.Length < 2 || json[0] != '"') return null;
            if (json.IndexOf('\\') < 0) return json.Substring(1, json.Length - 2);
            try { return e.TryGetWebMessageAsString(); } catch { return null; }
        }

        void OnMessage(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs e)
        {
            Dictionary<string, object> m;
            string json;
            try { json = e.WebMessageAsJson; } catch { return; }
            if (json == null) return;
            // A mensagem mais frequente (classes e ids da página) vem como texto simples: "t nonce tok tok…".
            // Ler JSON a cada lote gastava CPU à toa.
            if (json.Length > 0 && json[0] == '"')
            {
                if (json.Length > 256 * 1024 + 2) return; // página que manda demais: ignora
                var plain = PlainMessage(e, json);
                if (plain != null && plain.StartsWith("t ", StringComparison.Ordinal)) OnTokens(tab, e.Source, plain);
                return;
            }
            // Qualquer site pode mandar mensagens: as grandes (que só serviriam para travar o Akauan) são ignoradas.
            if (json.Length > 64 * 1024 || Json.TooDeep(json, 8)) return;
            try { m = Json.Small.DeserializeObject(json) as Dictionary<string, object>; } catch { return; }
            if (m == null || !m.TryGetValue("type", out var typeObj)) return;
            var host = Url.Host(e.Source);
            var key = Url.SiteKey(host);
            var core = tab.View?.CoreWebView2;
            var type = typeObj as string;
            // Quadros muito internos caem aqui, e um deles pode ser da página (em branco, sem o script do Akauan).
            if (!HasKey(m)) return;
            // Toda mensagem do script do Akauan traz o código que ele mostrou na apresentação. Ficam de fora só a própria
            // apresentação, o aviso de PDF (a página de PDF não se apresenta; o pior que um falso faria é mudar o botão)
            // e os cartões, que têm senha própria por quadro. Antes, só "speed" e "hide" conferiam o código.
            if (type != "hello" && type != "pdf" && type != "card" && !FromAgent(tab, m)) return;
            switch (type)
            {
                case "hello":
                {
                    if (core == null) return;
                    var nn = m.TryGetValue("nonce", out var n) ? n as string ?? "" : "";
                    if (nn.Length == 0 || nn.Length > 64) return;
                    // Uma apresentação por página: outra com código diferente seria a própria página fingindo ser o agente.
                    if (tab.HelloSinceNav && nn != tab.AgentNonce) return;
                    tab.AgentNonce = nn;
                    tab.HelloSinceNav = true;
                    if (m.TryGetValue("exposed", out var ex) && ex is bool exb && exb && !tab.AgentExposed)
                    {
                        tab.AgentExposed = true;
                        Log.Write("Script do Akauan exposto à página (sem resposta em 8 s): avisos desta página ignorados (" + Seen(host) + ")");
                    }
                    SendSiteRules(tab, host, false);
                    break;
                }
                case "diag":
                {
                    var w = tab.DiagWait;
                    int id = -1;
                    try { if (m.TryGetValue("id", out var io) && io != null) id = Convert.ToInt32(io, CultureInfo.InvariantCulture); } catch { }
                    if (w != null && id == tab.DiagId) w.TrySetResult(m.TryGetValue("text", out var tv) ? tv as string ?? "" : "");
                    break;
                }
                case "pay":
                    OnPayMessage(tab, m); // Pix ou boleto na página (PayCheck.cs)
                    break;
                case "click":
                case "clip":
                case "dialogs":
                    OnGuardMessage(tab, (string)typeObj, m); // proteções (Guard.cs)
                    break;
                case "speed":
                {
                    if (key.Length == 0 || !FromAgent(tab, m) || !m.TryGetValue("rate", out var r)) return;
                    double rate;
                    try { rate = Convert.ToDouble(r, CultureInfo.InvariantCulture); } catch { return; }
                    var speeds = _private ? PrivateSpeeds : _cfg.VideoSpeeds; // anônima: só na memória
                    if (Math.Abs(rate - 1) < 0.01) speeds.Remove(key);
                    else speeds[key] = Math.Max(0.1, Math.Min(16, rate));
                    if (!_private) ScheduleConfigSave();
                    break;
                }
                case "hide":
                {
                    if (key.Length == 0 || !FromAgent(tab, m) || !(m.TryGetValue("selector", out var so) && so is string sel)) return;
                    sel = sel.Trim();
                    if (!SafeSelector(sel)) return;
                    var all = _private ? PrivateHidden : _cfg.HiddenElements; // anônima: só na memória
                    if (!all.TryGetValue(key, out var list)) all[key] = list = new List<string>();
                    if (!list.Contains(sel) && list.Count < 300) list.Add(sel);
                    if (!_private) ScheduleConfigSave();
                    break;
                }
                case "tokens":
                {
                    // A página informou classes e ids novos: devolve as regras genéricas que se aplicam.
                    if (core == null || tab.BlockingOff || !m.TryGetValue("list", out var lo) || !(lo is System.Collections.IEnumerable items)) return;
                    var css = _filters.GenericCss(host, items.OfType<string>());
                    if (css.Length == 0) return;
                    var reply = new Dictionary<string, object>
                    {
                        { "type", "generic" },
                        { "nonce", m.TryGetValue("nonce", out var n2) ? n2 as string : "" },
                        { "css", css },
                    };
                    try { core.PostWebMessageAsJson(Json.Of(reply)); } catch { }
                    break;
                }
                case "card":
                    OnCardMessage(tab, null, e.Source, m);
                    break;
                case "heavy":
                    if (!OnScreen(tab)) _ = Suspend(tab);
                    break;
                case "pdf":
                    // A aba mostra um PDF: o botão PDF vira "Editar este PDF".
                    tab.IsPdf = true;
                    if (tab == _active) { UpdateToolbar(); ShowPdfEditHint(tab); }
                    break;
                case "lang":
                {
                    if (!(m.TryGetValue("lang", out var lv) && lv is string ls)) return;
                    OnPageLang(tab, ls.Length > 20 ? ls.Substring(0, 20) : ls);
                    break;
                }
                case "shop":
                {
                    if ((!_cfg.ShopHints && !_cfg.StoreAgeAlert) || key.Length == 0) return;
                    string S(string k) => m.TryGetValue(k, out var v) && v is string x ? x.Trim() : "";
                    var url = S("url");
                    if (!string.Equals(Url.Host(url), host, StringComparison.OrdinalIgnoreCase)) return;
                    tab.ShopUrl = url;
                    tab.ShopStore = S("store");
                    if (tab.ShopStore.Length == 0 || tab.ShopStore.Length > 60) tab.ShopStore = host;
                    tab.ShopProduct = S("product");
                    if (tab.ShopProduct.Length == 0) return;
                    if (tab.ShopProduct.Length > 150) tab.ShopProduct = tab.ShopProduct.Substring(0, 150);
                    var g = S("gtin");
                    tab.ShopGtin = g.Length >= 8 && g.Length <= 14 && g.All(char.IsDigit) ? g : "";
                    if (!_private) _ = CheckStoreAgeAsync(tab, url); // loja recém-criada? (StoreAge.cs). Na anônima não: a consulta fica guardada
                    if (!_cfg.ShopHints) return; // comparador desligado: só o alerta de loja nova
                    var pkey = PriceBook.KeyOf(url, tab.ShopGtin);
                    if (pkey != tab.ShopKey) tab.PriceNote = null; // outro produto
                    tab.ShopKey = pkey;
                    decimal price = 0;
                    try { if (m.TryGetValue("price", out var pv) && pv != null) price = Convert.ToDecimal(pv, System.Globalization.CultureInfo.InvariantCulture); } catch { }
                    if (_cfg.PriceMemory && !_private && price > 0 && pkey.Length > 0) // anônima: nenhum preço anotado
                    {
                        // Memória de preços: anota em segundo plano (a primeira vez lê o arquivo) e só então decide o aviso:
                        // "já vi mais barato" ou "baixou" no lugar do convite genérico para comparar.
                        var cur = S("currency");
                        if (cur.Length == 0) cur = host.EndsWith(".br", StringComparison.OrdinalIgnoreCase) ? "BRL" : "???";
                        string product = tab.ShopProduct;
                        _ = Task.Run(() => PriceBook.Record(pkey, product, url, price, cur, DateTime.Today)).ContinueWith(t =>
                        {
                            if (t.IsFaulted || IsDisposed) return;
                            try
                            {
                                BeginInvoke((Action)(() =>
                                {
                                    if (tab.ShopKey != pkey) return; // já mudou de produto
                                    if (t.Result != null) tab.PriceNote = t.Result;
                                    if (tab != _active) return;
                                    UpdateShopIndicator();
                                    if (tab.PriceNote != null) ShowPriceNotice(tab); else ShowShopNotice(tab);
                                }));
                            }
                            catch { }
                        });
                        if (tab == _active) UpdateShopIndicator();
                        break;
                    }
                    if (tab == _active) { UpdateShopIndicator(); ShowShopNotice(tab); }
                    break;
                }
            }
        }

        // ================================================================== Compras: comparar preço

        /// <summary>Lojas onde o aviso já apareceu desde que o Akauan abriu.</summary>
        readonly HashSet<string> _shopShown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A página atual da aba é a que informou os dados de compra?</summary>
        // Compara só site e caminho: links de afiliado chegam com parâmetros (tag=, ref=...) que a loja reescreve
        // depois de abrir, e o endereço que a aba guarda pode estar um passo atrás do que a página informou.
        static bool ShopCurrent(BrowserTab t) =>
            t != null && !string.IsNullOrEmpty(t.ShopUrl) && string.Equals(PagePath(t.ShopUrl), PagePath(t.Url), StringComparison.OrdinalIgnoreCase);

        static string PagePath(string u)
        {
            try { var x = new Uri(u ?? ""); return x.Host + x.AbsolutePath.TrimEnd('/'); }
            catch { return u ?? ""; }
        }

        /// <summary>
        /// Aviso discreto na página de um produto: "Comparar preço". Aparece uma vez por loja enquanto o Akauan
        /// está aberto; depois, a etiqueta da barra de endereço e o botão direito continuam oferecendo.
        /// </summary>
        void ShowShopNotice(BrowserTab t)
        {
            if (!_cfg.ShopHints || !_cfg.ShopNotice || t != _active || !ShopCurrent(t) || t.Protected || t.ShopProduct.Length == 0) return;
            var host = Url.Host(t.ShopUrl);
            var key = Url.Registrable(host); // a loja inteira (www, m., outras partes do mesmo site)
            if (key.Length == 0 || ShopMuted(host) || !_shopShown.Add(key)) return;
            ShowNotice(L.T("Quer comparar o preço deste produto em outras lojas?"), 20,
                (L.T("Comparar preço"), () => ComparePrice(t)),
                (L.T("Não mostrar nesta loja"), () => MuteShop(t)),
                (L.T("Não mostrar mais este aviso"), () =>
                {
                    _cfg.ShopNotice = false; // a etiqueta da barra de endereço continua
                    ScheduleConfigSave();
                    ShowNotice(L.T("Pronto. A comparação continua na etiqueta da barra de endereço e no botão direito."), 6);
                }));
        }

        bool ShopMuted(string host) => Url.MatchesAny(host, _cfg.ShopMutedSites);

        /// <summary>Produtos cujo aviso de preço já apareceu desde que o Akauan abriu.</summary>
        readonly HashSet<string> _priceShown = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Memória de preços: "você viu este produto por R$ X em tal dia (hoje: R$ Y)" ou "baixou". Aparece uma vez por
        /// produto enquanto o Akauan está aberto, só quando o preço mudou; junto vai o comparador de preços de sempre.
        /// </summary>
        void ShowPriceNotice(BrowserTab t)
        {
            var note = t?.PriceNote;
            if (note == null || !_cfg.ShopHints || t != _active || !ShopCurrent(t) || t.Protected) return;
            var host = Url.Host(t.ShopUrl);
            if (ShopMuted(host) || !_priceShown.Add(t.ShopKey)) return;
            _shopShown.Add(Url.Registrable(host)); // o convite genérico não vem depois deste
            ShowNotice(note.Text, 30,
                (L.T("Comparar preço em outras lojas"), () => ComparePrice(t)),
                (L.T("Ver histórico"), () => ShowPriceMenu(t, _address.Shop.Visible ? _address.Shop : null)),
                (L.T("Não mostrar nesta loja"), () => MuteShop(t)));
        }

        /// <summary>Os preços que você já viu deste produto (do mais recente para o mais antigo) e o "Comparar".</summary>
        void ShowPriceMenu(BrowserTab t, Control anchor)
        {
            if (t == null) return;
            PastPrices(t, out var hist, out var cur);
            var m = ThemedMenu();
            m.Items.Add(new ToolStripMenuItem(L.T("Preços que você viu deste produto")) { Enabled = false });
            if (hist.Count == 0) m.Items.Add(new ToolStripMenuItem(L.T("Nenhum ainda")) { Enabled = false });
            decimal low = hist.Count > 0 ? hist.Min(h => h.Price) : 0;
            foreach (var h in hist.OrderByDescending(x => x.Day).Take(15))
                m.Items.Add(new ToolStripMenuItem(PriceBook.When(h.Day, DateTime.Today) + "  ·  " + PriceBook.Money(h.Price, cur) +
                    (hist.Count > 1 && h.Price == low ? L.T("  (o menor)") : "")) { ForeColor = _theme.Text });
            m.Items.Add(new ToolStripSeparator());
            var cmp = new ToolStripMenuItem(L.T("Comparar preço em outras lojas")) { ForeColor = _theme.Text, Font = Fonts.Get(m.Font.FontFamily.Name, m.Font.Size, FontStyle.Bold) };
            cmp.Click += (s, e) => ComparePrice(t);
            m.Items.Add(cmp);
            if (anchor != null)
                m.Show(anchor, new Point(anchor.Width, anchor.Height + Dpi.S(this, 4)), ToolStripDropDownDirection.BelowLeft);
            else
                m.Show(Cursor.Position);
        }

        void MuteShop(BrowserTab t)
        {
            var key = Url.Registrable(Url.Host(t?.ShopUrl ?? ""));
            if (key.Length > 0 && !_cfg.ShopMutedSites.Contains(key)) { _cfg.ShopMutedSites.Add(key); ScheduleConfigSave(); }
            UpdateShopIndicator();
            UpdateTranslateIndicator();
        }

        /// <summary>
        /// Etiqueta na barra de endereço, enquanto a página for de um produto: as opções
        /// ficam ali o tempo todo (o aviso de cima aparece só uma vez por loja e some).
        /// </summary>
        void UpdateShopIndicator()
        {
            if (_address == null) return;
            var t = _active;
            bool show = _cfg.ShopHints && ShopCurrent(t) && !t.Protected && !ShopMuted(Url.Host(t.ShopUrl)) &&
                        t.ShopProduct.Length > 0;
            if (_address.Shop.Visible != show) { _address.Shop.Visible = show; _address.PerformLayout(); }
            if (!show) return;
            _address.Shop.GlyphColor = _theme.Accent;
            var past = PastPrices(t, out var all, out var cur);
            var todayOnly = all.FirstOrDefault(h => h.Day == DateTime.Today);
            if (past.Count == 0 && todayOnly != null)
                // Primeira visita: confirma que o preço foi lido e anotado (se não aparecer, a loja não foi entendida).
                _address.Shop.SetTip(L.T("Preço de hoje anotado: ") + PriceBook.Money(todayOnly.Price, cur) +
                                     L.T(". Nas próximas visitas, o Akauan compara com ele.\nClique: comparar preço em outras lojas"));
            else if (past.Count == 0)
                _address.Shop.SetTip(L.T("Comparar preço deste produto (botão direito: não mostrar nesta loja)"));
            else
            {
                var low = past.OrderBy(h => h.Price).ThenByDescending(h => h.Day).First();
                var today = all.FirstOrDefault(h => h.Day == DateTime.Today);
                _address.Shop.SetTip(L.T("Menor preço que você viu: ") + PriceBook.Money(low.Price, cur) + L.T(" em ") + PriceBook.When(low.Day, DateTime.Today) +
                                     (today != null ? L.T(" · hoje: ") + PriceBook.Money(today.Price, cur) : "") +
                                     L.T("\nClique: preços que você viu e comparar em outras lojas"));
            }
        }

        /// <summary>Preços deste produto vistos em dias anteriores (vazio: primeira vez, ou memória desligada).</summary>
        List<PriceSeen> PastPrices(BrowserTab t, out List<PriceSeen> all, out string currency)
        {
            all = new List<PriceSeen>();
            currency = "BRL";
            if (t == null || !_cfg.PriceMemory || t.ShopKey.Length == 0) return new List<PriceSeen>();
            all = PriceBook.HistoryOf(t.ShopKey, out currency);
            return all.Where(h => h.Day < DateTime.Today).ToList();
        }

        void OnShopTagClick()
        {
            var t = _active;
            if (!ShopCurrent(t)) return;
            if (PastPrices(t, out _, out _).Count == 0) { ComparePrice(t); return; } // nada a mostrar ainda
            ShowPriceMenu(t, _address.Shop);
        }

        /// <summary>Botão direito na etiqueta: só silenciar a loja.</summary>
        void ShowShopMenu()
        {
            var t = _active;
            if (!ShopCurrent(t)) return;
            var m = ThemedMenu();
            var mute = new ToolStripMenuItem(L.T("Não mostrar nesta loja")) { ForeColor = _theme.Text };
            mute.Click += (s, e) => MuteShop(t);
            m.Items.Add(mute);
            m.Show(_address.Shop, new Point(_address.Shop.Width, _address.Shop.Height + Dpi.S(this, 4)), ToolStripDropDownDirection.BelowLeft);
        }

        void ComparePrice(BrowserTab t)
        {
            if (!ShopCurrent(t) || string.IsNullOrEmpty(t.ShopProduct)) return;
            _ = NewTab(_cfg.ShoppingUrl(t.ShopProduct, t.ShopGtin), true, t);
        }

        /// <summary>
        /// Notificações (ideia do Safari): pedido feito sozinho pela página, ao abrir ou rolar, é negado em
        /// silêncio; pedido que vem de um clique seu ("Ativar notificações") mostra a pergunta de sempre.
        /// A negação automática não fica gravada: se um dia você clicar para ativar, a pergunta aparece.
        /// </summary>
        void OnPermission(BrowserTab tab, CoreWebView2PermissionRequestedEventArgs e)
        {
            try
            {
                if (e.PermissionKind != CoreWebView2PermissionKind.Notifications) return;
                // Janela anônima: notificação nunca (some com a janela, e é a porta do spam de "vírus detectado").
                if (e.IsUserInitiated && !_private) return;
                if (_cfg.IsProtected(Url.Host(e.Uri)) && !_private) return; // site protegido: o Akauan não interfere
                try { e.SavesInProfile = false; } catch { } // motor antigo sem essa opção
                e.State = CoreWebView2PermissionState.Deny;
                tab.NotificationsDenied++;
            }
            catch (Exception ex) { Log.Write("Pedido de permissão: " + ex.Message); }
        }

        static byte[] _searchIcon;

        /// <summary>Lupa para o "Pesquisar na web" do clique direito (cinza: aparece no menu claro e no escuro).</summary>
        System.IO.Stream SearchIcon()
        {
            if (_searchIcon == null)
            {
                try
                {
                    int px = Dpi.S(this, 16);
                    using (var bmp = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        using (var g = Graphics.FromImage(bmp))
                        using (var pen = new Pen(Color.FromArgb(120, 120, 124), Math.Max(1.4f, px / 10f)))
                        {
                            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                            pen.StartCap = pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                            float r = px * 0.30f, cx = px * 0.42f, cy = px * 0.42f;
                            g.DrawEllipse(pen, cx - r, cy - r, 2 * r, 2 * r);
                            g.DrawLine(pen, cx + r * 0.72f, cy + r * 0.72f, px * 0.88f, px * 0.88f);
                        }
                        using (var ms = new System.IO.MemoryStream()) { bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png); _searchIcon = ms.ToArray(); }
                    }
                }
                catch { return null; }
            }
            return new System.IO.MemoryStream(_searchIcon);
        }

        void OnContextMenu(BrowserTab tab, CoreWebView2ContextMenuRequestedEventArgs e)
        {
            try
            {
                var target = e.ContextMenuTarget;
                // "Copiar link" copia a versão sem rastreio (e o destino real dos links de redirecionamento).
                if (target.HasLinkUri && _cfg.CleanLinks && !tab.Protected)
                {
                    var clean = LinkCleaner.Clean(target.LinkUri);
                    if (clean != null && !_cfg.IsProtected(Url.Host(clean)))
                    {
                        for (int i = 0; i < e.MenuItems.Count; i++)
                        {
                            var it = e.MenuItems[i];
                            if (it.Name != "copyLinkLocation") continue;
                            var copy = _env.CreateContextMenuItem(it.Label, null, CoreWebView2ContextMenuItemKind.Command);
                            copy.CustomItemSelected += (s, a) => BeginInvoke((Action)(() => { try { Clipboard.SetText(clean); } catch { } }));
                            e.MenuItems.RemoveAt(i);
                            e.MenuItems.Insert(i, copy);
                            break;
                        }
                    }
                }
                if (target.HasLinkUri) { AddSplitLinkItem(tab, e, target.LinkUri); AddPrivateLinkItem(e, target.LinkUri); }
                // Texto selecionado: "Pesquisar na web por ..." (como no Edge), numa aba nova ao lado desta.
                if (target.HasSelection && _env != null)
                {
                    var sel = System.Text.RegularExpressions.Regex.Replace(target.SelectionText ?? "", @"\s+", " ").Trim();
                    if (sel.Length > 0)
                    {
                        if (sel.Length > 400) sel = sel.Substring(0, 400);
                        var shown = sel.Length > 32 ? sel.Substring(0, 32).TrimEnd() + "…" : sel;
                        var find = _env.CreateContextMenuItem(L.T("Pesquisar na web por \"") + shown.Replace("&", "&&") + "\"", SearchIcon(),
                            CoreWebView2ContextMenuItemKind.Command);
                        var query = sel;
                        find.CustomItemSelected += (s, a) => BeginInvoke((Action)(() => _ = NewTab(_cfg.SearchUrl(query), true, tab)));
                        int at = 0;
                        for (int i = 0; i < e.MenuItems.Count; i++)
                            if (e.MenuItems[i].Name == "copy") { at = i + 1; break; }
                        e.MenuItems.Insert(Math.Min(at, e.MenuItems.Count), find);
                    }
                }
                AddExtensionMenu(tab, e);
                if (target.IsEditable || _env == null) return;
                // Salvar a página em PDF: em qualquer página, inclusive nos sites protegidos (extrato do banco, por exemplo).
                var pdf = _env.CreateContextMenuItem(L.T("Salvar página em PDF…"), null, CoreWebView2ContextMenuItemKind.Command);
                pdf.CustomItemSelected += (s, a) => BeginInvoke((Action)(() => _ = SavePdf(tab)));
                e.MenuItems.Add(_env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
                e.MenuItems.Add(pdf);
                // Tradução pelo Google Tradutor.
                if (!tab.Protected && Url.IsWeb(tab.Url ?? ""))
                {
                    var trItem = _env.CreateContextMenuItem(IsTranslatedUrl(tab.Url) ? L.T("Mostrar o original") : L.T("Traduzir página (Google Tradutor)"),
                        null, CoreWebView2ContextMenuItemKind.Command);
                    trItem.CustomItemSelected += (s, a) => BeginInvoke((Action)(() => ToggleTranslate(tab)));
                    e.MenuItems.Add(trItem);
                }
                // Compras: disponível mesmo depois que o aviso já apareceu (ou foi silenciado nesta loja).
                if (_cfg.ShopHints && ShopCurrent(tab) && !tab.Protected)
                {
                    if (tab.ShopProduct.Length > 0)
                    {
                        var cmp = _env.CreateContextMenuItem(L.T("Comparar preço deste produto"), null, CoreWebView2ContextMenuItemKind.Command);
                        cmp.CustomItemSelected += (s, a) => BeginInvoke((Action)(() => ComparePrice(tab)));
                        e.MenuItems.Add(cmp);
                    }
                }
                if (!target.IsRequestedForMainFrame || tab.Protected) return;
                var sep = _env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator);
                var hide = _env.CreateContextMenuItem(L.T("Esconder este elemento"), null, CoreWebView2ContextMenuItemKind.Command);
                hide.CustomItemSelected += (s, a) => RunAgentOn(tab, "hideLastContext");
                e.MenuItems.Add(sep);
                e.MenuItems.Add(hide);
            }
            catch (Exception ex) { Log.Write("Menu de contexto: " + ex.Message); }
        }

        // ================================================================== PDF

        bool _pdfBusy;

        /// <summary>
        /// Salva a página em PDF. Pergunta onde salvar (janela "Salvar como"), a não ser que você tenha escolhido
        /// "Não perguntar de novo": aí vai direto para a última pasta usada, com o título da página como nome.
        /// </summary>
        async Task SavePdf(BrowserTab tab)
        {
            var core = tab?.View?.CoreWebView2;
            if (core == null || _pdfBusy || _env == null) return;
            string src = "";
            try { src = core.Source; } catch { }
            var name = PdfSaver.FileName(tab.Title, tab.ReaderOf ?? src);
            string folder = (_cfg.PdfFolder ?? "").Trim();
            string path;
            bool asked = _cfg.PdfAsk || folder.Length == 0 || !Directory.Exists(folder);
            if (asked)
            {
                using (var d = new SaveFileDialog
                {
                    Title = L.T("Salvar página em PDF"),
                    Filter = "Documento PDF (*.pdf)|*.pdf",
                    DefaultExt = "pdf",
                    AddExtension = true,
                    OverwritePrompt = true,
                    FileName = name,
                    InitialDirectory = folder.Length > 0 && Directory.Exists(folder) ? folder : PdfSaver.Downloads(),
                })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    path = d.FileName;
                }
            }
            else path = PdfSaver.Unique(folder, name);

            _pdfBusy = true;
            UpdateToolbar();
            ShowNotice(L.T("Gerando o PDF…"), 0);
            bool ok = false;
            try
            {
                var ps = _env.CreatePrintSettings();
                ps.ShouldPrintBackgrounds = true;       // cores e fundos do site, como aparecem na tela
                ps.ShouldPrintHeaderAndFooter = false;  // sem data, endereço e número de página nas margens
                ok = await core.PrintToPdfAsync(path, ps);
            }
            catch (Exception ex) { Log.Write("Salvar em PDF: " + ex.Message); }
            finally { _pdfBusy = false; UpdateToolbar(); }

            if (!ok || !File.Exists(path))
            {
                ShowNotice(L.T("Não foi possível salvar o PDF desta página."), 8);
                return;
            }
            var dir = Path.GetDirectoryName(path) ?? "";
            if (_cfg.PdfFolder != dir) { _cfg.PdfFolder = dir; _cfg.Save(); }
            var file = Path.GetFileName(path);
            // O PDF abre na hora, numa aba nova ao lado (o leitor de PDF do próprio motor).
            try { _ = NewTab(new Uri(path).AbsoluteUri, true, tab); }
            catch (Exception ex) { Log.Write("Abrir o PDF numa aba: " + ex.Message); }
            if (asked)
                ShowNotice(L.T("PDF salvo: ") + file, 15,
                    (L.T("Abrir pasta"), () => PdfSaver.ShowInFolder(path)),
                    (L.T("Não perguntar de novo"), () =>
                    {
                        _cfg.PdfAsk = false;
                        _cfg.PdfFolder = dir;
                        _cfg.Save();
                        ShowNotice(L.T("Pronto: os próximos PDFs vão direto para ") + dir + ".", 10, (L.T("Escolher a pasta de novo"), PdfAskAgain));
                    }));
            else
                ShowNotice(L.T("PDF salvo em ") + dir + ": " + file, 15,
                    (L.T("Abrir pasta"), () => PdfSaver.ShowInFolder(path)),
                    (L.T("Escolher a pasta de novo"), PdfAskAgain));
        }

        void PdfAskAgain()
        {
            _cfg.PdfAsk = true;
            _cfg.Save();
            ShowNotice(L.T("Pronto: o próximo PDF pergunta onde salvar."), 6);
        }

        void ShowNotice(string text, int seconds, params (string label, Action action)[] links)
        {
            if (_notice == null)
            {
                _notice = new NoticeBar();
                Controls.Add(_notice);
                // Logo abaixo da barra de favoritos, acima da página (a página encolhe, não fica coberta).
                Controls.SetChildIndex(_notice, Controls.GetChildIndex(_favBar));
                _notice.ApplyTheme(_theme);
            }
            if (_fullscreen) return;
            _notice.Show(text, seconds, links);
        }

        void OnProcessFailed(BrowserTab tab, CoreWebView2ProcessFailedEventArgs e)
        {
            Log.Write("Processo falhou: " + e.ProcessFailedKind + " (" + e.Reason + ")");
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited ||
                e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
            {
                try { tab.View?.CoreWebView2?.Reload(); } catch { }
            }
        }

        void RunAgent(string method, bool focus) { if (_active != null) RunAgentOn(_active, method, focus); }

        /// <summary>
        /// Pede uma ação ao script do Akauan na página (esconder elemento, mostrar o que foi escondido). Vai por mensagem,
        /// com o código que o script mostrou na apresentação: a página não alcança as funções dele (até a 1.5.66 elas
        /// ficavam em window.__pluma, e qualquer site podia chamá-las).
        /// </summary>
        void RunAgentOn(BrowserTab tab, string method, bool focus = false)
        {
            var core = tab.View?.CoreWebView2;
            if (core == null || tab.Protected || string.IsNullOrEmpty(tab.AgentNonce) || tab.AgentExposed) return;
            var msg = new Dictionary<string, object> { { "type", "cmd" }, { "nonce", tab.AgentNonce }, { "cmd", method } };
            try { core.PostWebMessageAsJson(Json.Of(msg)); } catch { }
            if (focus) tab.View.Focus();
        }

        /// <summary>Diagnóstico do script da página (pedido e resposta por mensagem). Null: não respondeu.</summary>
        async Task<string> AskAgentDiag(BrowserTab tab)
        {
            var core = tab.View?.CoreWebView2;
            if (core == null || string.IsNullOrEmpty(tab.AgentNonce) || !tab.HelloSinceNav) return null;
            var w = new TaskCompletionSource<string>();
            tab.DiagWait = w;
            int id = ++tab.DiagId;
            var msg = new Dictionary<string, object> { { "type", "cmd" }, { "nonce", tab.AgentNonce }, { "cmd", "diag" }, { "id", id } };
            try { core.PostWebMessageAsJson(Json.Of(msg)); } catch { return null; }
            var done = await Task.WhenAny(w.Task, Task.Delay(3000));
            if (tab.DiagWait == w) tab.DiagWait = null;
            return done == w.Task ? w.Task.Result : null;
        }

        // ================================================================== Economia de CPU e memória

        void Housekeeping()
        {
            // Esperando escondido desde o login, ou fora da tela esperando as janelas anônimas: sem abas trabalhando,
            // nada a fazer (o processo nem acorda para isso). As tarefas voltam quando a janela aparecer.
            if ((_startHidden || _parked || _quickParked) && !_tabs.Any(t => t.View != null)) return;
            bool battery = OnBattery();
            if (battery != _onBattery) { _onBattery = battery; _ = RefreshAgents(); }
            // Aba que saiu de congelada por outro caminho e ficou com o script anterior: segue a fila.
            if (!_agentTrickle.Enabled && _tabs.Any(t => t.AgentStale && t.View?.CoreWebView2 != null && !IsSuspended(t))) _agentTrickle.Start();

            // Aba escondida há mais de 1 minuto: o motor é avisado para soltar o que dá (imagens já decodificadas,
            // caches) antes mesmo de ela ser congelada. Som, downloads e conversas continuam normais.
            var nowMem = DateTime.Now;
            foreach (var t in _tabs)
            {
                if (t.MemLow || OnScreen(t) || (nowMem - t.LastActive).TotalSeconds < 60) continue;
                try
                {
                    var c = t.View?.CoreWebView2;
                    if (c == null || c.IsSuspended) continue;
                    c.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                    t.MemLow = true;
                }
                catch { t.MemLow = true; } // motor antigo, sem a opção: não tenta de novo
            }

            // Congela abas paradas: CPU e GPU vão a zero, a volta é instantânea.
            int minutes = battery ? _cfg.SuspendMinutesBattery : _cfg.SuspendMinutesPlugged;
            var now = DateTime.Now;
            foreach (var t in _tabs.ToList())
            {
                if (OnScreen(t) || t.View == null || t.Creating) continue;
                if ((now - t.LastActive).TotalMinutes >= minutes) _ = Suspend(t);
            }

            // Descarte só em emergência: o Windows está ficando sem memória.
            if (Native.MemoryLoad() >= 90)
            {
                var victim = _tabs.Where(t => !OnScreen(t) && t.View != null && !t.Creating && !PlayingAudio(t))
                                  .OrderBy(t => t.LastActive).FirstOrDefault();
                if (victim != null) Discard(victim);
            }

            // Otimizador automático: a cada 30 s, abas escondidas que seguem gastando processador congelam já.
            if (_housekeepingTicks % 2 == 1) _ = OptimizeAsync();
            if (_private) { _housekeepingTicks++; return; } // o resto (listas, senhas, extensões, preços) é da janela principal
            if (_housekeepingTicks % 4 == 2) _ = Task.Run(() => PriceBook.Flush()); // memória de preços: só grava se mudou

            // Listas de bloqueio, senhas e extensões: na fila de folga (ScheduleBackgroundWork), não mais aqui.
            ++_housekeepingTicks;
        }

        bool _bgScheduled;

        /// <summary>
        /// Tarefas de fundo da janela principal, na fila de folga (Idle.cs). Cada uma espera você parar de mexer no
        /// computador (ou o Akauan ficar fora da vista) com o processador folgado, e roda em segundo plano, devagar.
        /// Antes tinham hora marcada (5 s, 2 min e 10 min depois de abrir) e podiam coincidir com o seu uso.
        /// (As listas de bloqueio agendam a própria conferência: FilterEngine.Start.)
        /// </summary>
        void ScheduleBackgroundWork()
        {
            if (_private || _bgScheduled) return;
            _bgScheduled = true;
            // Ícones das pastas de favoritos lidos de antemão (o menu de uma pasta abre sem ir ao disco).
            var urls = AllFavoriteUrls();
            Idle.Enqueue("ícones dos favoritos", () => FaviconCache.PreloadNow(urls), 5000, 3000);
            ScheduleExtensionCheck(2 * 60 * 1000);
            SchedulePasswordSync(10 * 60 * 1000);
            Idle.Enqueue("limpar o registro", () => { Log.ScrubDebugProbe(); Log.SweepTempCopies(); }, 30 * 1000, 10 * 1000);
        }

        /// <summary>Extensões: pergunta à loja por versões novas (cada uma, uma vez por semana), a cada 6 horas.</summary>
        void ScheduleExtensionCheck(int delayMs)
        {
            var prod = EngineProd(); // (o motor só responde nesta thread)
            Idle.Enqueue("extensões", () =>
            {
                try { if (Extensions.List.Count > 0) Extensions.CheckUpdatesAsync(prod).GetAwaiter().GetResult(); }
                finally { try { if (!IsDisposed) BeginInvoke((Action)(() => { OfferExtensionUpdate(); ScheduleExtensionCheck(6 * 3600 * 1000); })); } catch { } }
            }, delayMs, 60 * 1000);
        }

        /// <summary>Senhas: a cópia do Akauan acompanha o que o motor salvou (só relê se o arquivo dele mudou).</summary>
        static void SchedulePasswordSync(int delayMs)
        {
            Idle.Enqueue("senhas", () =>
            {
                try { Passwords.RefreshIfChanged(); }
                finally { SchedulePasswordSync(6 * 3600 * 1000); }
            }, delayMs, 30 * 1000);
        }

        /// <summary>Aba escondida, acordada e que pode ser congelada (as que tocam áudio ficam de fora).</summary>
        bool OptimizerCandidate(BrowserTab t)
        {
            if (OnScreen(t) || t.Creating) return false;
            try
            {
                var c = t.View?.CoreWebView2;
                return c != null && !c.IsSuspended && !c.IsDocumentPlayingAudio;
            }
            catch { return false; }
        }

        async Task OptimizeAsync()
        {
            if (!_cfg.AutoOptimize || _optimizing || _env == null || _optimizer.Broken) return;
            // Sem aba escondida acordada, não há o que medir: nem pergunta ao motor (custo zero).
            _optimizerRefused.RemoveWhere(t => OnScreen(t) || !_tabs.Contains(t));
            // (Aba que recusou ser congelada não conta: senão o Akauan mediria a cada 30 s, para sempre, à toa.)
            if (!_tabs.Any(t => OptimizerCandidate(t) && !_optimizerRefused.Contains(t))) { _optimizer.Reset(); return; }
            _optimizing = true;
            try
            {
                var groups = await _optimizer.SampleAsync(_env, _tabs.ToList());
                if (groups == null) return;
                var now = DateTime.Now;
                foreach (var g in groups)
                {
                    // O processo atende só abas escondidas (nunca a aba que você está vendo).
                    if (!g.Tabs.All(OptimizerCandidate) || g.Tabs.Any(_optimizerRefused.Contains)) continue;
                    if (!Optimizer.Heavy(g, now - g.Tabs.Max(t => t.LastActive))) continue;
                    foreach (var t in g.Tabs) await Suspend(t);
                    bool ok = g.Tabs.All(t => { try { return t.View?.CoreWebView2?.IsSuspended == true; } catch { return false; } });
                    var names = string.Join(" + ", g.Tabs.Select(t => "\"" + Short(t.DisplayTitle) + "\""));
                    var why = g.Percent.ToString("0") + L.T("% do processador, escondida há ") + Ago(now - g.Tabs.Max(t => t.LastActive));
                    if (ok) _optimizer.Note(L.T("congelou mais cedo ") + names + ": " + why);
                    else
                    {
                        // O motor recusou (acontece com alguns sites): não insiste até a aba ser vista de novo.
                        foreach (var t in g.Tabs) _optimizerRefused.Add(t);
                        _optimizer.Note(L.T("não conseguiu congelar ") + names + " (" + why + L.T("); o motor recusou"));
                    }
                }
            }
            catch (Exception ex) { Log.Write("Otimizador: " + ex.Message); }
            finally { _optimizing = false; }
        }

        static string Short(string s)
        {
            s = (s ?? "").Trim();
            return s.Length <= 40 ? s : s.Substring(0, 39) + "…";
        }

        static string Ago(TimeSpan t) =>
            t.TotalMinutes >= 1 ? ((int)t.TotalMinutes) + L.T(" min ") + t.Seconds + " s" : ((int)t.TotalSeconds) + " s";

        static bool PlayingAudio(BrowserTab t)
        {
            try { return t.View?.CoreWebView2?.IsDocumentPlayingAudio == true; } catch { return false; }
        }

        async Task Suspend(BrowserTab t)
        {
            try
            {
                var core = t.View?.CoreWebView2;
                if (core == null || OnScreen(t) || core.IsSuspended || core.IsDocumentPlayingAudio) return;
                if (t.View.Visible) t.View.Visible = false;
                await core.TrySuspendAsync();
                _strip.InvalidateTab(t);
            }
            catch (Exception ex) { Log.Write("Suspensão: " + ex.Message); }
        }

        void Discard(BrowserTab t)
        {
            var src = t.View?.CoreWebView2?.Source;
            if (!string.IsNullOrEmpty(src)) t.Url = src;
            DisposeView(t);
            _strip.Invalidate();
        }

        static bool OnBattery()
        {
            try { return SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline; }
            catch { return false; }
        }

        /// <summary>
        /// Configuração, listas ou tomada mudaram: as abas passam a usar o script novo (vale da próxima página em diante).
        /// A aba à vista recebe na hora; as outras, uma de cada vez, em seguida. Antes eram todas de uma vez, cada uma
        /// com o script inteiro (quase 1 MB com as regras +js das listas): com muitas abas, um pico de processador a cada
        /// vez que o notebook saía da tomada. Aba congelada recebe quando voltar: parada, ela não abre página nova.
        /// </summary>
        async Task RefreshAgents()
        {
            var script = BuildAgent();
            bool rest = false;
            foreach (var t in _tabs.ToList())
            {
                var core = t.View?.CoreWebView2;
                if (core == null) continue;
                if (OnScreen(t)) { t.AgentStale = false; await InstallAgent(t, core, script); }
                else { t.AgentStale = true; rest = true; }
            }
            if (rest && !_agentTrickle.Enabled) _agentTrickle.Start();
        }

        void TrickleAgents()
        {
            BrowserTab next = null;
            foreach (var t in _tabs)
                if (t.AgentStale && t.View?.CoreWebView2 != null && !IsSuspended(t)) { next = t; break; }
            if (next == null) { _agentTrickle.Stop(); return; }
            RefreshAgent(next);
        }

        /// <summary>Aba que ainda está com o script de antes: recebe o atual (ao aparecer, ou na vez dela).</summary>
        void RefreshAgent(BrowserTab t)
        {
            var core = t.View?.CoreWebView2;
            if (!t.AgentStale || core == null) return;
            t.AgentStale = false;
            _ = InstallAgent(t, core, BuildAgent());
        }

        static bool IsSuspended(BrowserTab t)
        {
            try { return t.View?.CoreWebView2?.IsSuspended == true; } catch { return false; }
        }

        // ================================================================== Barra de ferramentas

        void UpdateToolbar()
        {
            var t = _active;
            var core = t?.View?.CoreWebView2;
            _back.Enabled = core != null && core.CanGoBack;
            _forward.Enabled = core != null && core.CanGoForward;
            bool loading = t != null && t.Loading;
            _reload.Glyph = loading ? Glyph.Stop : Glyph.Refresh;
            _reload.SetTip(loading ? L.T("Parar") : L.T("Recarregar (F5)"));
            _reload.Invalidate();
            if (!_address.Box.Focused) _address.Box.Text = t == null ? "" : Url.Display(t.Url);
            _pdf.Inactive = !(!_pdfBusy && t?.View?.CoreWebView2 != null && !IsPdfEditorUrl(t.Url) &&
                              (Url.IsWeb(t.Url) || t.ReaderOf != null || (t.Url ?? "").StartsWith("file:", StringComparison.OrdinalIgnoreCase)));
            bool pdfDoc = t != null && t.IsPdf;
            // PDF aberto: o botão vira um lápis (editar); nas outras páginas, "PDF" (salvar a página em PDF).
            _pdf.Label = pdfDoc ? null : "PDF";
            _pdf.Glyph = Glyph.Edit;
            _pdf.GlyphColor = pdfDoc ? _theme.Accent : (Color?)null;
            _pdf.SetTip(pdfDoc ? L.T("Editar este PDF: marcar texto, escrever, desenhar") : L.T("Salvar a página em PDF"));
            _pdf.Invalidate();
            bool reading = t?.ReaderOf != null;
            _reader.Inactive = !(reading || (t != null && Url.IsWeb(t.Url) && !t.Protected));
            _reader.GlyphColor = reading ? _theme.Accent : (Color?)null;
            _reader.SetTip(reading ? L.T("Sair do modo leitura (F9)") : L.T("Modo leitura (F9)"));
            _reader.Invalidate();
            UpdateSplitButton();
            UpdateShield();
            UpdateStar();
            UpdateSiteChip();
            UpdatePopupIndicator();
            UpdateShopIndicator();
            UpdateTranslateIndicator();
            UpdateWindowTitle();
        }

        // ================================================================== Segurança

        /// <summary>
        /// Em site protegido ou com bloqueio desligado, os pedidos de rede deixam de passar pelo
        /// Akauan (cada um custava uma ida e volta entre processos sem necessidade).
        /// </summary>
        void SyncResourceFilter(BrowserTab t)
        {
            var core = t.View?.CoreWebView2;
            if (core == null) return;
            bool want = !t.BlockingOff && !EngineHandles(t);
            if (want) _ = _filters.EnsureDomainsAsync(); // nada a fazer se já estão na memória
            if (want == t.FilterOn) return;
            try
            {
                SetResourceFilters(core, want);
                t.FilterOn = want;
            }
            catch (Exception ex) { Log.Write("Filtro de pedidos: " + ex.Message); }
        }

        // Tipos de pedido que passam pelo bloqueador. Ficam de fora fontes, folhas de estilo, legendas e
        // manifestos: anúncio e rastreador não vêm por eles (sem o script do anúncio, o CSS dele não faz nada),
        // e cada pedido interceptado custa uma ida e volta entre o motor e o Akauan, esperando a vez na
        // linha principal da janela.
        static readonly CoreWebView2WebResourceContext[] FilteredContexts =
        {
            CoreWebView2WebResourceContext.Document, CoreWebView2WebResourceContext.Script,
            CoreWebView2WebResourceContext.Image, CoreWebView2WebResourceContext.Media,
            CoreWebView2WebResourceContext.XmlHttpRequest, CoreWebView2WebResourceContext.Fetch,
            CoreWebView2WebResourceContext.Websocket, CoreWebView2WebResourceContext.EventSource,
            CoreWebView2WebResourceContext.Ping, CoreWebView2WebResourceContext.SignedExchange,
            CoreWebView2WebResourceContext.CspViolationReport, CoreWebView2WebResourceContext.Other,
        };

        static void SetResourceFilters(CoreWebView2 core, bool on)
        {
            foreach (var c in FilteredContexts)
            {
                if (on) core.AddWebResourceRequestedFilter("*", c, CoreWebView2WebResourceRequestSourceKinds.All);
                else core.RemoveWebResourceRequestedFilter("*", c, CoreWebView2WebResourceRequestSourceKinds.All);
            }
        }

        // ================================================================== Bloqueio dentro do motor

        readonly EngineBlock _engine = new EngineBlock();
        bool _engineNeedsTest;
        int _engineTestTries;
        Task _engineRefresh = Task.CompletedTask;

        /// <summary>Gera as regras (se algo mudou) e as instala no motor. Depois, testa na próxima página.</summary>
        Task RefreshEngineBlockAsync()
        {
            // As regras do motor são uma só (a extensão do perfil principal), e quem as gera e instala é a janela
            // principal. A anônima só usa: o motor assume nela depois de passar no teste naquele perfil (Accounts.cs).
            if (_private) return _root.IsDisposed ? Task.CompletedTask : _root.RefreshEngineBlockAsync();
            if (!_cfg.EngineBlocking || !_filters.Ready.IsCompleted) return Task.CompletedTask;
            // Uma atualização por vez, na ordem em que foram pedidas.
            _engineRefresh = _engineRefresh.ContinueWith(_ => DoRefreshEngineBlockAsync(), TaskScheduler.FromCurrentSynchronizationContext()).Unwrap();
            return _engineRefresh;
        }

        async Task DoRefreshEngineBlockAsync()
        {
            await FirstPageOrSoonAsync();
            var core = _tabs.Where(t => t.Account == null).Select(t => t.View?.CoreWebView2).FirstOrDefault(c => c != null); // perfil principal
            if (core == null || _filters.Current == null) return;
            try
            {
                var set = _filters.Current;
                var cfgCopy = new Config
                {
                    ProtectedSites = _cfg.ProtectedSites.ToList(),
                    BlockingDisabledSites = _cfg.BlockingDisabledSites.ToList(),
                    EmbedsOnDemand = _cfg.EmbedsOnDemand,
                };
                // Nada do que as regras dependem mudou desde a última vez: usa as já escritas, sem remontar.
                var key = EngineBlock.QuickKey(set.Signature, FilterEngine.StarterDomains, cfgCopy);
                var netKey = string.IsNullOrEmpty(set.NetSignature) ? null : EngineBlock.QuickKey(set.NetSignature, FilterEngine.StarterDomains, cfgCopy);
                var stamp = EngineBlock.StampFor(key);
                if (stamp == null && (stamp = EngineBlock.StampForNet(netKey)) != null)
                    EngineBlock.RememberKey(key, stamp, netKey); // listas mudaram só em esconder elementos e scriptlets
                // Montar as regras (umas 100 mil entradas) vai pela fila de folga: segundo plano, em ritmo lento.
                if (stamp == null) stamp = await Idle.Run("regras do motor", () =>
                {
                    // Regras novas precisam da lista de domínios (só acontece quando as listas mudam).
                    _filters.EnsureDomains();
                    var full = _filters.Current;
                    if (full == null || !full.DomainsLoaded || full.Signature != set.Signature)
                        throw new InvalidOperationException("listas mudaram durante a montagem das regras");
                    var st = EngineBlock.Write(EngineBlock.BuildRules(full, FilterEngine.StarterDomains, cfgCopy));
                    EngineBlock.RememberKey(key, st, netKey);
                    return st;
                });
                if (_engine.IsCurrent(stamp)) return; // nada mudou
                // Começou já bloqueando pelo motor (teste da abertura anterior) com estas mesmas regras?
                bool pre = _engine.Active && _engine.PreactivatedStamp == stamp;
                // Regras mudaram com o motor já bloqueando: o Akauan reassume enquanto a extensão é trocada
                // (cerca de 1 s), para nada passar nesse intervalo. O teste devolve o bloqueio ao motor.
                if (_engine.Active && !pre) { _engine.Deactivate(L.T("atualizando as regras")); ApplyEngineMode(); }
                bool reinstalled = await _engine.InstallAsync(core.Profile, stamp);
                if (!_engine.Installed || (pre && reinstalled))
                {
                    // A extensão não estava lá como esperado: o Akauan volta a filtrar até o teste confirmar.
                    if (_engine.Active) { _engine.Deactivate(_engine.Installed ? L.T("reinstalando as regras") : _engine.Status); ApplyEngineMode(); }
                    if (!_engine.Installed) return; // fica o bloqueio do Akauan
                }
                // Começou ativo, nada foi reinstalado e o teste da abertura anterior tem menos de uma semana: confia
                // nele. (O teste liga o acompanhamento de rede do motor por alguns instantes na primeira página.)
                if (pre && !reinstalled && EngineBlock.TestIsRecent()) { _engine.ConfirmPreactivated(); return; }
                // Confere (de novo, se já começou ativo) na próxima página carregada. Custo: um pedido de teste.
                _engineNeedsTest = true;
                _engineTestTries = 0;
            }
            catch (Exception ex)
            {
                Log.Write("Regras do motor: " + ex.Message);
                _engine.Deactivate(L.T("erro ao gerar as regras: ") + ex.Message);
                ApplyEngineMode();
            }
        }

        /// <summary>
        /// Se as regras e a versão do motor são as mesmas da última abertura em que o teste passou, o motor já
        /// começa bloqueando: a primeira página não passa duas vezes pelo filtro (motor e Akauan).
        /// </summary>
        void PreactivateEngineBlock()
        {
            if (_private) return;
            try
            {
                _engine.RuntimeVersion = _env?.BrowserVersionString;
                // Listas ainda carregando: a assinatura delas já é conhecida (a carga começa por ela).
                var sig = _filters.Current?.Signature ?? _filters.PendingSignature;
                if (!_cfg.EngineBlocking || sig == null || string.IsNullOrEmpty(_engine.RuntimeVersion)) return;
                var key = EngineBlock.QuickKey(sig, FilterEngine.StarterDomains, _cfg);
                var stamp = EngineBlock.StampFor(key);
                if (stamp != null && EngineBlock.WasInstalled(stamp) && EngineBlock.WasTested(stamp, _engine.RuntimeVersion))
                    _engine.Preactivate(stamp);
            }
            catch (Exception ex) { Log.Write("Bloqueio no motor (abertura): " + ex.Message); }
        }

        async Task TestEngineBlockAsync(BrowserTab tab)
        {
            var core = tab.View?.CoreWebView2;
            if (core == null || !_engine.Installed) return;
            _engineNeedsTest = false;
            var ok = await _engine.SelfTestAsync(core);
            if (ok == null)
            {
                // Inconclusivo (a página não deixou fazer o pedido de teste): tenta nas próximas páginas.
                if (++_engineTestTries < 6) _engineNeedsTest = true;
                else _engine.SetResult(false, L.T("o teste não conseguiu concluir; usando o bloqueio do Akauan"));
                return;
            }
            _engine.SetResult(ok.Value);
            ApplyEngineMode();
            Log.Write("Bloqueio no motor: " + _engine.Status);
        }

        /// <summary>Liga ou desliga a passagem dos pedidos pelo Akauan em todas as abas, conforme o motor.</summary>
        void ApplyEngineMode()
        {
            // Todas as janelas: as abas de outra conta e as anônimas dependem das regras do perfil principal (e do teste
            // no próprio perfil, EngineHandles).
            foreach (var w in AllWindows())
            {
                foreach (var t in w._tabs) w.SyncResourceFilter(t);
                w.UpdateShield();
            }
        }

        void ApplySiteFlags(BrowserTab t)
        {
            t.Protected = _cfg.IsProtected(t.PageHost);
            t.BlockingOff = t.Protected || _cfg.IsBlockingDisabled(t.PageHost);
        }

        void UpdateSiteChip()
        {
            if (_address == null) return;
            var t = _active;
            string url = null;
            try { url = t?.ReaderOf ?? t?.View?.CoreWebView2?.Source ?? t?.Url; } catch { url = t?.Url; }
            var sec = Security.Evaluate(url, out var unicodeHost);
            var chip = _address.Chip;
            string tip;
            chip.Visible = sec != SiteSecurity.None;
            switch (sec)
            {
                case SiteSecurity.Secure:
                    if (_cfg.IsProtected(Url.Host(url))) { _address.SetChip(Glyph.Lock, "", _theme.Accent); tip = L.T("Conexão segura · site protegido (o Akauan não interfere nesta página)"); }
                    else { _address.SetChip(Glyph.Lock, "", _theme.SubText); tip = L.T("Conexão segura"); }
                    break;
                case SiteSecurity.Insecure:
                    _address.SetChip(Glyph.Warning, L.T("Não seguro"), _theme.Danger);
                    tip = L.T("A conexão com este site não é criptografada. Não digite senhas nem dados de cartão aqui.");
                    break;
                case SiteSecurity.BadCertificate:
                    _address.SetChip(Glyph.Warning, L.T("Não seguro"), _theme.Danger);
                    tip = L.T("O certificado deste site não é válido: não dá para saber se ele é quem diz ser. Não digite senhas nem dados de cartão aqui.");
                    break;
                case SiteSecurity.Suspicious:
                    _address.SetChip(Glyph.Warning, L.T("Endereço suspeito"), _theme.Danger);
                    tip = L.T("Este endereço usa letras de outro alfabeto que imitam as nossas (") + unicodeHost + "). " +
                          L.T("Pode ser um site falso imitando outro. Confira antes de digitar qualquer dado.");
                    break;
                case SiteSecurity.File:
                    _address.SetChip(Glyph.Page, "", _theme.SubText); tip = L.T("Arquivo do seu computador"); break;
                case SiteSecurity.Local:
                    _address.SetChip(Glyph.Info, "", _theme.SubText); tip = L.T("Endereço local"); break;
                default:
                    _address.SetChip(Glyph.Info, "", _theme.SubText); tip = null; break;
            }
            _tip.SetToolTip(chip, tip);
            _address.PerformLayout();
        }

        void UpdatePopupIndicator()
        {
            if (_address == null) return;
            bool show = _active != null && _active.BlockedPopups.Count > 0;
            if (_address.Popup.Visible != show) { _address.Popup.Visible = show; _address.PerformLayout(); }
            if (show)
            {
                _address.Popup.GlyphColor = _theme.Danger;
                _address.Popup.SetTip(_active.BlockedPopups.Count == 1 ? L.T("Pop-up bloqueado") : _active.BlockedPopups.Count + L.T(" pop-ups bloqueados"));
            }
        }

        ContextMenuStrip ThemedMenu()
        {
            var m = new ContextMenuStrip
            {
                Renderer = new ToolStripProfessionalRenderer(new MenuColors(_theme)),
                BackColor = _theme.Toolbar,
                ShowImageMargin = false,
                ShowCheckMargin = true,
                Font = Fonts.Get("Segoe UI", 9.5f), // (uma fonte só para todos os menus: nada a liberar a cada clique)
            };
            m.Closed += (s, e) => BeginInvoke((Action)(() => m.Dispose()));
            return m;
        }

        void ShowSiteMenu()
        {
            var t = _active;
            var host = SiteOf(t); // o do menu inteiro: um clique vale para o site que o menu mostrou
            if (host.Length == 0) return;
            var key = Url.SiteKey(host);
            var sec = Security.Evaluate(t.View?.CoreWebView2?.Source ?? t.Url, out var unicodeHost);
            var m = ThemedMenu();
            m.Items.Add(new ToolStripLabel(key) { Font = Fonts.Get("Segoe UI", 10f, FontStyle.Bold), ForeColor = _theme.Text });
            string status =
                sec == SiteSecurity.Secure ? L.T("Conexão segura (criptografada)") :
                sec == SiteSecurity.Insecure ? L.T("Conexão NÃO criptografada: não digite senhas aqui") :
                sec == SiteSecurity.BadCertificate ? L.T("Certificado inválido: não digite senhas aqui") :
                sec == SiteSecurity.Suspicious ? L.T("Endereço com letras de outro alfabeto: ") + unicodeHost :
                L.T("Endereço local");
            m.Items.Add(new ToolStripLabel(status) { ForeColor = sec == SiteSecurity.Secure ? _theme.SubText : _theme.Danger });
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem Check(string text, bool on, bool enabled, Action a)
            {
                var it = new ToolStripMenuItem(text) { Checked = on, Enabled = enabled, ForeColor = _theme.Text };
                it.Click += (s, e) => a();
                m.Items.Add(it);
                return it;
            }
            bool prot = _cfg.IsProtected(host);
            Check(L.T("Site protegido (o Akauan não interfere)"), prot, true, () => ToggleProtected(t, host));
            Check(L.T("Bloqueio de anúncios"), !prot && !_cfg.IsBlockingDisabled(host), !prot, () => ToggleBlocking(t, host));
            Check(L.T("Permitir pop-ups"), _cfg.IsPopupAllowed(host), true, () => TogglePopups(host));
            m.Items.Add(new ToolStripSeparator());
            var cfgItem = new ToolStripMenuItem(L.T("Configurações de segurança…")) { ForeColor = _theme.Text };
            cfgItem.Click += (s, e) => OpenSettings();
            m.Items.Add(cfgItem);
            m.Show(_address.Chip, new Point(0, _address.Chip.Height + Dpi.S(this, 4)));
        }

        async void ToggleProtected(BrowserTab t, string host)
        {
            if (_cfg.IsProtected(host)) _cfg.ProtectedSites.RemoveAll(x => Url.MatchesAny(host, new[] { x }));
            else _cfg.ProtectedSites.Add(Url.SiteKey(host));
            _cfg.Save();
            foreach (var x in _tabs) ApplySiteFlags(x);
            UpdateToolbar();
            await RefreshAgents();
            await RefreshEngineBlockAsync();
            try { t.View?.CoreWebView2?.Reload(); } catch { }
        }

        void TogglePopups(string host)
        {
            if (_cfg.IsPopupAllowed(host)) _cfg.PopupAllowedSites.RemoveAll(x => Url.MatchesAny(host, new[] { x }));
            else _cfg.PopupAllowedSites.Add(Url.SiteKey(host));
            _cfg.Save();
        }

        void ShowPopupMenu()
        {
            var t = _active;
            if (t == null || t.BlockedPopups.Count == 0) return;
            var m = ThemedMenu();
            m.ShowCheckMargin = false;
            m.Items.Add(new ToolStripLabel(L.T("O site tentou abrir sem você clicar:")) { ForeColor = _theme.SubText });
            foreach (var u in t.BlockedPopups.ToList())
            {
                var label = u.Length > 70 ? u.Substring(0, 67) + "…" : u;
                var it = new ToolStripMenuItem(L.T("Abrir ") + label.Replace("&", "&&")) { ForeColor = _theme.Text };
                var url = u;
                it.Click += (s, e) => { t.BlockedPopups.Remove(url); UpdatePopupIndicator(); _ = NewTab(url, true, t); };
                m.Items.Add(it);
            }
            m.Items.Add(new ToolStripSeparator());
            var host = SiteOf(t);
            var allow = new ToolStripMenuItem(L.T("Sempre permitir pop-ups em ") + Url.SiteKey(host)) { ForeColor = _theme.Text };
            allow.Click += (s, e) => { if (!_cfg.IsPopupAllowed(host)) TogglePopups(host); t.BlockedPopups.Clear(); UpdatePopupIndicator(); };
            m.Items.Add(allow);
            m.Show(_address.Popup, new Point(_address.Popup.Width, _address.Popup.Height + Dpi.S(this, 4)), ToolStripDropDownDirection.BelowLeft);
        }

        void UpdateShield()
        {
            if (_shield == null) return;
            var t = _active;
            var host = SiteOf(t);
            if (host.Length == 0)
            {
                _shield.GlyphColor = _theme.Muted;
                _shield.SetTip(L.T("Bloqueio de anúncios"));
            }
            else if (_cfg.IsProtected(host))
            {
                _shield.GlyphColor = _theme.Muted;
                _shield.SetTip(L.T("Site protegido: o Akauan não interfere em ") + Url.SiteKey(host) + L.T(" (sem bloqueio)"));
            }
            else if (_cfg.IsBlockingDisabled(host))
            {
                _shield.GlyphColor = _theme.Muted;
                _shield.SetTip(L.T("Bloqueio desativado em ") + Url.SiteKey(host) + L.T("\nClique para ativar"));
            }
            else
            {
                _shield.GlyphColor = _theme.Accent;
                _shield.SetTip(L.T("Bloqueio ativo em ") + Url.SiteKey(host) + (_engine.Active ? L.T(" (feito pelo motor)") : "") + L.T("\nClique para desativar neste site"));
            }
            _shield.Invalidate();
        }

        void UpdateWindowTitle()
        {
            var t = _active;
            var app = _private ? Channel.Title + L.T(" (anônimo)") : Channel.Title;
            Text = t == null || t.DisplayTitle == L.T("Nova aba") ? app : t.DisplayTitle + " – " + app;
        }

        void ReloadOrStop()
        {
            var core = _active?.View?.CoreWebView2;
            if (core == null) return;
            if (_active.Loading) core.Stop(); else core.Reload();
        }

        void FocusAddress()
        {
            _address.Box.Focus();
            _address.Box.SelectAll();
        }

        void OnAddressKeyDown(object sender, KeyEventArgs e)
        {
            _lastKeyDelete = e.KeyCode == Keys.Back || e.KeyCode == Keys.Delete;
            bool listOpen = _suggest.Visible && _suggest.Items.Count > 0;
            if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
            {
                if (listOpen) _suggest.StepSelection(e.KeyCode == Keys.Down ? 1 : -1);
                e.Handled = true; e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true; e.SuppressKeyPress = true;
                bool newTab = e.Alt;
                var chosen = listOpen ? _suggest.Current : null;
                if (chosen != null) { ChooseSuggestion(chosen, newTab); return; }
                _suggest.HideList();
                var url = Url.FromInput(_address.Box.Text, _cfg);
                if (url == null) return;
                if (newTab || _active == null) { _ = NewTab(url, true, _active); return; }
                _active.TypedNavigation = true;
                Navigate(_active, url);
                _active.View?.Focus();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true; e.SuppressKeyPress = true;
                if (listOpen)
                {
                    _suggest.HideList();
                    var typed = TypedText();
                    _suppressSuggest = true;
                    _address.Box.Text = typed;
                    _address.Box.SelectionStart = typed.Length;
                    _suppressSuggest = false;
                    return;
                }
                _address.Box.Text = _active == null ? "" : Url.Display(_active.Url);
                _active?.View?.Focus();
            }
            else if (e.KeyCode == Keys.Delete && e.Shift && listOpen && _suggest.Current != null && _suggest.Current.Kind == Suggestion.Kinds.History)
            {
                // Shift+Del apaga do histórico a sugestão marcada (como no Chrome e no Edge).
                e.Handled = true; e.SuppressKeyPress = true;
                _history.Remove(_suggest.Current.Url);
                RefreshSuggestions(TypedText());
            }
        }

        // ================================================================== Sugestões

        /// <summary>O que foi realmente digitado (sem o trecho autocompletado, que fica selecionado no fim).</summary>
        string TypedText()
        {
            var b = _address.Box;
            if (b.SelectionLength > 0 && b.SelectionStart + b.SelectionLength == b.Text.Length) return b.Text.Substring(0, b.SelectionStart);
            return b.Text;
        }

        void OnAddressTextChanged(object sender, EventArgs e)
        {
            if (_suppressSuggest || !_address.Box.Focused) return;
            var typed = _address.Box.Text;
            if (typed.Trim().Length == 0) { _suggest.HideList(); return; }

            // Primeiro as sugestões: a mesma passada pelo histórico já acha o autocompletar (antes eram duas).
            RefreshSuggestions(typed);

            // Autocompletar: "g1" vira "g1.globo.com", com o complemento selecionado.
            if (!_lastKeyDelete && _address.Box.SelectionStart == typed.Length)
            {
                var completion = _history.Complete(typed, _favs);
                if (completion != null && completion.Length > typed.Length)
                {
                    _suppressSuggest = true;
                    _address.Box.Text = completion;
                    _address.Box.Select(typed.Length, completion.Length - typed.Length);
                    _suppressSuggest = false;
                }
            }

            _suggestTimer.Stop();
            if (_cfg.SearchSuggestions && SearchSuggest.ShouldQuery(typed)) _suggestTimer.Start();
            if (_cfg.PreloadConnections) ScheduleWarm(PredictHost());
        }

        void RefreshSuggestions(string typed)
        {
            var q = (typed ?? "").Trim();
            if (q.Length == 0) { _suggest.HideList(); return; }
            var list = _history.Search(q, 6, _favs, _titleFilter);
            list.Add(new Suggestion { Kind = Suggestion.Kinds.Search, Text = q });
            if (_webFor != null && string.Equals(_webFor.Trim(), q, StringComparison.OrdinalIgnoreCase))
                foreach (var w in _webSuggestions)
                {
                    if (list.Count >= 11) break;
                    if (string.Equals(w, q, StringComparison.OrdinalIgnoreCase) || _titleFilter.Matches(w)) continue;
                    list.Add(new Suggestion { Kind = Suggestion.Kinds.Search, Text = w });
                }
            _suggest.Theme = _theme;
            _suggest.Items.Clear();
            _suggest.Items.AddRange(list);
            _suggest.Selected = -1;
            _suggest.ShowUnder(_address);
        }

        async void FetchWebSuggestions()
        {
            _suggestTimer.Stop();
            var typed = TypedText();
            if (!_cfg.SearchSuggestions || !SearchSuggest.ShouldQuery(typed)) return;
            _suggestCts?.Cancel();
            var cts = _suggestCts = new CancellationTokenSource();
            var list = await SearchSuggest.FetchAsync(_cfg.SearchEngine, typed.Trim(), cts.Token);
            if (cts.IsCancellationRequested || !_address.Box.Focused || TypedText() != typed) return;
            _webFor = typed;
            _webSuggestions = list;
            RefreshSuggestions(typed);
        }

        void ChooseSuggestion(Suggestion s, bool newTab)
        {
            _suggest.HideList();
            var url = s.Kind == Suggestion.Kinds.Search ? _cfg.SearchUrl(s.Text) : s.Url;
            if (newTab || _active == null) { _ = NewTab(url, true, _active); return; }
            _suppressSuggest = true;
            _address.Box.Text = Url.Display(url);
            _suppressSuggest = false;
            _active.TypedNavigation = true;
            Navigate(_active, url);
            _active.View?.Focus();
        }

        // ================================================================== Favoritos e histórico

        void UpdateStar()
        {
            if (_address == null) return;
            bool web = _active != null && History.Recordable(_active.Url);
            bool fav = web && _favs.Contains(_active.Url);
            _address.Star.Visible = web;
            _address.Star.Glyph = fav ? Glyph.StarFilled : Glyph.Star;
            _address.Star.GlyphColor = fav ? _theme.Accent : _theme.SubText;
            _address.Star.SetTip(fav ? L.T("Editar favorito (Ctrl+D)") : L.T("Adicionar aos favoritos (Ctrl+D)"));
            _address.Star.Invalidate();
        }

        void ToggleFavoriteCurrent()
        {
            var t = _active;
            if (t == null) return;
            var url = t.View?.CoreWebView2?.Source ?? t.Url;
            if (!History.Recordable(url)) return;
            var node = _favs.FindByUrl(url);
            bool isNew = node == null;
            if (isNew)
            {
                var title = t.DisplayTitle == L.T("Nova aba") ? Url.SiteKey(Url.Host(url)) : t.DisplayTitle;
                node = FavNode.Link(title, url);
                _favs.Data.Bar.Children.Add(node);
                _favs.Commit();
                if (t.Favicon != null) { FaviconCache.Save(url, t.Favicon); _favBar.Invalidate(); } // favoritar é pedir para guardar, inclusive na anônima
            }
            using (var f = new EditFavoriteForm(_favs, node, isNew)) f.ShowDialog(this);
            UpdateStar();
        }

        void ToggleFavoritesBar()
        {
            _cfg.ShowFavoritesBar = !_cfg.ShowFavoritesBar;
            _favBar.Visible = _cfg.ShowFavoritesBar && !_fullscreen;
            _cfg.Save();
        }

        void OpenHistory()
        {
            _history.Start(); // se ainda não carregou (aberto logo na abertura), carrega já
            using (var f = new HistoryForm(_history, _titleFilter))
            {
                f.OpenRequested += u => _ = NewTab(u, true, _active);
                f.Cleared += sites => _ = Guarded(ClearEngineDataAsync(sites));
                f.ShowDialog(this);
            }
        }

        /// <summary>
        /// Limpar: o motor guarda um histórico próprio (visitas e downloads), que o "Limpar todo o histórico" não alcançava,
        /// e o registro de erros cita sites. "sites": cookies, cache e o que os sites guardaram. Vale para todas as contas,
        /// também as que não têm aba aberta agora.
        /// </summary>
        async Task ClearEngineDataAsync(bool sites)
        {
            var kinds = sites
                ? CoreWebView2BrowsingDataKinds.AllSite | CoreWebView2BrowsingDataKinds.DiskCache
                : CoreWebView2BrowsingDataKinds.BrowsingHistory | CoreWebView2BrowsingDataKinds.DownloadHistory;
            var done = new HashSet<string>(StringComparer.Ordinal);
            bool failed = false;
            string home = null; // pasta onde o motor guarda os perfis
            foreach (var w in AllWindows().ToList())
                foreach (var t in w._tabs.ToList())
                {
                    var p = t.View?.CoreWebView2?.Profile;
                    try { if (p != null && !p.IsInPrivateModeEnabled) home = home ?? Path.GetDirectoryName(p.ProfilePath); } catch { }
                    if (p == null || !done.Add(p.IsInPrivateModeEnabled ? "anônima" : p.ProfileName)) continue;
                    try { await p.ClearBrowsingDataAsync(kinds); }
                    catch (Exception ex) { failed = true; Log.Write("Limpar dados: " + ex.Message); }
                }
            foreach (var a in BrowserTab.Accounts.Concat(new[] { BrowserTab.PdfAccount }))
            {
                var name = "conta" + a;
                if (home == null || done.Contains(name) || !Directory.Exists(Path.Combine(home, name))) continue;
                // Conta sem aba aberta: o motor só limpa por uma página dela. Uma escondida, só para isso.
                var v = new WebView2 { Visible = false, Size = new Size(1, 1) };
                try
                {
                    var env = await _envTask;
                    var o = env.CreateCoreWebView2ControllerOptions();
                    o.ProfileName = name;
                    _content.Controls.Add(v);
                    _viewSeq++;
                    await v.EnsureCoreWebView2Async(env, o);
                    await v.CoreWebView2.Profile.ClearBrowsingDataAsync(kinds);
                }
                catch (Exception ex) { failed = true; Log.Write("Limpar dados (" + name + "): " + ex.Message); }
                finally { try { _content.Controls.Remove(v); v.Dispose(); } catch { } }
            }
            if (!sites) { Log.Clear(); return; }
            ShowNotice(failed ? L.T("Nem tudo pôde ser apagado. Feche e abra o Akauan e tente de novo.") : L.T("Cookies, cache e dados dos sites apagados. Recarregue as páginas abertas."), 8);
        }

        void OpenImport(string preselectBrowser)
        {
            ImportResult r;
            string source;
            using (var f = new ImportForm(_history, preselectBrowser))
            {
                f.ShowDialog(this);
                r = f.Result;
                source = f.ResultSource;
            }
            if (r == null) return;
            var label = source == "arquivo" ? L.T("Importado de arquivo") : L.T("Importado do ") + source;
            _favs.Import(r.Bar, r.Other, label);
            _favs.Commit();
            if (r.Engine != null) { _cfg.SearchEngine = r.Engine; _cfg.Save(); }
            _favBar.Relayout();
        }

        void ToggleBlockingForSite() => ToggleBlocking(_active, SiteOf(_active));

        async void ToggleBlocking(BrowserTab t, string host)
        {
            if (t == null || host.Length == 0) return;
            var key = Url.SiteKey(host);
            if (_cfg.IsBlockingDisabled(host))
                _cfg.BlockingDisabledSites.RemoveAll(s => Url.MatchesAny(host, new[] { s }));
            else
                _cfg.BlockingDisabledSites.Add(key);
            _cfg.Save();
            foreach (var x in _tabs) ApplySiteFlags(x);
            UpdateShield();
            await RefreshAgents(); // regras +js também respeitam o escudo
            await RefreshEngineBlockAsync();
            try { t.View?.CoreWebView2?.Reload(); } catch { }
        }

        // ================================================================== Atalhos

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (HandleShortcut(keyData, false)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        bool HandleShortcut(Keys k, bool fromPage)
        {
            switch (k)
            {
                case Keys.Control | Keys.T: _ = NewTab(null, true); return true;
                case Keys.Control | Keys.W:
                case Keys.Control | Keys.F4: CloseTab(_active); return true;
                case Keys.Control | Keys.Tab:
                case Keys.Control | Keys.PageDown: Cycle(1); return true;
                case Keys.Control | Keys.Shift | Keys.Tab:
                case Keys.Control | Keys.PageUp: Cycle(-1); return true;
                case Keys.Control | Keys.L:
                case Keys.Alt | Keys.D:
                case Keys.F6: FocusAddress(); return true;
                case Keys.Control | Keys.Shift | Keys.T: ReopenClosed(); return true;
                case Keys.Control | Keys.Shift | Keys.N: OpenPrivateWindow(); return true;
                case Keys.F11: if (_fullscreen) ExitFullscreen(); else SetFullscreen(true); return true;
                case Keys.F9: _ = ToggleReader(_active); return true;
                case Keys.Shift | Keys.Escape: OpenTaskManager(); return true;
                case Keys.Control | Keys.D: ToggleFavoriteCurrent(); return true;
                case Keys.Control | Keys.Shift | Keys.B: ToggleFavoritesBar(); return true;
                case Keys.Control | Keys.H: OpenHistory(); return true;
            }
            var key = k & Keys.KeyCode;
            var mods = k & Keys.Modifiers;
            if (mods == Keys.Control && key >= Keys.D1 && key <= Keys.D9 && _tabs.Count > 0)
            {
                int i = key == Keys.D9 ? _tabs.Count - 1 : Math.Min(_tabs.Count - 1, key - Keys.D1);
                _ = Activate(_tabs[i]);
                return true;
            }
            if (ExtensionShortcut(k)) return true;
            if (!fromPage)
            {
                // Com o foco fora da página (barra de endereço), os atalhos da página também valem.
                var core = _active?.View?.CoreWebView2;
                if (core == null) return false;
                if (k == Keys.F5 || k == (Keys.Control | Keys.R)) { core.Reload(); return true; }
                if (k == (Keys.Alt | Keys.Left)) { if (core.CanGoBack) core.GoBack(); return true; }
                if (k == (Keys.Alt | Keys.Right)) { if (core.CanGoForward) core.GoForward(); return true; }
            }
            return false;
        }

        /// <summary>Sai da tela cheia, inclusive a pedida pela página (vídeo, apresentação).</summary>
        void ExitFullscreen()
        {
            try
            {
                var core = _active?.View?.CoreWebView2;
                if (core != null && core.ContainsFullScreenElement)
                    _ = core.ExecuteScriptAsync("document.fullscreenElement && document.exitFullscreen()");
            }
            catch { }
            SetFullscreen(false);
        }

        Label _fsNotice;
        readonly System.Windows.Forms.Timer _fsTimer = new System.Windows.Forms.Timer { Interval = 4000 };

        /// <summary>
        /// Aviso ao entrar em tela cheia, como no Chrome e no Edge. Sem ele, um site poderia ocupar a tela
        /// inteira e desenhar uma barra de endereço falsa (com o endereço do seu banco) para enganar você.
        /// </summary>
        void ShowFullscreenNotice(string pageHost)
        {
            if (_fsNotice == null)
            {
                _fsNotice = new Label
                {
                    AutoSize = true,
                    BackColor = Color.FromArgb(0x20, 0x20, 0x20),
                    ForeColor = Color.White,
                    Font = Fonts.Get("Segoe UI", 11f),
                    Padding = new Padding(Dpi.S(this, 14), Dpi.S(this, 9), Dpi.S(this, 14), Dpi.S(this, 9)),
                    Visible = false,
                };
                Controls.Add(_fsNotice);
                _fsTimer.Tick += (s, e) => { _fsTimer.Stop(); if (_fsNotice != null) _fsNotice.Visible = false; };
            }
            _fsNotice.Text = string.IsNullOrEmpty(pageHost)
                ? L.T("Tela cheia  ·  aperte F11 para sair")
                : pageHost + L.T(" está em tela cheia  ·  aperte Esc para sair");
            _fsNotice.Visible = true;
            _fsNotice.Location = new Point(Math.Max(0, (ClientSize.Width - _fsNotice.PreferredSize.Width) / 2), Dpi.S(this, 18));
            _fsNotice.BringToFront();
            _fsTimer.Stop();
            _fsTimer.Start();
        }

        void SetFullscreen(bool on, string pageHost = null)
        {
            if (on == _fullscreen) { if (on) ShowFullscreenNotice(pageHost); return; }
            _fullscreen = on;
            if (!on && _fsNotice != null) { _fsTimer.Stop(); _fsNotice.Visible = false; }
            SuspendLayout();
            if (on)
            {
                _prevState = WindowState;
                _prevBorder = FormBorderStyle;
                _strip.Visible = _toolbar.Visible = _line.Visible = _favBar.Visible = false;
                if (_notice != null) _notice.Visible = false;
                if (_updateBar != null && _updateBar.Visible) { _updateBar.Visible = false; _updateBarHidden = true; }
                FormBorderStyle = FormBorderStyle.None;
                if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
                WindowState = FormWindowState.Maximized;
            }
            else
            {
                FormBorderStyle = _prevBorder;
                WindowState = _prevState;
                _strip.Visible = _toolbar.Visible = _line.Visible = true;
                _favBar.Visible = _cfg.ShowFavoritesBar;
                if (_updateBarHidden) { _updateBarHidden = false; _updateBar.Visible = true; }
            }
            SyncSidePanel();
            ResumeLayout();
            if (on) ShowFullscreenNotice(pageHost);
        }

        // ================================================================== Menu

        void OpenTaskManager()
        {
            try { _active?.View?.CoreWebView2?.OpenTaskManagerWindow(); } catch (Exception ex) { Log.Write("Gerenciador: " + ex.Message); }
        }

        async Task UpdateListsNow()
        {
            Cursor = Cursors.AppStarting;
            try
            {
                var r = await _filters.UpdateIfStaleAsync(_cfg, true);
                bool ok = r != FilterEngine.UpdateResult.Failed;
                MessageBox.Show(this, r == FilterEngine.UpdateResult.Changed
                    ? L.T("Listas atualizadas. ") + _filters.DomainCount.ToString("N0", L.Culture) + L.T(" domínios bloqueados.")
                    : ok ? L.T("As listas já estavam em dia (nenhuma mudou desde a última vez).")
                    : L.T("Não foi possível baixar as listas agora (sem internet ou atualização já em andamento)."),
                    L.T("Akauan"), MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
            finally { Cursor = Cursors.Default; }
        }

        async void OpenSettings()
        {
            bool langChanged;
            using (var f = new SettingsForm(_cfg, _filters))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                langChanged = f.LanguageChanged;
            }
            _cfg.Save();
            _filters.Reload(_cfg);
            SingleInstance.SetAutoStart(_cfg.QuickStart); // abrir (ou não) escondido no login
            _ = _filters.UpdateIfStaleAsync(_cfg, false);
            // As configurações são as mesmas em todas as janelas (a principal e as anônimas).
            foreach (var w in AllWindows()) if (w != this) _ = w.ApplySettingsHere(false);
            await ApplySettingsHere(true);
            if (langChanged && !_private &&
                MessageBox.Show(this, L.T("O novo idioma vale ao reabrir o Akauan. Reabrir agora? As abas voltam como estão."),
                    Channel.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                RestartForEngine();
        }

        /// <summary>Configurações mudaram: esta janela se ajusta (e a aba atual recarrega, na janela de onde vieram).</summary>
        async Task ApplySettingsHere(bool reloadActive)
        {
            if (IsDisposed) return;
            _lookalikeWarned.Clear(); // site tirado da lista de confiança volta a avisar já nesta sessão
            _titleFilter = new WordFilter(_cfg.FilteredWords);
            foreach (var t in _tabs)
            {
                t.TitleFiltered = _titleFilter.Matches(t.Title);
                ApplySiteFlags(t);
            }
            if (_cfg.MediaBar && !_thumbAdded) AddThumbButtons(); else UpdateMediaBar(); // mini player ligado ou desligado agora
            _favBar.WidthMode = _cfg.FavWidth; _favBar.Relayout();
            _favBar.Visible = _cfg.ShowFavoritesBar && !_fullscreen;
            _strip.Invalidate();
            UpdateToolbar();
            await RefreshAgents();
            // Recarrega a aba atual para as mudanças aparecerem já.
            if (reloadActive) try { _active?.View?.CoreWebView2?.Reload(); } catch { }
        }

        /// <summary>
        /// Relatório do que o Akauan está fazendo na página aberta: bloqueio, regras das listas para o site,
        /// scripts de outros sites que passaram (e por quê) e o estado do script dentro da página.
        /// Aparece numa janela de onde dá para copiar ou salvar (para mandar a quem for ajudar).
        /// </summary>
        async Task ShowDiagnostics()
        {
            var t = _active;
            var core = t?.View?.CoreWebView2;
            if (core == null) return;
            var sb = new System.Text.StringBuilder();
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            string src = "";
            try { src = core.Source; } catch { }
            sb.AppendLine(Channel.Name + " " + v.ToString(3) + " · " + src);
            sb.AppendLine(L.T("Site: ") + t.PageHost + (t.Account != null ? L.T(" · Conta ") + t.Account + L.T(" (perfil separado)") : "") + (t.Protected ? L.T(" · PROTEGIDO") : "") + (t.BlockingOff ? L.T(" · bloqueio DESLIGADO") : L.T(" · bloqueio ligado")) +
                          L.T(" · filtro de pedidos ") + (t.FilterOn ? L.T("ativo") : L.T("inativo")) + L.T(" · bloqueados: ") + t.BlockedCount);
            sb.AppendLine(L.T("Listas: ") + _filters.DomainCount.ToString("N0") + L.T(" domínios · ") +
                          (_filters.UrlRuleCount > 0 ? _filters.UrlRuleCount.ToString("N0") + L.T(" regras de endereço") : L.T("regras de endereço ainda não carregadas")) +
                          (_filters.LastLoadInfo.Length > 0 ? " (" + _filters.LastLoadInfo + ")" : ""));
            sb.AppendLine(L.T("Bloqueio dentro do motor: ") + (!_cfg.EngineBlocking ? L.T("desligado nas Configurações") : AltEngineStatus(t) ?? _engine.Status) +
                          (_engine.Active ? L.T(" (a lista de pedidos abaixo fica vazia: o Akauan não os vê mais)") : ""));
            sb.AppendLine(L.T("Exceções das listas para este site: ") + _filters.PageInfo(t.PageHost));
            sb.AppendLine(L.T("Sites maliciosos barrados também ao abrir: ") + (_cfg.ListMalware ? MalwareGuard.Summary : L.T("lista desligada nas Configurações")));
            sb.AppendLine(L.T("Regras de ocultação enviadas: ") + _filters.CosmeticCss(t.PageHost).Length.ToString("N0") + L.T(" caracteres"));
            int sl = _filters.ScriptletCount(t.PageHost);
            sb.AppendLine(L.T("Regras +js (scriptlets) para este site: ") + sl + (sl > 0 && t.BlockingOff ? L.T(" (não aplicadas: bloqueio desligado)") : "") +
                          (Scriptlets.LastFailed ? L.T(" · ATENÇÃO: as regras +js não foram para as páginas (dados fora do formato; veja erros.log)") : "") +
                          L.T(" · total nas listas: ") + (_filters.Current?.ScriptletRuleCount ?? 0));
            sb.AppendLine(L.T("Limpeza de links: ") + (_cfg.CleanLinks ? L.T("ligada") : L.T("desligada")) +
                          L.T(" · scripts do Akauan registrados nesta aba: ") + t.AgentScriptIds.Count + (t.AgentScriptIds.Count == 1 ? "" : L.T(" (deveria ser 1)")));
            sb.AppendLine(L.T("Pedidos de notificação feitos sem clique, negados nesta aba: ") + t.NotificationsDenied);
            sb.AppendLine(L.T("Montagem da página no clique: ") + (!_cfg.Prefetch ? L.T("desligada (pré-busca desligada nas Configurações)") :
                          _cfg.PrerenderOff ? L.T("DESLIGADA (o motor não pôs o script do Akauan numa página montada)") : L.T("ligada")) +
                          L.T(" · janela minimizada esconde a página: sim"));
            sb.AppendLine(MediaDiag());
            sb.AppendLine(L.T("Extensões instaladas: ") + (Extensions.List.Count == 0 ? L.T("nenhuma") :
                          string.Join(", ", Extensions.List.Select(x => x.Name + " " + x.Version + (x.Pending ? " (pendente)" : "")))) +
                          (EngineBoot.Extensions ? "" : L.T(" · motor sem extensões nesta abertura")));
            var extDiag = await ExtensionsDiag();
            if (extDiag != null) sb.AppendLine(extDiag);
            sb.AppendLine(L.T("Página escondida quando outra janela cobre o Akauan: ") + (_cfg.HideWhenCovered ?
                          L.T("ligado (") + (_fgHook != IntPtr.Zero ? L.T("escondeu ") + _coveredCount + L.T("x desde que abriu") : L.T("o Windows não aceitou o aviso")) + ")" : L.T("desligado")));
            sb.AppendLine(L.T("Acessibilidade das páginas: ") + (EngineBoot.ScreenReaderKeptAccessibility ? L.T("LIGADA (havia leitor de tela ao abrir)") :
                          _cfg.AccessibilityOff ? L.T("desligada (economia de CPU)") : L.T("ligada (Configurações)")));
            sb.AppendLine(L.T("Otimizador automático: ") + (!_cfg.AutoOptimize ? L.T("desligado nas Configurações") :
                          _optimizer.Broken ? L.T("indisponível neste motor (vale só o congelamento por tempo)") : L.T("ligado")));
            var sample = _optimizer.LastSample.Where(g => g.Percent >= 0).ToList();
            if (sample.Count > 0)
            {
                sb.AppendLine(L.T("  Última medição (") + _optimizer.LastSampleAt.ToString("HH:mm:ss") + L.T("), processador por aba nos 30 s anteriores:"));
                foreach (var g in sample.OrderByDescending(g => g.Percent))
                    sb.AppendLine("    " + g.Percent.ToString("0.0") + "%  " + string.Join(" + ", g.Tabs.Select(x => Short(x.DisplayTitle) + (x == _active ? L.T(" (aba atual)") : ""))));
            }
            else sb.AppendLine(L.T("  Nenhuma medição recente (só mede quando há abas escondidas acordadas)."));
            foreach (var ev in _optimizer.Events) sb.AppendLine("  " + ev);
            sb.AppendLine();
            sb.AppendLine(L.T("Scripts de outros sites que PASSARAM:"));
            if (t.RecentAllowedScripts.Count == 0) sb.AppendLine(L.T("  (nenhum)"));
            foreach (var h in t.RecentAllowedScripts) sb.AppendLine("  " + h + " → " + _filters.Explain(h, t.PageHost));
            sb.AppendLine(L.T("Bloqueados (últimos): ") + (t.RecentBlocked.Count == 0 ? L.T("(nenhum)") : string.Join(", ", t.RecentBlocked)));
            if (t.RecentRules.Count > 0)
            {
                sb.AppendLine(L.T("Regras de endereço que decidiram (últimas):"));
                foreach (var r in t.RecentRules) sb.AppendLine("  " + r);
            }
            sb.AppendLine();
            string agent = null;
            if (t.Protected) agent = L.T("site protegido: o script do Akauan não age nesta página");
            else if (t.AgentExposed) agent = L.T("o script do Akauan não recebeu resposta a tempo e devolveu o acesso à página; os avisos desta página estão sendo ignorados");
            else
            {
                try { agent = await AskAgentDiag(t); }
                catch (Exception ex) { agent = L.T("não foi possível consultar: ") + ex.Message; }
                if (agent == null) agent = L.T("o script do Akauan não se apresentou nesta página (ou não respondeu)");
            }
            sb.AppendLine(L.T("Dentro da página:"));
            sb.AppendLine(agent);
            using (var f = new ReportForm(L.T("Diagnóstico desta página"),
                L.T("O que o Akauan fez nesta página: bloqueio, regras aplicadas e o que passou."), sb.ToString(), ReportForm.FileNameFor("diagnostico")))
                f.ShowDialog(this);
        }

        /// <summary>Entra ou sai do modo leitura na aba.</summary>
        async Task ToggleReader(BrowserTab t)
        {
            var core = t?.View?.CoreWebView2;
            if (core == null) return;
            if (t.ReaderOf != null)
            {
                var original = t.ReaderOf;
                if (core.CanGoBack) core.GoBack(); else NavigateCore(t, original);
                return;
            }
            string src = "";
            try { src = core.Source; } catch { }
            if (!Url.IsWeb(src) || t.Protected) return;
            string result = null;
            try { result = await core.ExecuteScriptAsync(ReaderMode.Script(_cfg.FilteredWords)); }
            catch (Exception ex) { Log.Write("Modo leitura: " + ex.Message); }
            var art = ReaderMode.Parse(result);
            if (art == null)
            {
                _tip.Show(L.T("Esta página não tem um texto principal para o modo leitura."), _reader, 0, _reader.Height + Dpi.S(this, 4), 2500);
                return;
            }
            var html = ReaderMode.Build(art, src);
            if (html.Length > 1900000) // limite do motor para página montada pelo programa
            {
                _tip.Show(L.T("Esta página é grande demais para o modo leitura."), _reader, 0, _reader.Height + Dpi.S(this, 4), 2500);
                return;
            }
            if (t.View?.CoreWebView2 != core) return; // a aba mudou enquanto extraía
            t.ReaderOf = src;
            t.ReaderHost = Url.Host(src);
            t.ReaderPending = true;
            core.NavigateToString(html);
            if (t == _active) UpdateToolbar();
        }

        // ================================================================== Atualização do motor

        string _pendingEngine;   // versão nova do motor já instalada, esperando o Akauan reabrir
        Panel _updateBar;
        bool _updateBarHidden;   // escondida só durante a tela cheia
        Label _updateText;
        LinkLabel _updateNow, _updateLater;
        public static bool RestartRequested;
        public static int BrowserPid;

        /// <summary>
        /// O Windows instala versões novas do motor (com as correções de segurança do Edge) sozinho, mas o
        /// Akauan só passa a usá-las ao reabrir. O próprio motor avisa quando há uma nova: nenhum custo até lá.
        /// </summary>
        void WatchEngineUpdates()
        {
            if (_env == null) return;
            try { _env.NewBrowserVersionAvailable += (s, e) => BeginInvoke((Action)CheckEngineUpdate); }
            catch (Exception ex) { Log.Write("Aviso de atualização do motor: " + ex.Message); }
        }

        void CheckEngineUpdate()
        {
            string current = _env?.BrowserVersionString, available = null;
            try { available = CoreWebView2Environment.GetAvailableBrowserVersionString(null); } catch { }
            if (string.IsNullOrEmpty(current) || string.IsNullOrEmpty(available)) return;
            try { if (CoreWebView2Environment.CompareBrowserVersions(available, current) <= 0) return; } catch { return; }
            _pendingEngine = available;
            Log.Write("Motor novo disponível: " + available + " (em uso: " + current + ")");
            ShowUpdateBar();
        }

        void ShowUpdateBar()
        {
            if (_updateBar == null)
            {
                _updateBar = new Panel { Dock = DockStyle.Top, Height = Dpi.S(this, 34), Padding = new Padding(Dpi.S(this, 12), 0, Dpi.S(this, 8), 0) };
                _updateText = new Label { AutoSize = true, Font = Fonts.Get("Segoe UI", 9.5f), Margin = Padding.Empty };
                _updateNow = new LinkLabel { Text = L.T("Reabrir agora"), AutoSize = true, Font = Fonts.Get("Segoe UI", 9.5f, FontStyle.Bold) };
                _updateLater = new LinkLabel { Text = L.T("Depois"), AutoSize = true, Font = Fonts.Get("Segoe UI", 9.5f) };
                _updateNow.LinkClicked += (s, e) => RestartForEngine();
                _updateLater.LinkClicked += (s, e) => { _updateBar.Visible = false; };
                _updateBar.Controls.AddRange(new Control[] { _updateText, _updateNow, _updateLater });
                _updateBar.Resize += (s, e) => LayoutUpdateBar();
                Controls.Add(_updateBar);
                // Logo abaixo da barra de favoritos, acima da página (a página encolhe, não fica coberta).
                Controls.SetChildIndex(_updateBar, Controls.GetChildIndex(_favBar));
            }
            _updateText.Text = L.T("Atualização de segurança do motor pronta. Reabra o Akauan para usar (as abas voltam como estão).");
            ThemeUpdateBar();
            _updateBar.Visible = !_fullscreen;
            LayoutUpdateBar();
        }

        void ThemeUpdateBar()
        {
            if (_updateBar == null) return;
            _updateBar.BackColor = _theme.Dark ? Color.FromArgb(0x1f, 0x33, 0x4d) : Color.FromArgb(0xe8, 0xf1, 0xfd);
            _updateText.ForeColor = _theme.Text;
            foreach (var l in new[] { _updateNow, _updateLater })
            {
                l.LinkColor = l.ActiveLinkColor = l.VisitedLinkColor = _theme.Dark ? Color.FromArgb(0x8a, 0xb4, 0xf8) : Color.FromArgb(0x0b, 0x57, 0xd0);
                l.LinkBehavior = LinkBehavior.HoverUnderline;
            }
        }

        void LayoutUpdateBar()
        {
            if (_updateBar == null) return;
            int h = _updateBar.Height, gap = Dpi.S(this, 16);
            int x = _updateBar.Padding.Left;
            _updateText.Location = new Point(x, (h - _updateText.PreferredHeight) / 2);
            x = _updateText.Right + gap;
            _updateNow.Location = new Point(x, (h - _updateNow.PreferredHeight) / 2);
            _updateLater.Location = new Point(_updateNow.Right + gap, (h - _updateLater.PreferredHeight) / 2);
        }

        /// <summary>Guarda as abas, fecha e abre de novo (a nova janela já usa o motor atualizado).</summary>
        void RestartForEngine()
        {
            try
            {
                Directory.CreateDirectory(Paths.Root);
                File.WriteAllText(Paths.RestoreOnce, "1");
            }
            catch (Exception ex) { Log.Write("Reabrir: " + ex.Message); }
            foreach (var t in _tabs)
            {
                try { var pid = (int)(t.View?.CoreWebView2?.BrowserProcessId ?? 0); if (pid > 0) { BrowserPid = pid; break; } } catch { }
            }
            RestartRequested = true;
            Close();
        }

        void ShowAbout()
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            var pt = L.Culture;
            var info =
                Channel.Name + " " + v.ToString(3) + "\n" +
                L.T("Motor: Microsoft Edge WebView2 ") + (_env?.BrowserVersionString ?? "?") +
                (_pendingEngine != null ? L.T(" (versão ") + _pendingEngine + L.T(" instalada: reabra o Akauan para usar)") : L.T(" (atualizado sozinho pelo Windows, junto com o Edge)")) + "\n\n" +
                L.T("Listas de bloqueio: ") + _filters.DomainCount.ToString("N0", pt) + L.T(" domínios") +
                (_filters.LastUpdate > DateTime.MinValue ? L.T(", atualizadas em ") + _filters.LastUpdate.ToString("d", pt) : "") +
                (_filters.LastLoadInfo.Length > 0 ? " (" + _filters.LastLoadInfo + ")" : "") + "\n\n" +
                Startup.Summary() +
                L.T("Seus dados ficam em:\n") + Paths.Root;
            using (var f = new AboutForm(info, url => _ = NewTab(url, true, _active)))
                f.ShowDialog(this);
        }

        // ================================================================== Sessão

        void ScheduleSave() { _saveSession.Stop(); _saveSession.Start(); }
        void ScheduleConfigSave() { _saveConfig.Stop(); _saveConfig.Start(); }

        static Session LoadSession()
        {
            try
            {
                if (File.Exists(Paths.Session))
                    return Json.Read<Session>(File.ReadAllText(Paths.Session)) ?? new Session();
            }
            catch (Exception ex) { Log.Write("Sessão inválida: " + ex.Message); }
            return new Session();
        }

        void SaveSession()
        {
            if (_private) return; // abas anônimas nunca voltam ao reabrir o Akauan
            if (_quickParked) return; // fechada e esperando: a sessão já foi guardada ao fechar
            try
            {
                var s = new Session { Active = Math.Max(0, _tabs.IndexOf(_active)) };
                foreach (var t in _tabs)
                {
                    string url = t.Url;
                    try { url = t.View?.CoreWebView2?.Source ?? t.Url; } catch { }
                    s.Tabs.Add(new SessionTab { Url = url, Title = t.Title, Account = t.Account });
                }
                Directory.CreateDirectory(Paths.Root);
                // Troca atômica (queda de energia no meio não estraga a sessão), fora da thread da janela.
                SaveQueue.Write(Paths.Session, Json.Of(s));
            }
            catch (Exception ex) { Log.Write("Salvar sessão: " + ex.Message); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_private) { ClosingPrivate(e); return; }
            // Janela principal fechada com janelas anônimas abertas: ela só sai da tela (Private.cs).
            if (ParkInsteadOfClosing(e)) return;
            // Inicialização rápida: fechar esconde o Akauan, com o motor limpo e pronto (QuickPark.cs).
            if (QuickParkInsteadOfClosing(e)) return;
            // Akauan que só esperava escondido (inicialização rápida) e o Windows desligou: a sessão salva fica intacta.
            if (_shownOnce && !_quickParked)
            {
                if (_tabs.Count > 0) SaveSession();
                else { SaveQueue.Flush(); try { File.Delete(Paths.Session); } catch { } } // (gravação na fila não recria o arquivo)
            }
            if (_saveConfig.Enabled) _cfg.Save();
            if (!_private) CommitTitles(true); // títulos que ainda esperavam vão ao histórico antes do desligamento dele
            SaveQueue.Flush(); // sessão e configurações no disco antes de fechar
            PriceBook.Flush();
            StopCoverWatch();
            _suggest.HideList();
            _history.Shutdown();
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            base.OnFormClosing(e);
        }
    }
}
