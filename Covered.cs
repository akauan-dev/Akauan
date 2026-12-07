// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Pluma
{
    /// <summary>
    /// Janela coberta (ideia do Opera GX, que protege o desempenho dos jogos): quando outra janela cobre o Akauan
    /// inteiro (jogo ou vídeo em tela cheia, outro programa maximizado no mesmo monitor), a página é escondida
    /// como ao minimizar. Para de desenhar, e o processador e a placa de vídeo ficam para o que está na frente.
    /// O som continua. Nada fica conferindo em segundo plano: o Windows avisa a cada troca de janela da frente,
    /// e só enquanto o Akauan está coberto uma conferência (a cada 1 s no começo, depois a cada 3 s) percebe quando ele
    /// volta a aparecer.
    /// </summary>
    sealed partial class MainForm
    {
        bool _covered;
        IntPtr _fgHook;
        WinEventProc _fgProc; // guardado: o Windows chama de volta e o coletor de lixo não pode levar
        readonly Timer _coverDelay = new Timer { Interval = 400 };   // Alt+Tab rápido não esconde nada
        readonly Timer _coverWatch = new Timer { Interval = 1000 };  // só roda enquanto coberto
        int _coverTicks;
        readonly Dictionary<uint, bool> _engineProcs = new Dictionary<uint, bool>();
        int _coveredCount;
        static readonly uint MyPid = (uint)Process.GetCurrentProcess().Id;

        void StartCoverWatch()
        {
            if (_fgHook != IntPtr.Zero) return;
            _coverDelay.Tick += (s, e) =>
            {
                _coverDelay.Stop();
                if (!IsCovered()) return;
                _covered = true;
                _coveredCount++;
                SyncMinimized();
                _coverTicks = 0;
                _coverWatch.Interval = 1000;
                _coverWatch.Start();
            };
            _coverWatch.Tick += (s, e) =>
            {
                if (!IsCovered()) { Uncover(); return; }
                // Coberto há mais de meio minuto (jogo, filme): confere a cada 3 s. No começo, quando a outra janela
                // costuma sair da tela cheia ou ser arrastada, continua a cada 1 s. (Trazer o Akauan para a frente
                // mostra a página na hora, pelo aviso do próprio Windows.)
                if (++_coverTicks == 30) _coverWatch.Interval = 3000;
            };
            Activated += (s, e) => Uncover();
            _fgProc = (hook, ev, hwnd, idObject, idChild, thread, time) => OnForegroundChanged();
            // Fora do processo: o aviso chega pela fila de mensagens desta janela, sem custo enquanto nada muda.
            _fgHook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _fgProc, 0, 0, WinEventOutOfContext);
            if (_fgHook == IntPtr.Zero) Log.Write("Janela coberta: o Windows não aceitou o aviso de troca de janela");
        }

        void StopCoverWatch()
        {
            if (_fgHook != IntPtr.Zero) { UnhookWinEvent(_fgHook); _fgHook = IntPtr.Zero; }
            _coverDelay.Stop();
            _coverWatch.Stop();
            // (Liberados de vez ao fechar a janela anônima, em ReleaseWindowResources; a principal fecha com o Akauan.)
        }

        void OnForegroundChanged()
        {
            if (IsCovered()) { if (!_covered) { _coverDelay.Stop(); _coverDelay.Start(); } }
            else Uncover();
        }

        void Uncover()
        {
            _coverDelay.Stop();
            if (!_covered) return;
            _covered = false;
            _coverWatch.Stop();
            SyncMinimized();
        }

        /// <summary>A janela da frente é de outro programa e cobre o Akauan por inteiro?</summary>
        bool IsCovered()
        {
            try
            {
                if (!_cfg.HideWhenCovered || !IsHandleCreated || !Visible || WindowState == FormWindowState.Minimized) return false;
                var fg = GetForegroundWindow();
                if (fg == IntPtr.Zero || fg == Handle) return false;
                GetWindowThreadProcessId(fg, out uint pid);
                if (pid == MyPid || IsEngineProcess(pid)) return false; // janelas do próprio Akauan
                if (!IsWindowVisible(fg) || Cloaked(fg)) return false;
                if ((GetWindowLong(fg, GwlExStyle) & WsExToolWindow) != 0) return false; // painéis do Windows, Alt+Tab
                if (Transparent(ClassOf(fg))) return false;
                if (!FrameOf(fg, out var f) || !FrameOf(Handle, out var me)) return false;
                int tol = Dpi.S(this, 8);
                return f.Left <= me.Left + tol && f.Top <= me.Top + tol && f.Right >= me.Right - tol && f.Bottom >= me.Bottom - tol;
            }
            catch { return false; }
        }

        /// <summary>Janelas do Windows que cobrem a tela mas deixam o que está atrás à vista (ou mostram miniaturas dele).</summary>
        static bool Transparent(string cls)
        {
            switch (cls)
            {
                case "MultitaskingViewFrame":           // Alt+Tab (Windows 10)
                case "XamlExplorerHostIslandWindow":    // Alt+Tab e Visão de Tarefas (Windows 11)
                case "ForegroundStaging":
                case "TaskSwitcherWnd":
                case "Windows.UI.Core.CoreWindow":      // menu Iniciar, busca, central de ações
                case "Shell_TrayWnd":
                case "Shell_SecondaryTrayWnd":
                case "NotifyIconOverflowWindow":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Janelas do motor (picture-in-picture, ferramentas do desenvolvedor) contam como do Akauan.</summary>
        bool IsEngineProcess(uint pid)
        {
            if (_engineProcs.TryGetValue(pid, out var known)) return known;
            // O nome do executável direto pelo processo. (Process.GetProcessById e o ProcessName fotografam a lista de
            // todos os processos do computador, duas vezes, a cada programa novo que vinha para a frente.)
            bool engine = false;
            var path = ImageOf(pid);
            if (path != null) engine = Path.GetFileName(path).StartsWith("msedgewebview2", StringComparison.OrdinalIgnoreCase);
            if (_engineProcs.Count > 200) _engineProcs.Clear();
            _engineProcs[pid] = engine;
            return engine;
        }

        /// <summary>Caminho do executável de um processo (null: protegido, já fechou, ou o Windows não deixou ver).</summary>
        static string ImageOf(uint pid)
        {
            IntPtr h = IntPtr.Zero;
            try
            {
                h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
                if (h == IntPtr.Zero) return null;
                var sb = new StringBuilder(1024);
                int n = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString(0, n) : null;
            }
            catch { return null; }
            finally { if (h != IntPtr.Zero) CloseHandle(h); }
        }

        static bool Cloaked(IntPtr hwnd)
        {
            try { return DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int c, 4) == 0 && c != 0; }
            catch { return false; }
        }

        static bool FrameOf(IntPtr hwnd, out RECT r)
        {
            // Sem a sombra da janela (GetWindowRect conta a borda invisível do Windows 10 e 11).
            try { if (DwmGetWindowAttribute(hwnd, DwmwaExtendedFrameBounds, out r, Marshal.SizeOf(typeof(RECT))) == 0) return true; }
            catch { }
            return GetWindowRect(hwnd, out r);
        }

        static string ClassOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(128);
            return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
        }

        const uint EventSystemForeground = 0x0003, WinEventOutOfContext = 0x0000;
        const int GwlExStyle = -20, WsExToolWindow = 0x00000080, DwmwaExtendedFrameBounds = 9, DwmwaCloaked = 14;

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        const uint ProcessQueryLimitedInformation = 0x1000;
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
    }
}
