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
    using Dict = Dictionary<string, object>;

    /// <summary>
    /// O lado visível das extensões: a ponte com o motor, o painel lateral, as janelas que elas abrem, o menu do botão
    /// direito e os atalhos. A lógica das funções do Chrome está em ExtApi.cs. Sem extensão instalada, nada disto existe:
    /// nem página escondida, nem aviso de aba.
    /// </summary>
    sealed partial class MainForm
    {
        /// <summary>Página do motor que não é aba: ponte, janelinha, painel, janela de extensão.</summary>
        sealed class ExtPage
        {
            public int Key = ++_auxKeys;
            public string Kind, ExtId;
            public int WindowId = ExtApi.MainWindow;
            public long Seq;
            public WebView2 View;
            public string Target;
            public Form Window;
            public int Scope;     // painel: a aba dona dele (0: geral)
            public string Path;
            static int _auxKeys = 500000000; // longe dos números das abas
        }

        ExtApi _extApi;
        readonly List<ExtPage> _extPages = new List<ExtPage>();
        ExtPage _bridge;
        Task _bridgeTask;
        int _bridgeFails, _extWindows = 1000;
        TaskCompletionSource<string> _bridgeDiag;
        long _prewarmTargetSeq = -1;
        string _prewarmTarget;
        readonly Timer _extSave = new Timer { Interval = 1500 };
        static string ExtStateFile => Path.Combine(Extensions.Root, "estado.json");
        static string BridgeFolder => Path.Combine(Paths.Root, "extensao-ponte");

        /// <summary>As extensões que o motor está rodando agora.</summary>
        bool ExtensionsLive => _extApi != null && _bridge != null;

        // ------------------------------------------------------------------ Ligar e desligar

        void InitExtApi()
        {
            if (_extApi != null || _private) return;
            _extApi = new ExtApi(new ExtShell(this));
            foreach (var r in Extensions.List) RegisterExtension(r);
            try { if (File.Exists(ExtStateFile)) _extApi.Load(File.ReadAllText(ExtStateFile)); } catch (Exception ex) { Log.Write("Estado das extensões: " + ex.Message); }
            _extSave.Tick += (s, e) => { _extSave.Stop(); SaveQueue.Write(ExtStateFile, _extApi.Save()); };
            Activated += (s, e) => _extApi?.WindowFocus(ExtApi.MainWindow);
            Deactivate += (s, e) => BeginInvoke((Action)(() =>
            {
                // Abrir a janelinha da própria extensão não conta como sair do Akauan.
                var now = ActiveForm;
                if (now == null) { if (_popup == null || _popup.IsDisposed) _extApi?.WindowFocus(-1); }
                else if (now is ExtensionWindow w) _extApi?.WindowFocus(w.WindowId);
            }));
        }

        void RegisterExtension(ExtRecord r) => _extApi?.Register(r.Id, r.Name, ExtPatch.ReadOriginal(Extensions.Folder(r.Id)), r.Granted);

        /// <summary>Primeira aba pronta: entra o que estava pendente e a ponte começa.</summary>
        async Task StartExtensionsAsync(CoreWebView2Profile profile)
        {
            if (_private || !EnvExtensions || profile == null) return;
            if (Extensions.List.Count == 0) { _pendingExtensionsDone = true; await RemoveBridgeAsync(profile); return; }
            InitExtApi();
            // O teste de compatibilidade ficou para trás (Akauan fechado com ele aberto): sai.
            var test = Extensions.Find(ExtPatch.TestId);
            if (test != null && !test.Pending) await RemoveExtensionAsync(test);
            if (Extensions.List.Count == 0) { _pendingExtensionsDone = true; return; }
            var bridge = EnsureBridgeAsync(profile);
            await AddPendingExtensionsAsync(profile);
            await bridge;
            OfferExtensionUpdate();
        }

        /// <summary>Sem extensão nenhuma, a ponte também sai do motor.</summary>
        async Task RemoveBridgeAsync(CoreWebView2Profile profile)
        {
            try
            {
                if (!Directory.Exists(BridgeFolder)) return;
                foreach (var x in await profile.GetBrowserExtensionsAsync()) if (x.Id == ExtPatch.BridgeId) await x.RemoveAsync();
                Directory.Delete(BridgeFolder, true);
            }
            catch (Exception ex) { Log.Write("Ponte das extensões: " + ex.Message); }
        }

        Task EnsureBridgeAsync(CoreWebView2Profile profile) =>
            _bridge != null ? Task.CompletedTask : _bridgeTask != null && !_bridgeTask.IsCompleted ? _bridgeTask : (_bridgeTask = OpenBridgeAsync(profile));

        async Task OpenBridgeAsync(CoreWebView2Profile profile)
        {
            ExtPage page = null;
            try
            {
                InitExtApi();
                bool wrote = ExtPatch.WriteBridge(BridgeFolder);
                var mine = (await profile.GetBrowserExtensionsAsync()).FirstOrDefault(x => x.Id == ExtPatch.BridgeId);
                if (mine == null || wrote || !mine.IsEnabled) mine = await profile.AddBrowserExtensionAsync(BridgeFolder);
                if (mine.Id != ExtPatch.BridgeId) Log.Write("Ponte das extensões: identificador inesperado " + mine.Id);
                var env = await _envTask;
                page = new ExtPage { Kind = "bridge", View = new WebView2 { Visible = false, Size = new Size(1, 1) }, Seq = ++_viewSeq };
                _content.Controls.Add(page.View);
                await page.View.EnsureCoreWebView2Async(env);
                if (IsDisposed || _quickParked) { DropPage(page); return; }
                _extPages.Add(page);
                var core = page.View.CoreWebView2;
                core.Settings.AreHostObjectsAllowed = false;
                core.WebMessageReceived += (s, e) =>
                {
                    try { if (e.Source.StartsWith(ExtPatch.BridgePage, StringComparison.Ordinal)) OnBridgeMessage(e.WebMessageAsJson); } catch (Exception ex) { Log.Write("Ponte das extensões: " + ex.Message); }
                };
                core.NavigationCompleted += async (s, e) => { if (_bridge == page) await CheckBridgeChannelAsync(core); };
                core.NavigationStarting += (s, e) => { if (!e.Uri.StartsWith(ExtPatch.BridgePage, StringComparison.Ordinal)) e.Cancel = true; };
                core.NewWindowRequested += (s, e) => e.Handled = true;
                core.DownloadStarting += (s, e) => OnBridgeDownload(e);
                core.ProcessFailed += (s, e) => BeginInvoke((Action)(() => BridgeDied(page)));
                _bridge = page;
                _bridgeByCdp = false;
                core.Navigate(ExtPatch.BridgePage);
            }
            catch (Exception ex)
            {
                Log.Write("Ponte das extensões: " + ex.Message);
                if (page != null) DropPage(page);
            }
        }

        /// <summary>
        /// Download pedido por uma extensão: vai para a pasta de downloads com o nome que ela deu. A ponte é uma página escondida,
        /// e a lista de downloads do motor apareceria nela: quem avisa é o Akauan.
        /// </summary>
        void OnBridgeDownload(CoreWebView2DownloadStartingEventArgs e)
        {
            try
            {
                e.Handled = true;
                var want = _bridgeName; _bridgeName = null;
                var path = e.ResultFilePath;
                if (!string.IsNullOrEmpty(want))
                {
                    foreach (var c in Path.GetInvalidFileNameChars()) want = want.Replace(c, '_');
                    want = want.Trim(' ', '.');
                    if (want.Length > 150) want = want.Substring(want.Length - 150);
                    var dir = Path.GetDirectoryName(path);
                    if (want.Length > 0)
                    {
                        path = Path.Combine(dir, want);
                        for (int i = 1; File.Exists(path) && i < 1000; i++) path = Path.Combine(dir, Path.GetFileNameWithoutExtension(want) + " (" + i + ")" + Path.GetExtension(want));
                        e.ResultFilePath = path;
                    }
                }
                var op = e.DownloadOperation;
                var name = Path.GetFileName(path);
                op.StateChanged += (s, x) =>
                {
                    if (op.State == CoreWebView2DownloadState.InProgress) return;
                    bool ok = op.State == CoreWebView2DownloadState.Completed;
                    ShowNotice((ok ? L.T("Baixado pela extensão: ") : L.T("A extensão não conseguiu baixar: ")) + name, 8);
                };
            }
            catch (Exception ex) { Log.Write("Download da extensão: " + ex.Message); }
        }
        string _bridgeName;

        bool _bridgeByCdp;

        /// <summary>
        /// A página da ponte tem o canal normal (chrome.webview)? Se o motor não o der a páginas de extensão, a conversa
        /// passa pelo protocolo do depurador.
        /// </summary>
        async Task CheckBridgeChannelAsync(CoreWebView2 core)
        {
            try
            {
                if (_bridgeByCdp || await core.ExecuteScriptAsync("typeof chrome.webview") != "\"undefined\"") return;
                _bridgeByCdp = true;
                Log.Write("Ponte das extensões: sem chrome.webview na página; usando o canal do depurador");
                core.GetDevToolsProtocolEventReceiver("Runtime.bindingCalled").DevToolsProtocolEventReceived += (s, e) =>
                {
                    var d = Json.S.DeserializeObject(e.ParameterObjectAsJson) as Dict;
                    if (ExtApi.Str(d, "name") == "akauanPonte") OnBridgeMessage(ExtApi.Str(d, "payload"));
                };
                await core.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
                await core.CallDevToolsProtocolMethodAsync("Runtime.addBinding", "{\"name\":\"akauanPonte\"}");
                core.Navigate(ExtPatch.BridgePage);
            }
            catch (Exception ex) { Log.Write("Ponte das extensões: " + ex.Message); }
        }

        void PostToBridge(string json)
        {
            try
            {
                var core = _bridge?.View?.CoreWebView2;
                if (core == null) return;
                if (_bridgeByCdp) _ = core.ExecuteScriptAsync("akauanReceber(" + json + ")"); else core.PostWebMessageAsJson(json);
            }
            catch (Exception ex) { Log.Write("Ponte das extensões: " + ex.Message); }
        }

        void BridgeDied(ExtPage page)
        {
            if (_bridge != page) return;
            DropBridge();
            if (++_bridgeFails > 3 || IsDisposed || _quickParked) return;
            Log.Write("Ponte das extensões: a página caiu; abrindo de novo");
            var profile = EngineProfile();
            if (profile != null) _ = EnsureBridgeAsync(profile);
        }

        void DropPage(ExtPage p)
        {
            _extPages.Remove(p);
            try { p.View.Parent?.Controls.Remove(p.View); p.View.Dispose(); } catch { }
        }

        void DropBridge() { var b = _bridge; _bridge = null; if (b != null) DropPage(b); }

        /// <summary>A janela vai esperar escondida (QuickPark.cs): tudo das extensões fecha, para o motor poder sair.</summary>
        void DropExtensionPages()
        {
            CloseSidePanels();
            try { _popup?.Close(); } catch { }
            foreach (var p in _extPages.Where(x => x.Window != null).ToList()) { try { p.Window.Close(); } catch { } }
            DropBridge();
            _pendingExtensionsDone = false; // a próxima aba abre a ponte de novo
            if (_extSave.Enabled) { _extSave.Stop(); SaveQueue.Write(ExtStateFile, _extApi.Save()); }
        }

        void OnBridgeMessage(string json)
        {
            if (json.StartsWith("{\"ready\"", StringComparison.Ordinal)) { Startup.Mark("ponte das extensões pronta"); return; }
            if (json.StartsWith("{\"diag\"", StringComparison.Ordinal))
            {
                var d = Json.S.DeserializeObject(json) as Dict;
                _bridgeDiag?.TrySetResult(ExtApi.Str(d, "diag"));
                return;
            }
            _ = _extApi.HandleAsync(json);
        }

        // ------------------------------------------------------------------ Avisos das abas

        /// <summary>Uma aba mudou (só vai adiante se alguma extensão quiser saber).</summary>
        void ExtTabChanged(BrowserTab t, params (string key, object value)[] what)
        {
            if (!ExtensionsLive || t.Account != null || !t.ExtAnnounced) return;
            _ = Guarded(_extApi.TabUpdatedAsync(t.ExtKey, what.ToDictionary(x => x.key, x => x.value)));
        }

        /// <summary>Aba com motor pronto: entra na conta das extensões.</summary>
        void ExtTabReady(BrowserTab t)
        {
            if (_private || t.Account != null) return;
            bool first = !t.ExtAnnounced;
            t.ExtAnnounced = true;
            var core = t.View?.CoreWebView2;
            if (core != null)
            {
                core.ContentLoading += (s, e) => ExtTabChanged(t, ("status", "loading"), ("url", core.Source));
                core.SourceChanged += (s, e) => { if (!e.IsNewDocument) ExtTabChanged(t, ("url", core.Source)); };
                core.IsDocumentPlayingAudioChanged += (s, e) => ExtTabChanged(t, ("audible", core.IsDocumentPlayingAudio));
                core.IsMutedChanged += (s, e) => ExtTabChanged(t, ("mutedInfo", new Dict { { "muted", core.IsMuted } }));
            }
            if (_extApi != null) _ = Guarded(LearnTargetAsync(t));
            if (first && ExtensionsLive) _ = Guarded(_extApi.TabCreatedAsync(t.ExtKey));
        }

        void ExtTabActivated(BrowserTab t)
        {
            if (!ExtensionsLive) return;
            RefreshExtensionLooks(null);
            if (t.Account == null) _ = Guarded(_extApi.TabActivatedAsync(t.ExtKey));
        }

        void ExtTabGone(BrowserTab t)
        {
            if (!ExtensionsLive || t.Account != null) return;
            _extApi.TabRemoved(t.ExtKey, ExtApi.MainWindow);
            // Aba do teste de compatibilidade fechada: a extensão de teste sai junto.
            if ((t.Url ?? "").StartsWith("chrome-extension://" + ExtPatch.TestId + "/", StringComparison.Ordinal) && !_quickParked)
            {
                var r = Extensions.Find(ExtPatch.TestId);
                if (r != null) _ = RemoveExtensionAsync(r);
            }
        }

        static async Task Guarded(Task t) { try { await t; } catch (Exception ex) { Log.Write("Extensões: " + ex.Message); } }

        // ------------------------------------------------------------------ Páginas do motor

        static async Task<string> TargetOf(CoreWebView2 core, long seq)
        {
            try
            {
                var ask = core.CallDevToolsProtocolMethodAsync("Target.getTargetInfo", "{}");
                if (await Task.WhenAny(ask, Task.Delay(1500)) == ask)
                {
                    var info = (Json.S.DeserializeObject(await ask) as Dict)?["targetInfo"] as Dict;
                    var id = ExtApi.Str(info, "targetId");
                    if (id.Length > 0) return id;
                }
            }
            catch (Exception ex) { Log.Write("Identidade da página: " + ex.Message); }
            return "ordem" + seq; // a ponte tenta pela ordem de criação ou pelo endereço
        }

        static async Task LearnTargetAsync(BrowserTab t)
        {
            var core = t.View?.CoreWebView2;
            if (core == null || t.ExtTarget != null) return;
            var id = await TargetOf(core, t.ViewSeq);
            try { if (t.View?.CoreWebView2 == core) t.ExtTarget = id; } catch { }
        }

        async Task<List<ExtView>> ExtViewsAsync()
        {
            _extPages.RemoveAll(p => p.View == null || p.View.IsDisposed);
            // Só páginas novas são perguntadas, e todas ao mesmo tempo.
            var asks = _tabs.Where(t => t.Account == null && t.ExtTarget == null && t.View?.CoreWebView2 != null).Select(LearnTargetAsync).ToList();
            asks.AddRange(_extPages.Where(p => p.Target == null && p.View.CoreWebView2 != null).Select(async p => p.Target = await TargetOf(p.View.CoreWebView2, p.Seq)));
            // O motor aquecido (próxima aba) também conta: com a identidade dele, a ponte não precisa adivinhar nada.
            var warm = _prewarm;
            if (warm?.CoreWebView2 != null && _prewarmTargetSeq != _prewarmSeq)
            {
                long seq = _prewarmTargetSeq = _prewarmSeq;
                _prewarmTarget = "ordem" + seq;
                asks.Add(new Func<Task>(async () => { var id = await TargetOf(warm.CoreWebView2, seq); if (_prewarmTargetSeq == seq) _prewarmTarget = id; })());
            }
            if (asks.Count > 0) await Task.WhenAll(asks);
            var list = new List<ExtView>();
            for (int i = 0; i < _tabs.Count; i++)
            {
                var t = _tabs[i];
                var core = t.View?.CoreWebView2;
                var v = new ExtView
                {
                    Key = t.ExtKey, Seq = t.ViewSeq, Target = core == null ? null : t.ExtTarget, Index = i, Active = t == _active, Url = t.Url ?? "", Title = t.Title ?? "",
                    Loading = t.Loading, Discarded = t.View == null && !t.Creating, Protected = t.Protected || _cfg.IsProtected(Url.Host(t.Url)), OtherAccount = t.Account != null, FavIcon = t.FaviconUri,
                    Width = t.View?.Width ?? _content.Width, Height = t.View?.Height ?? _content.Height,
                };
                try { if (core != null) { v.Url = core.Source; v.Audible = core.IsDocumentPlayingAudio; v.Muted = core.IsMuted; } } catch { }
                list.Add(v);
            }
            foreach (var p in _extPages)
            {
                var v = new ExtView { Key = p.Key, Kind = p.Kind, ExtId = p.ExtId, WindowId = p.WindowId, Seq = p.Seq, Target = p.Target, Active = p.Kind == "window", Width = p.View.Width, Height = p.View.Height };
                try { v.Url = p.View.CoreWebView2?.Source ?? ""; v.Title = p.View.CoreWebView2?.DocumentTitle ?? ""; v.Muted = p.View.CoreWebView2?.IsMuted == true; } catch { }
                list.Add(v);
            }
            // O motor aquecido também é uma "aba" para ele: entra só para a contagem da ponte fechar.
            if (_prewarm?.CoreWebView2 != null)
            {
                list.Add(new ExtView { Key = 900000000 + (int)_prewarmSeq, Kind = "warm", Seq = _prewarmSeq, Target = _prewarmTarget, Url = "about:blank" });
            }
            return list;
        }

        BrowserTab TabOf(int key) => _tabs.FirstOrDefault(t => t.ExtKey == key);
        WebView2 ViewOf(int key) => TabOf(key)?.View ?? _extPages.FirstOrDefault(p => p.Key == key)?.View;

        // ------------------------------------------------------------------ Botão na barra

        /// <summary>Contador, ícone, dica e estado dos botões, para a aba atual. ext null: todos.</summary>
        void RefreshExtensionLooks(string ext)
        {
            if (_extApi == null) return;
            foreach (var kv in _extButtons)
            {
                if (ext != null && kv.Key != ext) continue;
                var r = Extensions.Find(kv.Key);
                if (r != null) SetExtensionLook(kv.Value, r);
            }
        }

        static Color? CssColor(object o)
        {
            var s = (o as string ?? "").Trim();
            if (s.Length == 0) return null;
            var m = System.Text.RegularExpressions.Regex.Match(s, @"^rgba?\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)");
            try
            {
                if (m.Success)
                {
                    int P(int i) => Math.Max(0, Math.Min(255, (int)double.Parse(m.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture)));
                    return Color.FromArgb(P(1), P(2), P(3));
                }
                if (s.StartsWith("#") && (s.Length == 4 || s.Length == 5)) s = "#" + s[1] + s[1] + s[2] + s[2] + s[3] + s[3];
                if (s.StartsWith("#") && s.Length == 9) s = s.Substring(0, 7);
                return ColorTranslator.FromHtml(s);
            }
            catch { return null; }
        }

        void ClickExtension(ExtRecord r, IconButton anchor) => _ = Guarded(ClickExtensionAsync(r, anchor));

        async Task ClickExtensionAsync(ExtRecord r, IconButton anchor)
        {
            var (what, path) = await _extApi.ClickAsync(r.Id);
            if (what == "popup") ShowExtensionPopup(r, anchor, path);
            else if (what == "nada")
            {
                if (r.Options.Length > 0) OpenExtensionPage(r, r.Options);
                else ShowNotice("\"" + r.Name + L.T("\" não tem janela nem opções: ela age sozinha nas páginas."), 5);
            }
        }

        // ------------------------------------------------------------------ Menu do botão direito

        /// <summary>Itens das extensões no menu da página.</summary>
        void AddExtensionMenu(BrowserTab tab, CoreWebView2ContextMenuRequestedEventArgs e)
        {
            if (!ExtensionsLive || tab.Account != null || tab.Protected || _env == null) return;
            var c = e.ContextMenuTarget;
            var t = new ExtApi.MenuTarget
            {
                PageUrl = c.PageUri ?? "", FrameUrl = c.FrameUri ?? "", LinkUrl = c.HasLinkUri ? c.LinkUri : "", SrcUrl = c.HasSourceUri ? c.SourceUri : "",
                Selection = c.HasSelection ? c.SelectionText ?? "" : "", Editable = c.IsEditable, MainFrame = c.IsRequestedForMainFrame,
                Media = c.Kind == CoreWebView2ContextMenuTargetKind.Image ? "image" : c.Kind == CoreWebView2ContextMenuTargetKind.Video ? "video" : c.Kind == CoreWebView2ContextMenuTargetKind.Audio ? "audio" : "",
            };
            bool first = true;
            foreach (var s in _extApi.All.ToList())
            {
                var items = _extApi.MenuFor(s, t);
                if (items.Count == 0) continue;
                if (first) { e.MenuItems.Add(_env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator)); first = false; }
                // Um item só: direto no menu. Mais de um: um submenu com o nome da extensão, como no Chrome.
                if (items.Count == 1) { var it = PageMenuItem(s, items[0], t); if (it != null) e.MenuItems.Add(it); }
                else
                {
                    var sub = _env.CreateContextMenuItem(s.Name.Replace("&", "&&"), IconStream(s.Id), CoreWebView2ContextMenuItemKind.Submenu);
                    foreach (var x in items) { var it = PageMenuItem(s, x, t); if (it != null) sub.Children.Add(it); }
                    e.MenuItems.Add(sub);
                }
            }
        }

        CoreWebView2ContextMenuItem PageMenuItem(ExtState s, ExtMenuItem it, ExtApi.MenuTarget t)
        {
            if (it.Type == "separator") return _env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator);
            var kids = _extApi.MenuFor(s, t, it);
            var kind = kids.Count > 0 ? CoreWebView2ContextMenuItemKind.Submenu : it.Type == "checkbox" ? CoreWebView2ContextMenuItemKind.CheckBox :
                       it.Type == "radio" ? CoreWebView2ContextMenuItemKind.Radio : CoreWebView2ContextMenuItemKind.Command;
            var title = ExtApi.MenuTitle(it, t.Selection);
            var m = _env.CreateContextMenuItem(title.Length > 0 ? title : s.Name, it.Parent == null && kids.Count == 0 && kind == CoreWebView2ContextMenuItemKind.Command ? IconStream(s.Id) : null, kind);
            m.IsEnabled = it.Enabled;
            if (kind == CoreWebView2ContextMenuItemKind.CheckBox || kind == CoreWebView2ContextMenuItemKind.Radio) m.IsChecked = it.Checked;
            foreach (var k in kids) { var x = PageMenuItem(s, k, t); if (x != null) m.Children.Add(x); }
            if (kids.Count == 0) m.CustomItemSelected += (a, b) => BeginInvoke((Action)(() => _ = Guarded(_extApi.MenuClickAsync(s.Id, it, t))));
            return m;
        }

        /// <summary>Ícone da extensão para o menu do motor.</summary>
        Stream IconStream(string ext)
        {
            try
            {
                if (!_extButtons.TryGetValue(ext, out var b) || b.Picture == null) return null;
                var ms = new MemoryStream();
                using (var bmp = new Bitmap(b.Picture, 16, 16)) bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                ms.Position = 0;
                return ms;
            }
            catch { return null; }
        }

        /// <summary>Itens que a extensão põe no menu do próprio botão.</summary>
        void AddButtonMenuItems(ExtRecord r, ToolStripItemCollection to)
        {
            var s = _extApi?.Find(r.Id);
            if (s == null || !ExtensionsLive) return;
            var t = new ExtApi.MenuTarget { OnButton = true, PageUrl = _active?.Url ?? "" };
            void Fill(ToolStripItemCollection list, ExtMenuItem parent)
            {
                foreach (var it in _extApi.MenuFor(s, t, parent))
                {
                    if (it.Type == "separator") { list.Add(new ToolStripSeparator()); continue; }
                    var x = it;
                    var m = new ToolStripMenuItem(ExtApi.MenuTitle(it, "").Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&&")) { ForeColor = _theme.Text, Enabled = it.Enabled, Checked = it.Checked };
                    Fill(m.DropDownItems, it);
                    if (m.DropDownItems.Count == 0) m.Click += (a, b) => _ = Guarded(_extApi.MenuClickAsync(s.Id, x, t));
                    list.Add(m);
                }
            }
            Fill(to, null);
            if (to.Count > 0) to.Add(new ToolStripSeparator());
        }

        // ------------------------------------------------------------------ Atalhos

        /// <summary>Combinação de teclas pedida por uma extensão. As do Akauan têm preferência.</summary>
        bool ExtensionShortcut(Keys k)
        {
            if (!ExtensionsLive || (k & (Keys.Control | Keys.Alt)) == 0) return false;
            var key = k & Keys.KeyCode;
            string name = key >= Keys.D0 && key <= Keys.D9 ? ((char)('0' + (key - Keys.D0))).ToString() : key == Keys.Oemcomma ? "Comma" : key == Keys.OemPeriod ? "Period" :
                          key == Keys.Prior ? "PageUp" : key == Keys.Next ? "PageDown" : key.ToString();
            var combo = ((k & Keys.Control) != 0 ? "Ctrl+" : "") + ((k & Keys.Alt) != 0 ? "Alt+" : "") + ((k & Keys.Shift) != 0 ? "Shift+" : "") + name;
            var (ext, command) = _extApi.Shortcut(combo);
            var r = ext == null ? null : Extensions.Find(ext);
            if (r == null) return false;
            if (command == "_execute_action" || command == "_execute_browser_action") ClickExtension(r, _extButtons.TryGetValue(ext, out var b) ? b : _extButton);
            else if (command == "_execute_side_panel") _extApi.TogglePanel(ext, _active?.ExtKey ?? 0);
            else _ = Guarded(_extApi.CommandAsync(ext, command));
            return true;
        }

        // ------------------------------------------------------------------ Painel lateral

        Panel _sideBox, _sideHead;
        Splitter _sideSplit;
        Label _sideTitle;
        ExtPage _side;                                             // o painel à vista
        readonly List<ExtPage> _sidePages = new List<ExtPage>();   // todos os abertos (cada aba pode ter o seu)

        void BuildSidePanel()
        {
            if (_sideBox != null) return;
            _sideBox = new Panel { Dock = DockStyle.Right, Width = Math.Min(Dpi.S(this, 400), Math.Max(Dpi.S(this, 240), ClientSize.Width / 2)), Visible = false };
            _sideHead = new Panel { Dock = DockStyle.Top, Height = Dpi.S(this, 34) };
            _sideTitle = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false, Font = Fonts.Get("Segoe UI", 9.5f, FontStyle.Bold), Padding = new Padding(Dpi.S(this, 8), 0, 0, 0) };
            var close = new IconButton("\uE8BB", L.T("Fechar o painel"), _tip) { Dock = DockStyle.Right, Width = Dpi.S(this, 36), Theme = _theme };
            close.Click += (s, e) => { if (_side != null) _extApi.ClosePanel(_side.ExtId, _side.Scope, _active?.ExtKey ?? 0); };
            _sideHead.Controls.Add(_sideTitle);
            _sideHead.Controls.Add(close);
            _sideBox.Controls.Add(_sideHead);
            _sideSplit = new Splitter { Dock = DockStyle.Right, Width = Dpi.S(this, 5), MinSize = Dpi.S(this, 240), MinExtra = Dpi.S(this, 300), Visible = false };
            Controls.Add(_sideSplit);
            Controls.Add(_sideBox);
            // Encaixe: a página ocupa o que sobra; a divisória e o painel ficam entre ela e as barras de cima.
            Controls.SetChildIndex(_sideSplit, 1);
            Controls.SetChildIndex(_sideBox, 2);
            ThemeSidePanel();
        }

        void ShowSidePanel(string ext, int scope, string path)
        {
            if (ext == null)
            {
                if (_side == null) return;
                _side = null;
                SyncSidePanel();
                return;
            }
            if (_env == null) return;
            BuildSidePanel();
            var page = _sidePages.FirstOrDefault(p => p.ExtId == ext && p.Scope == scope);
            if (page == null)
            {
                page = new ExtPage { Kind = "panel", ExtId = ext, Scope = scope, Path = path, View = new WebView2 { Dock = DockStyle.Fill, Visible = false, DefaultBackgroundColor = _theme.Dark ? Color.FromArgb(0x20, 0x20, 0x20) : Color.White }, Seq = ++_viewSeq };
                _sidePages.Add(page);
                _sideBox.Controls.Add(page.View);
                page.View.BringToFront(); // o último do encaixe: fica abaixo do título, não por baixo dele
                _ = Guarded(StartSidePageAsync(page));
            }
            else if (page.Path != path)
            {
                page.Path = path;
                page.View.CoreWebView2?.Navigate(SideUrl(page));
            }
            _side = page;
            _sideTitle.Text = Extensions.Find(ext)?.Name ?? "";
            SyncSidePanel();
        }

        static string SideUrl(ExtPage p) => "chrome-extension://" + p.ExtId + "/" + p.Path.TrimStart('/');

        async Task StartSidePageAsync(ExtPage page)
        {
            await page.View.EnsureCoreWebView2Async(_env);
            if (!_sidePages.Contains(page)) { DropPage(page); return; } // fechado enquanto abria
            _extPages.Add(page);
            HookExtensionPage(page.View.CoreWebView2, () => { if (_sidePages.Contains(page)) _extApi.ClosePanel(page.ExtId, page.Scope, _active?.ExtKey ?? 0); });
            page.View.CoreWebView2.Navigate(SideUrl(page));
        }

        void ThemeSidePanel()
        {
            if (_sideBox == null) return;
            _sideBox.BackColor = _sideHead.BackColor = _theme.Toolbar;
            _sideSplit.BackColor = _theme.Border;
            _sideTitle.ForeColor = _theme.Text;
            foreach (var b in _sideHead.Controls.OfType<IconButton>()) { b.Theme = _theme; b.BackColor = _theme.Toolbar; b.Invalidate(); }
        }

        void DisposeSidePage(string ext, int scope)
        {
            foreach (var p in _sidePages.Where(x => x.ExtId == ext && x.Scope == scope).ToList())
            {
                _sidePages.Remove(p);
                if (_side == p) _side = null;
                DropPage(p);
            }
            SyncSidePanel();
        }

        void CloseSidePanels()
        {
            foreach (var p in _sidePages.ToList()) { _sidePages.Remove(p); DropPage(p); }
            _side = null;
            if (_extApi != null) foreach (var s in _extApi.All) s.PanelOpen.Clear();
            SyncSidePanel();
        }

        /// <summary>Só o painel da aba atual aparece. Em tela cheia ou com a janela minimizada, nenhum desenha.</summary>
        void SyncSidePanel()
        {
            if (_sideBox == null) return;
            bool on = _side != null && !_fullscreen;
            if (_sideBox.Visible != on) _sideBox.Visible = _sideSplit.Visible = on;
            foreach (var p in _sidePages) { bool v = p == _side && on && !_minimized; if (p.View.Visible != v) p.View.Visible = v; }
        }

        /// <summary>O que uma página de extensão pode abrir numa aba: sites e páginas de extensão. Arquivos do computador e telas do motor, não.</summary>
        internal static bool ExtLink(string u) => Url.IsWeb(u) || u == "about:blank" || (u ?? "").StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase);

        /// <summary>Links e janelas abertos por uma página de extensão vão para abas do Akauan.</summary>
        void HookExtensionPage(CoreWebView2 core, Action close)
        {
            core.Settings.AreHostObjectsAllowed = false;
            core.NewWindowRequested += (s, e) => { e.Handled = true; var u = e.Uri; if (ExtLink(u)) BeginInvoke((Action)(() => _ = NewTab(u, true, _active))); };
            core.WindowCloseRequested += (s, e) => BeginInvoke(close);
        }

        // ------------------------------------------------------------------ Permissões

        /// <summary>O que a extensão vai poder fazer, em palavras (para a pergunta antes de instalar).</summary>
        static string DescribeAccess(Dict manifest)
        {
            var perms = new HashSet<string>(ExtApi.Strings(ExtApi.Get(manifest, "permissions")));
            var hosts = ExtApi.Strings(ExtApi.Get(manifest, "host_permissions"));
            foreach (var cs in ExtApi.Items(ExtApi.Get(manifest, "content_scripts")).OfType<Dict>()) hosts.AddRange(ExtApi.Strings(ExtApi.Get(cs, "matches")));
            return DescribeAccess(perms, hosts);
        }

        static string DescribeAccess(ICollection<string> perms, List<string> hosts)
        {
            var lines = new List<string>();
            bool wide = false;
            if (wide = hosts.Any(h => h == "<all_urls>" || h.StartsWith("*://*/") || h.StartsWith("https://*/") || h.StartsWith("http://*/"))) lines.Add(L.T("Ler e alterar tudo em todos os sites que você visita"));
            else if (hosts.Count > 0)
            {
                var names = hosts.Select(h => System.Text.RegularExpressions.Regex.Replace(h, @"^[^:]+://(\*\.)?([^/]*).*$", "$2")).Where(h => h.Length > 0).Distinct().ToList();
                lines.Add(L.T("Ler e alterar seus dados em: ") + string.Join(", ", names.Take(6)) + (names.Count > 6 ? "…" : ""));
            }
            // (O motor dá mais que isso a ela, e quem segura é o Akauan. Funciona com extensão comum; uma feita de propósito para enganá-lo alcança as funções do motor por um quadro com um arquivo qualquer dela, sem o tradutor, e passa.)
            if (perms.Contains("activeTab") && !wide) lines.Add(L.T("Ler e alterar a página em que você clicar no botão dela") +
                (perms.Contains("scripting") ? L.T(" (parte desse limite quem garante é o Akauan, não o motor: instale só de quem você confia)") : ""));
            if (perms.Contains("tabs") || perms.Contains("webNavigation")) lines.Add(L.T("Ver os sites que você abre"));
            if (perms.Contains("cookies")) lines.Add(L.T("Ler e alterar os cookies desses sites"));
            if (perms.Contains("debugger")) lines.Add(L.T("Controlar as páginas por completo"));
            if (perms.Contains("userScripts")) lines.Add(L.T("Rodar, nos sites, os scripts que você instalar nela (instale só scripts de confiança: eles alcançam o que a extensão guarda)"));
            if (perms.Contains("proxy")) lines.Add(L.T("Mudar por onde a sua conexão passa"));
            if (perms.Contains("clipboardRead")) lines.Add(L.T("Ler o que você copiou"));
            if (perms.Contains("downloads")) lines.Add(L.T("Gerenciar seus downloads"));
            if (perms.Contains("declarativeNetRequest")) lines.Add(L.T("Bloquear conteúdo nas páginas"));
            if (perms.Contains("history")) lines.Add(L.T("Ler e alterar o histórico"));
            if (perms.Contains("nativeMessaging")) lines.Add(L.T("Conversar com programas do computador"));
            return lines.Count == 0 ? L.T("Nenhuma permissão especial.") : "• " + string.Join("\n• ", lines);
        }

        // ------------------------------------------------------------------ Teste de compatibilidade

        /// <summary>Instala a extensão de teste do próprio Akauan e abre o relatório dela.</summary>
        async Task TestExtensionsAsync()
        {
            var profile = EngineProfile();
            if (profile == null) { ShowNotice(L.T("Abra uma página e tente de novo."), 5); return; }
            var old = Extensions.Find(ExtPatch.TestId);
            if (old != null && EnvExtensions) await RemoveExtensionAsync(old);
            try
            {
                var folder = Extensions.Folder(ExtPatch.TestId);
                ExtPatch.WriteTest(folder);
                var rec = Extensions.FromFolder(folder, ExtPatch.TestId, "akauan");
                await FinishInstallAsync(rec, false);
                if (Extensions.Find(ExtPatch.TestId)?.Pending == false) OpenExtensionPage(rec, "teste.html");
            }
            catch (Exception ex) { Log.Write("Teste de extensões: " + ex); ShowNotice(L.T("Não deu para instalar: ") + Plain(ex) + ".", 10); }
        }

        async Task<string> ExtensionsDiag()
        {
            if (_extApi == null) return null;
            var sb = new System.Text.StringBuilder();
            string how = null;
            if (_bridge?.View?.CoreWebView2 != null)
            {
                _bridgeDiag = new TaskCompletionSource<string>();
                var views = (await ExtViewsAsync()).Where(v => !v.OtherAccount).Select(v => (object)new Dict { { "k", v.Key }, { "t", v.Target }, { "s", v.Seq }, { "u", v.Url } }).ToList();
                PostToBridge(Json.Of(new Dict { { "c", "diag" }, { "v", views } }));
                if (await Task.WhenAny(_bridgeDiag.Task, Task.Delay(2500)) == _bridgeDiag.Task) how = await _bridgeDiag.Task;
            }
            sb.Append(L.T("Ponte das extensões: ") + (_bridge == null ? L.T("fechada") : how == null ? L.T("não respondeu") : L.T("funcionando · abas reconhecidas por: ") + how + (_bridgeByCdp ? L.T(" · canal do depurador") : "")));
            foreach (var s in _extApi.All)
                sb.Append("\n  " + s.Name + L.T(" · pedidos: ") + s.Calls + L.T(" · menus: ") + s.Menus.Count + L.T(" · eventos: ") + s.Listens.Count +
                          (s.Missing.Count > 0 ? L.T(" · funções que o motor não tem: ") + string.Join(", ", s.Missing) : "") + (s.LastError.Length > 0 ? L.T(" · último erro: ") + s.LastError : ""));
            return sb.ToString();
        }

        // ------------------------------------------------------------------ O que a lógica pede à janela

        sealed class ExtShell : IExtShell
        {
            readonly MainForm _m;
            public ExtShell(MainForm m) { _m = m; }

            public Task<List<ExtView>> ViewsAsync() => _m.ExtViewsAsync();

            public async Task<int> CreateTabAsync(string url, bool active, int index, int opener)
            {
                var from = _m.TabOf(opener);
                var t = new BrowserTab { Url = url, Title = "" };
                int i = index >= 0 ? index : from != null ? _m._tabs.IndexOf(from) + 1 : _m._tabs.Count;
                _m._tabs.Insert(Math.Max(0, Math.Min(i, _m._tabs.Count)), t);
                _m._strip.Invalidate();
                if (active) await _m.Activate(t); else await _m.EnsureView(t, true);
                return t.ExtKey;
            }

            public Task NavigateAsync(int key, string url)
            {
                var t = _m.TabOf(key);
                if (t != null) _m.Navigate(t, url); else _m.ViewOf(key)?.CoreWebView2?.Navigate(url);
                return Task.CompletedTask;
            }

            public void Activate(int key) { var t = _m.TabOf(key); if (t != null) _ = _m.Activate(t); }
            public void CloseTab(int key) { var t = _m.TabOf(key); if (t != null) _m.BeginInvoke((Action)(() => _m.CloseTab(t))); }

            public void MoveTab(int key, int index)
            {
                var t = _m.TabOf(key);
                if (t == null) return;
                _m._tabs.Remove(t);
                _m._tabs.Insert(Math.Max(0, Math.Min(index, _m._tabs.Count)), t);
                _m._strip.Invalidate();
                _m.ScheduleSave();
            }

            public void Mute(int key, bool on) { var c = _m.ViewOf(key)?.CoreWebView2; if (c != null) c.IsMuted = on; }

            public void Reload(int key, bool hard)
            {
                var t = _m.TabOf(key);
                if (t != null && t.View == null) { _ = _m.EnsureView(t, true); return; }
                var c = _m.ViewOf(key)?.CoreWebView2;
                if (c == null) return;
                if (hard) _ = Guarded(c.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}")); else c.Reload();
            }

            public void Go(int key, bool back) { var c = _m.ViewOf(key)?.CoreWebView2; if (c == null) return; if (back) c.GoBack(); else c.GoForward(); }

            public double Zoom(int key, double? set)
            {
                var v = _m.ViewOf(key);
                if (v == null) return 1;
                if (set != null) v.ZoomFactor = set.Value <= 0 ? 1 : Math.Max(0.25, Math.Min(5, set.Value));
                return Math.Round(v.ZoomFactor, 3);
            }

            public void Discard(int key) { var t = _m.TabOf(key); if (t != null && !_m.OnScreen(t) && !PlayingAudio(t)) _m.Discard(t); }

            public async Task<string> CaptureAsync(int key, bool png)
            {
                var c = _m.ViewOf(key)?.CoreWebView2;
                if (c == null) return null;
                using (var ms = new MemoryStream())
                {
                    await c.CapturePreviewAsync(png ? CoreWebView2CapturePreviewImageFormat.Png : CoreWebView2CapturePreviewImageFormat.Jpeg, ms);
                    return "data:image/" + (png ? "png" : "jpeg") + ";base64," + Convert.ToBase64String(ms.ToArray());
                }
            }

            Form WindowOf(int id) => id == ExtApi.MainWindow ? _m : _m._extPages.FirstOrDefault(p => p.WindowId == id && p.Window != null)?.Window;

            public Dict WindowInfo(int id)
            {
                var f = WindowOf(id);
                if (f == null) return null;
                var b = f.WindowState == FormWindowState.Minimized ? f.RestoreBounds : f.Bounds;
                var on = ActiveForm;
                // As extensões medem em pontos da página; a janela, em pontos da tela.
                double k = Dpi.F(_m, 1);
                int P(int v) => (int)Math.Round(v / k);
                return new Dict
                {
                    { "left", P(b.X) }, { "top", P(b.Y) }, { "width", P(b.Width) }, { "height", P(b.Height) }, { "focused", on == f || (f == _m && on is ExtensionPopup) },
                    { "state", f == _m && _m._fullscreen ? "fullscreen" : f.WindowState == FormWindowState.Maximized ? "maximized" : f.WindowState == FormWindowState.Minimized ? "minimized" : "normal" },
                };
            }

            public async Task<int> CreateWindowAsync(string ext, string url, int? left, int? top, int? width, int? height)
            {
                var w = new ExtensionWindow(++_m._extWindows, _m.Icon, _m._theme);
                w.Size = new Size(Dpi.S(_m, Math.Max(200, Math.Min(width ?? 480, 4000))), Dpi.S(_m, Math.Max(150, Math.Min(height ?? 640, 3000))));
                var area = Screen.FromControl(_m).WorkingArea;
                var at = new Point(left != null ? Dpi.S(_m, left.Value) : _m.Left + (_m.Width - w.Width) / 2, top != null ? Dpi.S(_m, top.Value) : _m.Top + (_m.Height - w.Height) / 2);
                // Nunca fora da tela (uma janela invisível seguraria a extensão).
                if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(at.X + 20, at.Y, Math.Max(40, w.Width - 40), 40)))) at = new Point(area.X + 60, area.Y + 60);
                w.StartPosition = FormStartPosition.Manual;
                w.Location = at;
                var page = new ExtPage { Kind = "window", ExtId = ext, WindowId = w.WindowId, View = w.View, Window = w, Seq = ++_viewSeq };
                w.FormClosed += (s, e) => { _m._extPages.Remove(page); _m._extApi?.TabRemoved(page.Key, page.WindowId); };
                w.Show(_m);
                await w.View.EnsureCoreWebView2Async(_m._env);
                _m._extPages.Add(page);
                w.Hook();
                _m.HookExtensionPage(w.View.CoreWebView2, () => w.Close());
                w.View.CoreWebView2.Navigate(url);
                _m._extApi.WindowCreated(w.WindowId);
                return page.Key;
            }

            public void UpdateWindow(int id, bool? focused, string state, int? left, int? top, int? width, int? height, bool attention)
            {
                var f = WindowOf(id);
                if (f == null) return;
                if (f != _m)
                {
                    if (state == "minimized") f.WindowState = FormWindowState.Minimized;
                    else if (state == "maximized") f.WindowState = FormWindowState.Maximized;
                    else if (state == "normal") f.WindowState = FormWindowState.Normal;
                    if (left != null || top != null || width != null || height != null)
                        f.SetBounds(left != null ? Dpi.S(_m, left.Value) : f.Left, top != null ? Dpi.S(_m, top.Value) : f.Top,
                            width != null ? Dpi.S(_m, Math.Max(200, width.Value)) : f.Width, height != null ? Dpi.S(_m, Math.Max(150, height.Value)) : f.Height);
                }
                if (focused == true) { if (f.WindowState == FormWindowState.Minimized) f.WindowState = f == _m ? _m._lastState : FormWindowState.Normal; f.Activate(); }
            }

            public void CloseWindow(int id) { var f = WindowOf(id); if (f != null && f != _m) f.BeginInvoke((Action)f.Close); }

            public void ActionChanged(string ext) => _m.RefreshExtensionLooks(ext);

            public void OpenPopup(string ext)
            {
                var r = Extensions.Find(ext);
                if (r != null) _m.ClickExtension(r, _m._extButtons.TryGetValue(ext, out var b) ? b : _m._extButton);
            }

            public void OpenOptions(string ext) { var r = Extensions.Find(ext); if (r != null) _m.OpenExtensionPage(r, r.Options); }
            public void ShowPanel(string ext, int scope, string path) => _m.ShowSidePanel(ext, scope, path);
            public void DisposePanel(string ext, int scope) => _m.DisposeSidePage(ext, scope);

            public List<Dict> Displays()
            {
                double k = Dpi.F(_m, 1);
                Dict R(Rectangle r) => new Dict { { "left", (int)(r.X / k) }, { "top", (int)(r.Y / k) }, { "width", (int)(r.Width / k) }, { "height", (int)(r.Height / k) } };
                return Screen.AllScreens.Select(x => new Dict
                {
                    { "id", x.DeviceName }, { "name", x.DeviceName }, { "isPrimary", x.Primary }, { "isEnabled", true }, { "isInternal", x.Primary }, { "rotation", 0 },
                    { "deviceScaleFactor", k }, { "dpiX", 96 * k }, { "dpiY", 96 * k }, { "displayZoomFactor", 1 }, { "bounds", R(x.Bounds) }, { "workArea", R(x.WorkingArea) },
                }).ToList();
            }

            string _noticeExt, _noticeId;
            public void Notify(string ext, string id, string title, string message, string[] buttons, bool stay)
            {
                var name = Extensions.Find(ext)?.Name ?? "";
                string One(string s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s+", " ").Trim();
                var text = One(name) + ": " + string.Join(". ", new[] { One(title), One(message) }.Where(x => x.Length > 0));
                if (text.Length > 220) text = text.Substring(0, 220) + "…";
                var links = new List<(string, Action)>();
                for (int i = 0; i < buttons.Length && i < 2; i++) { int k = i; links.Add((buttons[i], () => _m._extApi.NoticeEvent(ext, id, "button", k))); }
                if (_m._extApi.Find(ext)?.Listens.Contains("notify.onClicked") == true) links.Add((L.T("Abrir"), () => _m._extApi.NoticeEvent(ext, id, "click")));
                _noticeExt = ext; _noticeId = id;
                _m.ShowNotice(text, stay ? 0 : 10, links.ToArray());
            }

            public void ClearNotice(string ext, string id) { if (_noticeExt == ext && _noticeId == id && _m._notice != null) _m._notice.Visible = false; }

            public async Task<string> AuthAsync(string ext, string url, bool interactive)
            {
                var back = "https://" + ext + ".chromiumapp.org/";
                var done = new TaskCompletionSource<string>();
                using (var w = new ExtensionWindow(0, _m.Icon, _m._theme) { Size = new Size(Dpi.S(_m, 520), Dpi.S(_m, 680)), StartPosition = FormStartPosition.CenterParent })
                {
                    w.FormClosed += (s, e) => done.TrySetResult(null);
                    if (interactive) w.Show(_m); else { var h = w.Handle; w.View.CreateControl(); }
                    await w.View.EnsureCoreWebView2Async(_m._env);
                    w.Hook();
                    var core = w.View.CoreWebView2;
                    core.Settings.AreHostObjectsAllowed = false;
                    core.NavigationStarting += (s, e) => { if (e.Uri.StartsWith(back, StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; done.TrySetResult(e.Uri); } };
                    core.NewWindowRequested += (s, e) => { e.Handled = true; if (Url.IsWeb(e.Uri)) core.Navigate(e.Uri); };
                    core.Navigate(url);
                    if (!interactive) _ = Task.Delay(8000).ContinueWith(_ => done.TrySetResult(null));
                    var r = await done.Task;
                    if (!w.IsDisposed) w.Close();
                    return r;
                }
            }

            public async Task<bool> AskPermissionsAsync(string ext, List<string> permissions, List<string> origins)
            {
                var r = Extensions.Find(ext);
                if (r == null) return false;
                if (permissions.Count == 0 && origins.Count == 0) return true;
                var pick = MessageBox.Show(_m, "\"" + r.Name + L.T("\" pede mais acesso:") + "\n\n" + DescribeAccess(permissions, origins) + "\n\n" + L.T("Permitir? Vale depois de reabrir o Akauan."),
                    L.T("Extensões"), MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (pick != DialogResult.Yes) return false;
                foreach (var x in permissions.Concat(origins)) if (!r.Granted.Contains(x)) r.Granted.Add(x);
                r.PatchVersion = 0; // o ajuste é refeito na próxima abertura, já com o acesso novo
                Extensions.Save();
                _m.ShowNotice(L.T("Acesso concedido a \"") + r.Name + L.T("\". Vale ao reabrir o Akauan."), 0, (L.T("Reabrir agora"), _m.RestartForEngine));
                await Task.CompletedTask;
                return false; // agora, o motor ainda não deu o acesso
            }

            public void Search(string text, bool newTab)
            {
                var u = _m._cfg.SearchUrl(text);
                if (newTab || _m._active == null) _ = _m.NewTab(u, true, _m._active); else _m.Navigate(_m._active, u);
            }

            public void Download(string url, string filename)
            {
                var name = (filename ?? "").Split('/', '\\').Last();
                _m._bridgeName = name;
                _m.PostToBridge(Json.Of(new Dict { { "c", "download" }, { "url", url }, { "name", name } }));
            }

            public string Folder(string ext) => Extensions.Folder(ext);
            public bool Verbose => Channel.Test;
            public void SaveSoon() { _m._extSave.Stop(); _m._extSave.Start(); }
            public void Post(string json) => _m.PostToBridge(json);
            public void Log(string text) => Pluma.Log.Write(text);
        }
    }

    /// <summary>Janela à parte aberta por uma extensão (chrome.windows.create) ou o login dela.</summary>
    sealed class ExtensionWindow : Form
    {
        public readonly int WindowId;
        public readonly WebView2 View = new WebView2 { Dock = DockStyle.Fill };

        public ExtensionWindow(int id, Icon icon, Theme theme)
        {
            WindowId = id;
            Icon = icon;
            Text = L.T("Akauan");
            ShowInTaskbar = true;
            BackColor = theme.Dark ? Color.FromArgb(0x20, 0x20, 0x20) : Color.White;
            HandleCreated += (s, e) => Native.SetDarkTitleBar(Handle, theme.Dark);
            Controls.Add(View);
        }

        /// <summary>O título mostra de que site é a página: uma janela sem barra de endereço não pode se passar por outra.</summary>
        public void Hook()
        {
            var core = View.CoreWebView2;
            void Title()
            {
                try { var h = Url.IsWeb(core.Source) ? Url.Host(core.Source) : ""; Text = (h.Length > 0 ? h + " · " : "") + core.DocumentTitle; } catch { }
            }
            core.DocumentTitleChanged += (s, e) => Title();
            core.SourceChanged += (s, e) => Title();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) View.Dispose();
            base.Dispose(disposing);
        }
    }
}
