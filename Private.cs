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
using Microsoft.Win32;

namespace Pluma
{
    /// <summary>
    /// Janela anônima (Ctrl+Shift+N), como no Chrome e no Edge. É uma janela do Akauan como as outras, com o mesmo
    /// motor, as mesmas listas de bloqueio e os mesmos favoritos, mas as abas usam o perfil anônimo do motor: cookies,
    /// logins, cache e dados dos sites ficam só na memória e somem quando a última janela anônima fecha. O Akauan também
    /// não anota nada dela: nem histórico, nem sessão, nem ícones de sites, nem preços, nem idade de lojas, nem
    /// oferta de guardar senha ou cartão. Downloads e favoritos que você criar continuam salvos (você pediu para guardar).
    /// Bloqueio de anúncios: o Akauan filtra os pedidos até o motor passar no teste também no perfil anônimo (Accounts.cs);
    /// passando, o motor assume, com as regras da extensão do perfil principal.
    /// </summary>
    partial class MainForm
    {
        readonly bool _private;
        readonly MainForm _root;                                  // a janela principal (ela mesma, se for a principal)
        static readonly List<MainForm> PrivateWindows = new List<MainForm>();
        Action _onFavsChanged, _onFiltersChanged;                 // para a anônima sair dos avisos ao fechar
        bool _parked, _reallyClose;                               // principal fora da tela esperando as anônimas

        /// <summary>
        /// Grava num arquivo ao lado e troca de uma vez (File.Replace): se a energia cair no meio, fica o arquivo antigo
        /// inteiro, nunca um pela metade.
        /// </summary>
        internal static void WriteAtomic(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new System.Text.UTF8Encoding(false));
            if (!File.Exists(path)) { File.Move(tmp, path); return; }
            try { File.Replace(tmp, path, null); }
            catch (IOException) { File.Copy(tmp, path, true); File.Delete(tmp); } // (antivírus segurando o arquivo)
        }

        /// <summary>A principal e as anônimas abertas.</summary>
        IEnumerable<MainForm> AllWindows()
        {
            if (!_root.IsDisposed) yield return _root;
            foreach (var w in PrivateWindows.ToList()) if (!w.IsDisposed) yield return w;
        }

        /// <summary>
        /// Abre uma janela anônima nova. Com <paramref name="reuse"/> (link aberto pelo botão direito), o link vai para
        /// uma aba da janela anônima que já estiver aberta, como no Chrome.
        /// </summary>
        void OpenPrivateWindow(string url = null, bool reuse = false)
        {
            var root = _root;
            if (root.IsDisposed || root._reallyClose || RestartRequested) return;
            if (reuse)
            {
                var w = PrivateWindows.LastOrDefault(x => !x.IsDisposed && x._shownOnce);
                if (w != null) { w.BringUp(); _ = w.NewTab(url, true, w._active); return; }
            }
            MainForm f;
            try { f = new MainForm(new string[0], root._cfg, root._envTask, false, root); }
            catch (Exception ex) { Log.Write("Janela anônima: " + ex); return; }
            if (!string.IsNullOrEmpty(url)) f._startupUrls.Add(url);
            PrivateWindows.Add(f);
            f.FormClosed += (s, e) => root.PrivateClosed(f);
            // Janela de onde veio não maximizada: a anônima nasce do mesmo tamanho, um pouco deslocada.
            if (Visible && WindowState == FormWindowState.Normal)
            {
                f.WindowState = FormWindowState.Normal;
                f.StartPosition = FormStartPosition.Manual;
                var area = Screen.FromControl(this).WorkingArea;
                int d = Dpi.S(this, 28);
                f.Bounds = new Rectangle(Math.Min(Left + d, Math.Max(area.Left, area.Right - Width)),
                                         Math.Min(Top + d, Math.Max(area.Top, area.Bottom - Height)), Width, Height);
            }
            f.Show();
            f.Activate();
        }

        /// <summary>Abertura da janela anônima: uma aba nova (ou o link pedido) e o aviso do que fica e do que some.</summary>
        async Task ShowPrivateAsync()
        {
            StartCoverWatch();
            try { _env = await _envTask; }
            catch (Exception ex)
            {
                Log.Write("Janela anônima: motor: " + ex.Message);
                Close();
                return;
            }
            if (_startupUrls.Count == 0) await NewTab(null, true);
            else foreach (var u in _startupUrls.ToList()) await NewTab(u, true);
            if (_cfg.PrivateHint)
                ShowNotice(L.T("Janela anônima: o histórico, os cookies e os logins desta janela somem quando a última janela anônima ") +
                           L.T("fechar. Downloads e favoritos que você criar continuam salvos."), 15,
                    (L.T("Entendi"), null),
                    (L.T("Não mostrar mais"), () => { _cfg.PrivateHint = false; ScheduleConfigSave(); }));
        }

        void BringUp()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = _lastState;
            Show();
            Activate();
            BringToFront();
        }

        /// <summary>Janela anônima fechando: grava as configurações mexidas nela e sai dos avisos da principal.</summary>
        void ClosingPrivate(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            if (_saveConfig.Enabled) _cfg.Save();
            StopCoverWatch();
            _suggest.HideList();
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _favs.Changed -= _onFavsChanged;
            _filters.Changed -= _onFiltersChanged;
        }

        /// <summary>
        /// A principal fechou com janelas anônimas abertas. Fechar a principal encerraria o Akauan (e as anônimas
        /// junto), então ela só sai da tela: as abas dela fecham (voltam ao reabrir o Akauan, como sempre) e as
        /// anônimas continuam. Quando a última anônima fechar, o Akauan encerra de vez.
        /// </summary>
        bool ParkInsteadOfClosing(FormClosingEventArgs e)
        {
            if (_reallyClose || RestartRequested || !_shownOnce || e.CloseReason != CloseReason.UserClosing) return false;
            if (!PrivateWindows.Any(w => !w.IsDisposed)) return false;
            e.Cancel = true;
            if (_tabs.Count > 0) SaveSession();
            else { SaveQueue.Flush(); try { File.Delete(Paths.Session); } catch { } }
            if (_saveConfig.Enabled) _cfg.Save();
            PriceBook.Flush();
            _suggest.HideList();
            if (_fullscreen) SetFullscreen(false);
            _parked = true;
            foreach (var t in _tabs.ToList()) if (t.View != null) Discard(t); // nada fica rodando escondido (som, vídeo)
            Hide();
            Log.Write("Janela principal fechada com janelas anônimas abertas: fica fora da tela até elas fecharem");
            return true;
        }

        /// <summary>Akauan aberto de novo (ícone, link) enquanto a principal esperava fora da tela: ela volta.</summary>
        void Unpark(List<string> urls)
        {
            _parked = false;
            BringUp();
            foreach (var u in urls) _ = NewTab(u, true, _active);
            if (urls.Count > 0) return;
            if (_tabs.Count == 0) _ = NewTab(null, true);
            else _ = Activate(_active != null && _tabs.Contains(_active) ? _active : _tabs[0]);
        }

        void PrivateClosed(MainForm f)
        {
            PrivateWindows.Remove(f);
            f.ReleaseWindowResources();
            if (!PrivateWindows.Any(w => !w.IsDisposed))
            {
                ForgetPrivatePdfs(); // PDFs abertos no editor pela anônima
                // Sites onde a anônima mudou a velocidade dos vídeos ou escondeu elementos: somem com a última anônima.
                PrivateSpeeds.Clear();
                PrivateHidden.Clear();
            }
            if (_parked && !PrivateWindows.Any(w => !w.IsDisposed) && !IsDisposed)
            {
                // Inicialização rápida: em vez de encerrar, fica esperando com o motor limpo (QuickPark.cs).
                if (_cfg.QuickStart && !_exitRequested) BeginInvoke((Action)ParkQuick);
                else
                {
                    _reallyClose = true;
                    BeginInvoke((Action)Close);
                }
            }
        }

        /// <summary>
        /// Janela anônima fechada: o Windows Forms não libera sozinho temporizadores, ícones e janelinhas que não são
        /// controles dela. Um temporizador ligado seguraria a janela inteira na memória (e continuaria disparando).
        /// </summary>
        void ReleaseWindowResources()
        {
            foreach (var t in new[] { _housekeeping, _spinner, _saveSession, _saveConfig, _suggestTimer, _warmTimer, _fsTimer, _mediaTimer, _coverDelay, _coverWatch, _titleCommit, _agentTrickle })
                try { if (t != null) { t.Stop(); t.Dispose(); } } catch { }
            try { _optimizer.Reset(); } catch { }
            // Fechada pelo X com abas abertas: os ícones delas não passaram pelo "fechar aba".
            foreach (var t in _tabs) { try { t.Favicon?.Dispose(); } catch { } t.Favicon = null; }
            try { _suggestCts?.Cancel(); _suggestCts?.Dispose(); } catch { }
            _suggestCts = null;
            foreach (var h in new[] { _icPrev, _icPlay, _icPause, _icNext, _icOverlay })
                if (h != IntPtr.Zero) try { MediaNative.DestroyIcon(h); } catch { }
            _icPrev = _icPlay = _icPause = _icNext = _icOverlay = IntPtr.Zero;
            try { _suggest?.Dispose(); } catch { }
            try { _tip.Dispose(); } catch { }
            try { _menu?.Dispose(); } catch { }
        }

        /// <summary>"Abrir link numa janela anônima" no botão direito, logo depois dos outros "Abrir link".</summary>
        void AddPrivateLinkItem(CoreWebView2ContextMenuRequestedEventArgs e, string link)
        {
            if (_env == null || string.IsNullOrEmpty(link) || !Url.IsWeb(link)) return;
            var item = _env.CreateContextMenuItem(L.T("Abrir link numa janela anônima"), null, CoreWebView2ContextMenuItemKind.Command);
            item.CustomItemSelected += (s, a) => BeginInvoke((Action)(() => OpenPrivateWindow(link, reuse: true)));
            int at = -1;
            for (int i = 0; i < e.MenuItems.Count; i++)
                if (e.MenuItems[i].Name == "openLinkInNewWindow" || e.MenuItems[i].Name == "openLinkInNewTab") at = i + 1;
            if (at > 0)
            {
                // Depois do "Abrir link na tela dividida", se ele estiver ali.
                while (at < e.MenuItems.Count && (e.MenuItems[at].Label ?? "").StartsWith(L.T("Abrir link na"), StringComparison.Ordinal)) at++;
                e.MenuItems.Insert(at, item);
            }
            else e.MenuItems.Add(item);
        }
    }
}
