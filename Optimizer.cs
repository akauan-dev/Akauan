// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Pluma
{
    /// <summary>
    /// Otimizador automático. A cada 30 segundos, e só quando há abas escondidas ainda acordadas, mede quanto
    /// processador cada processo de página gastou e congela mais cedo as abas escondidas que continuam
    /// trabalhando (vídeo mudo, script preso, site que fica se atualizando). As demais esperam o tempo normal.
    /// A medida é a mesma que o Gerenciador de Tarefas do Windows usa: tempo de CPU de cada processo.
    /// </summary>
    sealed class Optimizer
    {
        /// <summary>Acima disto (porcentagem de um núcleo, média dos últimos 30 s), congela já.</summary>
        public const double High = 10;
        /// <summary>Acima disto em duas medições seguidas (cerca de 1 minuto), congela.</summary>
        public const double Low = 3;
        // A medição cobre os 30 s anteriores: a aba precisa estar escondida há mais que isso, para não contar
        // o tempo em que você ainda estava nela (nem o fim do carregamento).
        static readonly TimeSpan GraceHigh = TimeSpan.FromSeconds(45);
        static readonly TimeSpan GraceLow = TimeSpan.FromSeconds(75);

        sealed class ProcState
        {
            public IntPtr Handle;
            public TimeSpan Cpu;
            public DateTime At;
            public double LastPercent = -1; // -1: ainda sem medição anterior
        }

        readonly Dictionary<int, ProcState> _procs = new Dictionary<int, ProcState>();
        readonly LinkedList<string> _events = new LinkedList<string>();
        bool _broken;

        public sealed class Group
        {
            public int ProcessId;
            public List<BrowserTab> Tabs = new List<BrowserTab>();
            /// <summary>Porcentagem de um núcleo desde a medição anterior (-1: primeira medição deste processo).</summary>
            public double Percent = -1;
            public double PreviousPercent = -1;
        }

        public List<Group> LastSample { get; private set; } = new List<Group>();
        public DateTime LastSampleAt { get; private set; }
        public IEnumerable<string> Events => _events;
        public bool Broken => _broken;

        public void Note(string text)
        {
            _events.AddFirst(DateTime.Now.ToString("HH:mm:ss") + "  " + text);
            while (_events.Count > 12) _events.RemoveLast();
            Log.Write("Otimizador: " + text);
        }

        /// <summary>Nada a observar: esquece as medições, para a próxima não ser uma média de horas.</summary>
        public void Reset()
        {
            foreach (var s in _procs.Values) CloseHandle(s.Handle);
            _procs.Clear();
        }

        /// <summary>As abas sumiram (janela fechada, esperando): nada delas fica preso na memória.</summary>
        public void Forget() { Reset(); LastSample = new List<Group>(); }

        /// <summary>
        /// Mede os processos de página e diz quais abas cada um atende. Quadros de outros sites dentro da página
        /// (vídeos, anúncios) contam para a aba onde estão.
        /// </summary>
        public async Task<List<Group>> SampleAsync(CoreWebView2Environment env, IList<BrowserTab> tabs)
        {
            if (_broken || env == null) return null;
            IReadOnlyList<CoreWebView2ProcessExtendedInfo> infos;
            try { infos = await env.GetProcessExtendedInfosAsync(); }
            catch (Exception ex)
            {
                _broken = true; // motor antigo sem essa função: o Akauan segue com o congelamento por tempo
                Log.Write("Otimizador desligado: " + ex.Message);
                return null;
            }

            var byFrame = new Dictionary<uint, BrowserTab>();
            foreach (var t in tabs)
            {
                try { var c = t.View?.CoreWebView2; if (c != null) byFrame[c.FrameId] = t; } catch { }
            }

            var now = DateTime.UtcNow;
            var groups = new List<Group>();
            var seen = new HashSet<int>();
            foreach (var info in infos)
            {
                int pid;
                try
                {
                    if (info.ProcessInfo.Kind != CoreWebView2ProcessKind.Renderer) continue;
                    pid = info.ProcessInfo.ProcessId;
                }
                catch { continue; }

                var g = new Group { ProcessId = pid };
                try
                {
                    foreach (var frame in info.AssociatedFrameInfos)
                    {
                        var top = frame;
                        for (int depth = 0; depth < 32; depth++)
                        {
                            var parent = top.ParentFrameInfo;
                            if (parent == null) break;
                            top = parent;
                        }
                        if (byFrame.TryGetValue(top.FrameId, out var tab) && !g.Tabs.Contains(tab)) g.Tabs.Add(tab);
                    }
                }
                catch { }
                if (g.Tabs.Count == 0) continue;

                seen.Add(pid);
                if (!_procs.TryGetValue(pid, out var st))
                {
                    // Acesso mínimo (só consulta), que o Windows concede até para processos isolados.
                    var h = OpenProcess(ProcessQueryLimited, false, pid);
                    if (h == IntPtr.Zero || !CpuTime(h, out var first)) { if (h != IntPtr.Zero) CloseHandle(h); continue; }
                    _procs[pid] = new ProcState { Handle = h, Cpu = first, At = now };
                }
                else if (CpuTime(st.Handle, out var cpu))
                {
                    double wall = (now - st.At).TotalMilliseconds;
                    if (wall > 1000)
                    {
                        g.PreviousPercent = st.LastPercent;
                        g.Percent = Math.Max(0, (cpu - st.Cpu).TotalMilliseconds / wall * 100);
                        st.LastPercent = g.Percent;
                        st.Cpu = cpu;
                        st.At = now;
                    }
                }
                else continue;
                groups.Add(g);
            }

            foreach (var gone in _procs.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                CloseHandle(_procs[gone].Handle);
                _procs.Remove(gone);
            }
            LastSample = groups;
            LastSampleAt = DateTime.Now;
            return groups;
        }

        const int ProcessQueryLimited = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(int access, bool inherit, int pid);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);

        /// <summary>Tempo de processador já gasto pelo processo (núcleo + usuário).</summary>
        static bool CpuTime(IntPtr h, out TimeSpan cpu)
        {
            cpu = TimeSpan.Zero;
            try
            {
                if (!GetProcessTimes(h, out _, out _, out long kernel, out long user)) return false;
                cpu = TimeSpan.FromTicks(kernel + user);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Este processo deve ser congelado? hiddenFor: há quanto tempo a mais recente das abas dele foi escondida
        /// (quem chama confere antes que todas podem ser congeladas).
        /// </summary>
        public static bool Heavy(Group g, TimeSpan hiddenFor) =>
            (g.Percent >= High && hiddenFor >= GraceHigh) ||
            (g.Percent >= Low && g.PreviousPercent >= Low && hiddenFor >= GraceLow);
    }
}
