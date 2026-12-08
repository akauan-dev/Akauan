// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace Pluma
{
    /// <summary>
    /// Gravador de picos de processador (menu ⋯). Para descobrir de onde vem um "sobe e desce" de CPU sem precisar
    /// flagrar o pico com o Gerenciador de tarefas: por 10 minutos, a cada 5 segundos, anota quanto cada processo do
    /// Akauan gastou (cada página com o nome da aba, a placa de vídeo, os serviços do motor e o próprio Akauan) e
    /// quanto o Windows inteiro gastou. No fim mostra só os picos. Desligado, não custa nada; ligado, é uma leitura
    /// do tempo de CPU de cada processo a cada 5 s (a mesma conta do Gerenciador de Tarefas do Windows).
    /// As porcentagens são do processador inteiro (todos os núcleos), como o Gerenciador de Tarefas mostra.
    /// </summary>
    sealed class CpuRecorder
    {
        public const int Seconds = 5, Minutes = 10;

        sealed class Proc { public IntPtr Handle; public long Cpu; public string Name; }
        public sealed class Part { public string Name; public double Percent; }
        public sealed class Sample
        {
            public DateTime At;
            public double Pluma, System;       // % do processador inteiro
            public int IdleSeconds;            // há quanto tempo você não mexia no mouse nem no teclado
            public string Active;              // aba que estava na tela
            public List<Part> Parts = new List<Part>();
        }

        readonly Dictionary<int, Proc> _procs = new Dictionary<int, Proc>();
        readonly List<Sample> _samples = new List<Sample>();
        long _sysIdle, _sysTotal, _lastTick;
        bool _busy;
        public DateTime StartedAt { get; private set; }
        public int Count => _samples.Count;

        public void Start()
        {
            StartedAt = DateTime.Now;
            _lastTick = 0;
        }

        /// <summary>Uma leitura. names: o que cada processo de página atende (pelo número do processo).</summary>
        public async Task TickAsync(CoreWebView2Environment env, Func<IReadOnlyList<CoreWebView2ProcessExtendedInfo>, Dictionary<int, string>> names, string active)
        {
            if (_busy || env == null) return;
            _busy = true;
            try
            {
                var infos = await env.GetProcessExtendedInfosAsync();
                var pages = names(infos);
                var now = new Dictionary<int, string>();
                foreach (var info in infos)
                {
                    try
                    {
                        int pid = info.ProcessInfo.ProcessId;
                        string name;
                        switch (info.ProcessInfo.Kind)
                        {
                            case CoreWebView2ProcessKind.Renderer:
                                name = pages.TryGetValue(pid, out var p) ? L.T("página ") + p : L.T("página sem aba (quadro de outro site, extensão ou pré-carga)");
                                break;
                            case CoreWebView2ProcessKind.Gpu: name = L.T("placa de vídeo (desenho das páginas e vídeo)"); break;
                            case CoreWebView2ProcessKind.Browser: name = L.T("motor (processo principal)"); break;
                            case CoreWebView2ProcessKind.Utility: name = L.T("serviço do motor (rede, áudio ou armazenamento)"); break;
                            default: name = L.T("motor (") + info.ProcessInfo.Kind + ")"; break;
                        }
                        now[pid] = name;
                    }
                    catch { }
                }
                now[System.Diagnostics.Process.GetCurrentProcess().Id] = L.T("o próprio Akauan (janela, abas, bloqueio)");

                long tick = System.Diagnostics.Stopwatch.GetTimestamp();
                double wallMs = _lastTick == 0 ? 0 : (tick - _lastTick) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                _lastTick = tick;
                int cores = Math.Max(1, Environment.ProcessorCount);
                var s = new Sample { At = DateTime.Now, Active = active ?? "", IdleSeconds = IdleSeconds() };

                foreach (var kv in now)
                {
                    if (!_procs.TryGetValue(kv.Key, out var st))
                    {
                        var h = OpenProcess(0x1000, false, kv.Key); // só consulta
                        if (h == IntPtr.Zero) continue;
                        if (!CpuTime(h, out long first)) { CloseHandle(h); continue; }
                        // Processo que nasceu durante esta leitura: tudo o que ele já gastou conta nela.
                        // Os outros (primeira leitura): só marcam o ponto de partida.
                        bool born = wallMs > 0 && BornRecently(h, wallMs);
                        _procs[kv.Key] = st = new Proc { Handle = h, Cpu = born ? 0 : first, Name = kv.Value };
                        if (!born) continue;
                    }
                    st.Name = kv.Value;
                    if (!CpuTime(st.Handle, out long cpu) || wallMs <= 0) continue;
                    double pct = Math.Max(0, (cpu - st.Cpu) / 10000.0 / wallMs * 100 / cores);
                    st.Cpu = cpu;
                    s.Pluma += pct;
                    if (pct >= 0.5) s.Parts.Add(new Part { Name = st.Name, Percent = pct });
                }
                foreach (var gone in _procs.Keys.Where(k => !now.ContainsKey(k)).ToList())
                {
                    CloseHandle(_procs[gone].Handle);
                    _procs.Remove(gone);
                }

                if (GetSystemTimes(out long idle, out long kernel, out long user))
                {
                    long total = kernel + user; // o tempo de núcleo já inclui o ocioso
                    if (_sysTotal != 0 && total > _sysTotal) s.System = Math.Max(0, 100.0 * (1 - (double)(idle - _sysIdle) / (total - _sysTotal)));
                    _sysIdle = idle; _sysTotal = total;
                }
                if (wallMs > 0)
                {
                    s.Parts.Sort((a, b) => b.Percent.CompareTo(a.Percent));
                    _samples.Add(s);
                }
            }
            catch (Exception ex) { Log.Write("Gravador de picos: " + ex.Message); }
            finally { _busy = false; }
        }

        public void Stop()
        {
            foreach (var p in _procs.Values) CloseHandle(p.Handle);
            _procs.Clear();
        }

        /// <summary>O relatório: resumo, quem mais gastou em média e os picos (com o que estava acontecendo).</summary>
        public string Report()
        {
            var sb = new StringBuilder();
            var list = _samples;
            sb.AppendLine(L.T("Gravação de picos de processador · ") + Channel.Name + " " + Application.ProductVersion);
            if (list.Count < 3) { sb.AppendLine(L.T("Gravação curta demais (menos de 15 segundos): não há o que mostrar.")); return sb.ToString(); }
            var totals = list.Select(x => x.Pluma).OrderBy(x => x).ToList();
            double median = totals[totals.Count / 2], max = totals[totals.Count - 1], avg = totals.Average();
            sb.AppendLine(L.T("De ") + list[0].At.ToString("HH:mm:ss") + L.T(" a ") + list[list.Count - 1].At.ToString("HH:mm:ss") + " · " + list.Count +
                          L.T(" leituras, uma a cada ") + Seconds + " s · " + Environment.ProcessorCount + L.T(" núcleos"));
            sb.AppendLine(L.T("Porcentagens do processador inteiro, como no Gerenciador de Tarefas do Windows."));
            sb.AppendLine(L.T("Akauan (todos os processos): média ") + F(avg) + L.T(" · o mais comum ") + F(median) + L.T(" · máximo ") + F(max));
            sb.AppendLine(L.T("Windows inteiro (com o Akauan): média ") + F(list.Average(x => x.System)) + L.T(" · máximo ") + F(list.Max(x => x.System)));
            sb.AppendLine();
            sb.AppendLine(L.T("Quem mais gastou, na média da gravação:"));
            foreach (var g in list.SelectMany(x => x.Parts).GroupBy(p => p.Name)
                                  .Select(g => new { g.Key, Avg = g.Sum(p => p.Percent) / list.Count, Max = g.Max(p => p.Percent) })
                                  .OrderByDescending(g => g.Avg).Take(8))
                sb.AppendLine("  " + F(g.Avg).PadLeft(6) + L.T(" (pico ") + F(g.Max) + ")  " + g.Key);
            sb.AppendLine();

            // Pico: bem acima do normal desta gravação (o dobro do mais comum e pelo menos 3 pontos a mais).
            double limit = Math.Max(median * 2, median + 3);
            var peaks = list.Where(x => x.Pluma >= limit).ToList();
            if (peaks.Count == 0)
            {
                sb.AppendLine(L.T("Nenhum pico: o gasto do Akauan ficou perto de ") + F(median) + L.T(" o tempo todo."));
                var sys = list.Where(x => x.System >= Math.Max(25, x.Pluma * 3)).ToList();
                if (sys.Count > 0)
                    sb.AppendLine(L.T("Mas o Windows inteiro passou de 25% em ") + sys.Count + L.T(" leituras com o Akauan quieto: o pico vem de outro programa."));
                return sb.ToString();
            }
            sb.AppendLine(L.T("Picos (") + peaks.Count + L.T(" de ") + list.Count + L.T(" leituras acima de ") + F(limit) + "):");
            foreach (var x in peaks.OrderByDescending(p => p.Pluma).Take(20).OrderBy(p => p.At))
            {
                sb.AppendLine(x.At.ToString("HH:mm:ss") + "  Akauan " + F(x.Pluma) + " · Windows " + F(x.System) +
                              " · " + (x.IdleSeconds >= Seconds ? L.T("você parado há ") + x.IdleSeconds + " s" : L.T("você mexendo")) +
                              (x.Active.Length > 0 ? L.T(" · na tela: ") + x.Active : ""));
                foreach (var p in x.Parts.Take(4)) sb.AppendLine("      " + F(p.Percent).PadLeft(6) + "  " + p.Name);
            }
            int idlePeaks = peaks.Count(x => x.IdleSeconds >= Seconds);
            sb.AppendLine();
            sb.AppendLine(L.T("Dos ") + peaks.Count + L.T(" picos, ") + idlePeaks + L.T(" aconteceram com você parado e ") + (peaks.Count - idlePeaks) + L.T(" com você mexendo."));
            return sb.ToString();
        }

        static string F(double v) => v.ToString(v < 10 ? "0.0" : "0") + "%";

        // ------------------------------------------------------------------ Windows

        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size; public uint Time; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);

        static bool CpuTime(IntPtr h, out long cpu)
        {
            cpu = 0;
            try { if (!GetProcessTimes(h, out _, out _, out long k, out long u)) return false; cpu = k + u; return true; }
            catch { return false; }
        }

        static bool BornRecently(IntPtr h, double wallMs)
        {
            try
            {
                if (!GetProcessTimes(h, out long creation, out _, out _, out _)) return false;
                return (DateTime.UtcNow - DateTime.FromFileTimeUtc(creation)).TotalMilliseconds <= wallMs + 500;
            }
            catch { return false; }
        }

        static int IdleSeconds()
        {
            try
            {
                var li = new LastInput { Size = 8 };
                if (!GetLastInputInfo(ref li)) return 0;
                return (int)(unchecked((uint)Environment.TickCount - li.Time) / 1000);
            }
            catch { return 0; }
        }
    }

    partial class MainForm
    {
        CpuRecorder _cpuRec;                 // só na janela principal
        Timer _cpuRecTimer;
        ToolStripMenuItem _miCpuRec;

        bool CpuRecording => _root._cpuRec != null;

        /// <summary>Menu ⋯ > Mais ferramentas > Gravar picos de processador (ou parar e ver o relatório).</summary>
        void ToggleCpuRecorder()
        {
            var root = _root;
            if (root.IsDisposed) return;
            if (root._cpuRec != null) { root.StopCpuRecorder(this); return; }
            if (root._env == null) return;
            root._cpuRec = new CpuRecorder();
            root._cpuRec.Start();
            root._cpuRecTimer = new Timer { Interval = CpuRecorder.Seconds * 1000 };
            root._cpuRecTimer.Tick += (s, e) => root.CpuRecorderTick();
            root._cpuRecTimer.Start();
            root.CpuRecorderTick(); // a primeira leitura é o ponto de partida
            Log.Write("Gravador de picos: começou");
            ShowNotice(L.T("Gravando o uso do processador por ") + CpuRecorder.Minutes + L.T(" minutos. Use o Akauan como sempre; o relatório aparece ") +
                       L.T("no fim. Para ver antes: menu (⋯) > Mais ferramentas > Parar a gravação."), 12, (L.T("Entendi"), null));
        }

        void CpuRecorderTick()
        {
            var rec = _cpuRec;
            if (rec == null) return;
            if ((DateTime.Now - rec.StartedAt).TotalMinutes >= CpuRecorder.Minutes) { StopCpuRecorder(null); return; }
            var windows = AllWindows().ToList();
            var front = windows.FirstOrDefault(w => w.ContainsFocus) ?? windows.FirstOrDefault(w => w.Visible) ?? this;
            string active = "";
            try { active = front._active != null ? "\"" + Short(front._active.DisplayTitle) + "\"" + (front._private ? L.T(" (anônima)") : "") : ""; } catch { }
            _ = rec.TickAsync(_env, infos =>
            {
                // De que aba é cada processo de página (o quadro de cima de cada um), em todas as janelas.
                var byFrame = new Dictionary<uint, string>();
                foreach (var w in windows)
                    foreach (var t in w._tabs)
                    {
                        try
                        {
                            var c = t.View?.CoreWebView2;
                            if (c == null) continue;
                            byFrame[c.FrameId] = "\"" + Short(t.DisplayTitle) + "\"" + (w._private ? L.T(" (anônima)") : "") +
                                                 (w.OnScreen(t) && w.Visible ? "" : c.IsSuspended ? L.T(" [congelada]") : L.T(" [escondida]"));
                        }
                        catch { }
                    }
                var names = new Dictionary<int, string>();
                foreach (var info in infos)
                {
                    try
                    {
                        if (info.ProcessInfo.Kind != CoreWebView2ProcessKind.Renderer) continue;
                        var mine = new List<string>();
                        foreach (var frame in info.AssociatedFrameInfos)
                        {
                            var top = frame;
                            for (int depth = 0; depth < 32 && top.ParentFrameInfo != null; depth++) top = top.ParentFrameInfo;
                            if (byFrame.TryGetValue(top.FrameId, out var n) && !mine.Contains(n)) mine.Add(n);
                        }
                        if (mine.Count > 0) names[info.ProcessInfo.ProcessId] = string.Join(" + ", mine.Take(3));
                    }
                    catch { }
                }
                return names;
            }, active);
        }

        /// <summary>Para a gravação e mostra o relatório numa janela (copiar ou salvar).</summary>
        void StopCpuRecorder(MainForm asker)
        {
            var rec = _cpuRec;
            if (rec == null) return;
            _cpuRec = null;
            try { _cpuRecTimer?.Stop(); _cpuRecTimer?.Dispose(); } catch { }
            _cpuRecTimer = null;
            rec.Stop();
            var text = rec.Report();
            Log.Write("Gravador de picos: terminou\r\n" + text);
            var owner = asker != null && !asker.IsDisposed ? asker : AllWindows().FirstOrDefault(w => w.Visible) ?? this;
            using (var f = new ReportForm(L.T("Picos de processador"),
                L.T("Quanto o Akauan e o Windows gastaram de processador durante a gravação, com os picos em destaque."), text, ReportForm.FileNameFor("picos")))
                f.ShowDialog(owner.Visible ? (IWin32Window)owner : null);
        }
    }
}
