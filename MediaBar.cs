// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Pluma
{
    /// <summary>
    /// Mini player na barra de tarefas: com som tocando em alguma aba, a miniatura do Akauan (mouse sobre o ícone dele
    /// na barra de tarefas) ganha os botões anterior, play/pausa e próxima, e o ícone ganha um sinal verde de ▶.
    /// Os botões agem na aba que tocou por último, mesmo que não seja a que está na tela. Quem desenha é o próprio
    /// Windows (o mesmo recurso do Spotify e do Windows Media Player): o Akauan só atualiza quando o som começa ou para.
    /// </summary>
    partial class MainForm
    {
        const int ThumbPrev = 1, ThumbPlay = 2, ThumbNext = 3;
        static int _wmTaskbarButtonCreated = -1;
        /// <summary>Número da mensagem "botão da barra de tarefas criado" (pedido ao Windows na primeira vez que é usado).</summary>
        static int WM_TaskbarButtonCreated
        {
            get
            {
                if (_wmTaskbarButtonCreated < 0)
                    try { _wmTaskbarButtonCreated = MediaNative.RegisterWindowMessage("TaskbarButtonCreated"); } catch { _wmTaskbarButtonCreated = 0; }
                return _wmTaskbarButtonCreated;
            }
        }
        BrowserTab _mediaTab;               // a aba que tocou por último (continua sendo ela depois de pausar)
        MediaNative.ITaskbarList3 _taskbar;
        bool _thumbAdded, _overlayOn, _thumbFailed;
        bool? _iconsLight;
        IntPtr _icPrev, _icPlay, _icPause, _icNext, _icOverlay;
        Timer _mediaTimer;
        string _mediaState;                 // o que está na barra agora (só fala com o Windows quando muda)
        int _mediaEvents, _mediaApplied, _mediaSlowest;

        /// <summary>Cada aba avisa quando começa ou para de tocar som.</summary>
        void HookMedia(BrowserTab tab, CoreWebView2 core)
        {
            core.IsDocumentPlayingAudioChanged += (s, e) =>
            {
                _mediaEvents++;
                if (!_cfg.MediaBar) return;
                bool playing = false;
                try { playing = core.IsDocumentPlayingAudio; } catch { }
                if (playing) _mediaTab = tab;
                UpdateMediaBar();
            };
        }

        /// <summary>A aba fechou ou foi descartada: os botões passam para outra que esteja tocando (ou somem).</summary>
        void MediaTabGone(BrowserTab tab)
        {
            if (tab != _mediaTab) return;
            _mediaTab = null;
            UpdateMediaBar();
        }

        bool HandleMediaMessage(ref Message m)
        {
            if (m.Msg >= 0xC000 && m.Msg == WM_TaskbarButtonCreated) // mensagens registradas ficam de 0xC000 para cima
            {
                // O botão do Akauan na barra de tarefas existe agora (ou o Explorer reiniciou): os botões entram de novo.
                _thumbAdded = _overlayOn = false;
                _mediaState = null;
                if (_cfg.MediaBar) AddThumbButtons();
                return false; // o resto do Akauan também pode querer saber
            }
            if (m.Msg == 0x0111 /* WM_COMMAND */ && ((m.WParam.ToInt64() >> 16) & 0xFFFF) == 0x1800 /* THBN_CLICKED */)
            {
                int id = (int)(m.WParam.ToInt64() & 0xFFFF);
                if (id >= ThumbPrev && id <= ThumbNext) { _ = OnThumbButton(id); m.Result = IntPtr.Zero; return true; }
            }
            return false;
        }

        void AddThumbButtons()
        {
            if (_thumbFailed || !IsHandleCreated) return;
            try
            {
                if (_taskbar == null)
                {
                    _taskbar = (MediaNative.ITaskbarList3)new MediaNative.CTaskbarList();
                    _taskbar.HrInit();
                }
                MakeMediaIcons();
                var b = Buttons(hidden: true);
                _thumbAdded = _taskbar.ThumbBarAddButtons(Handle, (uint)b.Length, b) == 0;
                if (!_thumbAdded) Log.Write("Barra de tarefas: os botões de música não entraram");
            }
            catch (Exception ex)
            {
                _thumbFailed = true; // Windows sem esse recurso (ou Explorer de terceiros): segue sem os botões
                Log.Write("Barra de tarefas: " + ex.Message);
            }
            UpdateMediaBar();
        }

        MediaNative.THUMBBUTTON[] Buttons(bool hidden)
        {
            var tab = _mediaTab;
            bool playing = tab != null && PlayingAudio(tab);
            bool site = tab != null && MediaSite(tab);
            uint mask = MediaNative.THB_ICON | MediaNative.THB_TOOLTIP | MediaNative.THB_FLAGS;
            uint vis = hidden ? MediaNative.THBF_HIDDEN : 0;
            return new[]
            {
                new MediaNative.THUMBBUTTON { dwMask = mask, iId = ThumbPrev, hIcon = _icPrev, dwFlags = vis,
                    szTip = site ? L.T("Anterior") : L.T("Voltar ao começo") },
                new MediaNative.THUMBBUTTON { dwMask = mask, iId = ThumbPlay, hIcon = playing ? _icPause : _icPlay, dwFlags = vis,
                    szTip = playing ? L.T("Pausar") : L.T("Tocar") },
                new MediaNative.THUMBBUTTON { dwMask = mask, iId = ThumbNext, hIcon = _icNext,
                    dwFlags = vis | (site ? 0 : MediaNative.THBF_DISABLED),
                    szTip = site ? L.T("Próxima") : L.T("Próxima (este site não tem)") },
            };
        }

        /// <summary>Sites com botão de próxima música que o Akauan sabe apertar.</summary>
        static bool MediaSite(BrowserTab tab)
        {
            string url = "";
            try { url = tab.View?.CoreWebView2?.Source ?? tab.Url ?? ""; } catch { url = tab.Url ?? ""; }
            var h = Url.Host(url);
            return h == "youtube.com" || h.EndsWith(".youtube.com") || h == "open.spotify.com" ||
                   h == "soundcloud.com" || h.EndsWith(".soundcloud.com");
        }

        /// <summary>
        /// Pede uma atualização da barra. Os avisos de som chegam em rajadas (no YouTube, um anúncio acelerado liga e
        /// desliga o som várias vezes por segundo): eles são juntados e a barra é atualizada no máximo a cada 0,4 s.
        /// Falar com a barra de tarefas é esperar o Explorer, e fazer isso a cada aviso travava a janela.
        /// </summary>
        void UpdateMediaBar()
        {
            if (IsDisposed) return;
            if (InvokeRequired) { try { BeginInvoke((Action)UpdateMediaBar); } catch { } return; }
            if (_mediaTimer == null)
            {
                _mediaTimer = new Timer { Interval = 400 };
                _mediaTimer.Tick += (s, e) => { _mediaTimer.Stop(); ApplyMediaBar(); };
            }
            if (!_mediaTimer.Enabled) _mediaTimer.Start(); // já marcado: os avisos seguintes entram na mesma vez
        }

        bool _mediaApplying;

        void ApplyMediaBar()
        {
            if (IsDisposed) return;
            // Enquanto espera o Explorer, a janela continua atendendo mensagens: outra atualização não entra por cima.
            if (_mediaApplying) { UpdateMediaBar(); return; }
            _mediaApplying = true;
            try { ApplyMediaBarCore(); }
            finally { _mediaApplying = false; }
        }

        void ApplyMediaBarCore()
        {
            if (_mediaTab != null && (!_tabs.Contains(_mediaTab) || _mediaTab.View == null)) _mediaTab = null;
            if (_mediaTab == null) _mediaTab = _tabs.LastOrDefault(PlayingAudio);
            if (_taskbar == null || !_thumbAdded) return;
            bool on = _cfg.MediaBar;
            bool light = SystemUsesLightTaskbar();
            bool show = on && _mediaTab != null;
            bool playing = show && PlayingAudio(_mediaTab);
            bool site = show && MediaSite(_mediaTab);
            bool any = on && _tabs.Any(PlayingAudio);
            var state = show + "|" + playing + "|" + site + "|" + any + "|" + light;
            if (state == _mediaState) return; // nada mudou: o Windows não é incomodado
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (_iconsLight != light) MakeMediaIcons();
                var b = Buttons(hidden: !show);
                _taskbar.ThumbBarUpdateButtons(Handle, (uint)b.Length, b);
                if (any != _overlayOn)
                {
                    _taskbar.SetOverlayIcon(Handle, any ? _icOverlay : IntPtr.Zero, any ? L.T("Tocando som") : null);
                    _overlayOn = any;
                }
                _mediaState = state;
                _mediaApplied++;
            }
            catch (Exception ex) { Log.Write("Barra de tarefas (atualizar): " + ex.Message); }
            int ms = (int)sw.ElapsedMilliseconds;
            if (ms > _mediaSlowest) _mediaSlowest = ms;
            if (ms > 50) Log.Write("Barra de tarefas demorou " + ms + " ms para atualizar os botões de música");
        }

        /// <summary>Linha do diagnóstico: quantos avisos de som chegaram e quantas vezes a barra foi mexida.</summary>
        string MediaDiag() =>
            "Mini player: " + (_cfg.MediaBar ? L.T("ligado") : L.T("desligado")) + (_thumbAdded ? "" : (_thumbFailed ? L.T(" (o Windows recusou)") : L.T(" (botões ainda não criados)"))) +
            L.T(" · avisos de som: ") + _mediaEvents + L.T(" · atualizações da barra: ") + _mediaApplied + L.T(" · a mais lenta: ") + _mediaSlowest + " ms";

        async Task OnThumbButton(int id)
        {
            var tab = _mediaTab;
            var core = tab?.View?.CoreWebView2;
            if (core == null) { _mediaTab = null; UpdateMediaBar(); return; }
            try { if (core.IsSuspended) core.Resume(); } catch { }
            string act = id == ThumbPlay ? "toggle" : id == ThumbNext ? "next" : "prev";
            string result = "";
            try
            {
                // Como se fosse um clique seu na página (o site aceita dar play sem reclamar).
                var call = new Dictionary<string, object>
                {
                    { "expression", MediaScript.Replace("__ACAO__", act) }, { "userGesture", true }, { "returnByValue", true },
                };
                var res = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", Json.Of(call));
                var m = Json.S.DeserializeObject(res) as Dictionary<string, object>;
                var r = m != null && m.TryGetValue("result", out var ro) ? ro as Dictionary<string, object> : null;
                result = r != null && r.TryGetValue("value", out var v) ? Convert.ToString(v) : "";
            }
            catch (Exception ex) { Log.Write("Botão de música: " + ex.Message); }
            // A página não tem mais nada para tocar (e nenhum som saindo): os botões somem.
            if (result == "none" && act == "toggle" && !PlayingAudio(tab)) { _mediaTab = null; }
            UpdateMediaBar();
        }

        /// <summary>
        /// Play/pausa, próxima e anterior na página. Nos sites conhecidos usa os botões do próprio site (a tela dele
        /// continua certa); nos outros, o vídeo ou o áudio da página. "Anterior" sem botão volta ao começo.
        /// </summary>
        const string MediaScript = @"(() => {
  const act = '__ACAO__';
  const shown = (el) => !!el && el.getClientRects().length > 0 && !el.disabled && el.getAttribute('aria-disabled') !== 'true';
  const press = (list) => { for (const s of list) { const b = document.querySelector(s); if (shown(b)) { b.click(); return true; } } return false; };
  const h = location.hostname;
  const SITES = [
    { re: /(^|\.)music\.youtube\.com$/, play: ['#play-pause-button'], next: ['.next-button'], prev: ['.previous-button'] },
    { re: /(^|\.)youtube\.com$/, play: [], next: ['.ytp-next-button'], prev: ['.ytp-prev-button'] },
    { re: /(^|\.)open\.spotify\.com$/, play: ['[data-testid=""control-button-playpause""]'],
      next: ['[data-testid=""control-button-skip-forward""]'], prev: ['[data-testid=""control-button-skip-back""]'] },
    { re: /(^|\.)soundcloud\.com$/, play: ['.playControl'], next: ['.skipControl__next'], prev: ['.skipControl__previous'] },
  ];
  const site = SITES.find((s) => s.re.test(h));
  const media = Array.from(document.querySelectorAll('video,audio')).filter((m) => m.currentSrc || m.src || m.srcObject);
  const playing = media.filter((m) => !m.paused && !m.ended);
  if (act === 'toggle') {
    if (site && press(site.play)) return 'ok';
    if (playing.length) { playing.forEach((m) => m.pause()); return 'paused'; }
    const m = media.slice().sort((a, b) => (b.currentTime > 0) - (a.currentTime > 0))[0];
    if (m) { const p = m.play(); if (p && p.catch) p.catch(() => {}); return 'playing'; }
    return 'none';
  }
  if (act === 'next') return site && press(site.next) ? 'ok' : 'none';
  if (site && press(site.prev)) return 'ok';
  const m = playing[0] || media[0];
  if (m) { m.currentTime = 0; return 'restart'; }
  return 'none';
})()";

        // ------------------------------------------------------------------ Ícones

        // Tema da barra de tarefas: lido do registro uma vez e guardado (antes, a cada som que começava ou parava).
        // O Windows avisa quando o tema muda (OnUserPreferenceChanged), e aí a próxima consulta lê de novo.
        static volatile int _lightTaskbar = -1;

        internal static void ForgetTaskbarTheme() => _lightTaskbar = -1;

        static bool SystemUsesLightTaskbar()
        {
            int known = _lightTaskbar;
            if (known >= 0) return known == 1;
            bool light;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    light = k?.GetValue("SystemUsesLightTheme") is int v && v != 0;
            }
            catch { light = false; }
            _lightTaskbar = light ? 1 : 0;
            return light;
        }

        void MakeMediaIcons()
        {
            bool light = SystemUsesLightTaskbar();
            _iconsLight = light;
            foreach (var h in new[] { _icPrev, _icPlay, _icPause, _icNext, _icOverlay })
                if (h != IntPtr.Zero) MediaNative.DestroyIcon(h);
            int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
            var ink = light ? Color.FromArgb(32, 32, 36) : Color.White; // a miniatura segue o tema da barra de tarefas
            _icPrev = MakeIcon(size, (g, s) => { Bar(g, s, 0.22f, ink); Tri(g, s, 0.30f, 0.80f, ink, left: true); });
            _icPlay = MakeIcon(size, (g, s) => Tri(g, s, 0.28f, 0.80f, ink, left: false));
            _icPause = MakeIcon(size, (g, s) => { Bar(g, s, 0.28f, ink); Bar(g, s, 0.58f, ink); });
            _icNext = MakeIcon(size, (g, s) => { Tri(g, s, 0.20f, 0.70f, ink, left: false); Bar(g, s, 0.70f, ink); });
            _icOverlay = MakeIcon(size, (g, s) =>
            {
                using (var b = new SolidBrush(Color.FromArgb(30, 160, 90))) g.FillEllipse(b, 0.5f, 0.5f, s - 1f, s - 1f);
                Tri(g, s, 0.38f, 0.74f, Color.White, left: false, height: 0.46f);
            });
        }

        static IntPtr MakeIcon(int size, Action<Graphics, float> draw)
        {
            using (var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    draw(g, size);
                }
                return bmp.GetHicon();
            }
        }

        static void Bar(Graphics g, float s, float x, Color c)
        {
            using (var b = new SolidBrush(c)) g.FillRectangle(b, s * x, s * 0.2f, Math.Max(2f, s * 0.13f), s * 0.6f);
        }

        static void Tri(Graphics g, float s, float x0, float x1, Color c, bool left, float height = 0.6f)
        {
            float top = s * (0.5f - height / 2), bottom = s * (0.5f + height / 2), mid = s * 0.5f;
            var pts = left
                ? new[] { new PointF(s * x1, top), new PointF(s * x1, bottom), new PointF(s * x0, mid) }
                : new[] { new PointF(s * x0, top), new PointF(s * x0, bottom), new PointF(s * x1, mid) };
            using (var b = new SolidBrush(c)) g.FillPolygon(b, pts);
        }
    }

    static class MediaNative
    {
        public const uint THB_ICON = 0x2, THB_TOOLTIP = 0x4, THB_FLAGS = 0x8;
        public const uint THBF_DISABLED = 0x1, THBF_HIDDEN = 0x8;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string msg);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct THUMBBUTTON
        {
            public uint dwMask;
            public uint iId;
            public uint iBitmap;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szTip;
            public uint dwFlags;
        }

        [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface ITaskbarList3
        {
            // ITaskbarList
            void HrInit();
            void AddTab(IntPtr hwnd);
            void DeleteTab(IntPtr hwnd);
            void ActivateTab(IntPtr hwnd);
            void SetActiveAlt(IntPtr hwnd);
            // ITaskbarList2
            void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
            // ITaskbarList3
            void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
            void SetProgressState(IntPtr hwnd, int flags);
            void RegisterTab(IntPtr hwndTab, IntPtr hwndMdi);
            void UnregisterTab(IntPtr hwndTab);
            void SetTabOrder(IntPtr hwndTab, IntPtr hwndInsertBefore);
            void SetTabActive(IntPtr hwndTab, IntPtr hwndMdi, uint reserved);
            [PreserveSig] int ThumbBarAddButtons(IntPtr hwnd, uint count, [MarshalAs(UnmanagedType.LPArray)] THUMBBUTTON[] buttons);
            [PreserveSig] int ThumbBarUpdateButtons(IntPtr hwnd, uint count, [MarshalAs(UnmanagedType.LPArray)] THUMBBUTTON[] buttons);
            void ThumbBarSetImageList(IntPtr hwnd, IntPtr himl);
            [PreserveSig] int SetOverlayIcon(IntPtr hwnd, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string description);
            void SetThumbnailTooltip(IntPtr hwnd, [MarshalAs(UnmanagedType.LPWStr)] string tip);
            void SetThumbnailClip(IntPtr hwnd, IntPtr clip);
        }

        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
        public class CTaskbarList { }
    }
}
