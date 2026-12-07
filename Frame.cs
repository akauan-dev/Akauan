// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;

namespace Pluma
{
    /// <summary>Chamadas do Windows para a janela sem barra de título (abas no lugar do título).</summary>
    static class Frame
    {
        public const int WM_NCCALCSIZE = 0x0083, WM_NCHITTEST = 0x0084, WM_NCMOUSEMOVE = 0x00A0,
                         WM_NCLBUTTONDOWN = 0x00A1, WM_NCLBUTTONUP = 0x00A2, WM_NCLBUTTONDBLCLK = 0x00A3, WM_NCMOUSELEAVE = 0x02A2;
        public const int HTCLIENT = 1, HTCAPTION = 2, HTMAXBUTTON = 9, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }

        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        public static RECT ReadRect(IntPtr p) => (RECT)Marshal.PtrToStructure(p, typeof(RECT));
        public static void WriteRect(IntPtr p, RECT r) => Marshal.StructureToPtr(r, p, false);

        /// <summary>Espessura da borda de redimensionar (é o quanto uma janela maximizada passa da tela).</summary>
        public static int Thickness()
        {
            try { return GetSystemMetrics(33 /*SM_CYFRAME*/) + GetSystemMetrics(92 /*SM_CXPADDEDBORDER*/); }
            catch { return 8; }
        }

        public static bool IsZoomed(IntPtr hwnd)
        {
            try { return IsZoomedImpl(hwnd); }
            catch { return false; }
        }

        [DllImport("user32.dll", EntryPoint = "IsZoomed")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsZoomedImpl(IntPtr hwnd);

        /// <summary>Pede ao Windows para recalcular as bordas (aplica a janela sem título).</summary>
        public static void Refresh(IntPtr hwnd)
        {
            const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_FRAMECHANGED = 0x20, SWP_NOOWNERZORDER = 0x200;
            try { SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_FRAMECHANGED | SWP_NOOWNERZORDER); }
            catch { }
        }

        /// <summary>Avisa quando o mouse sai do botão maximizar (para apagar o destaque).</summary>
        public static void TrackLeave(IntPtr hwnd)
        {
            const uint TME_LEAVE = 0x2, TME_NONCLIENT = 0x10;
            try
            {
                var t = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf(typeof(TRACKMOUSEEVENT)), dwFlags = TME_LEAVE | TME_NONCLIENT, hwndTrack = hwnd };
                TrackMouseEvent(ref t);
            }
            catch { }
        }
    }
}
