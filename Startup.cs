// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Pluma
{
    /// <summary>
    /// Mede a abertura do Akauan (do clique no ícone até a primeira página carregada) e grava em
    /// %LOCALAPPDATA%\Pluma\abertura.log, com as 30 últimas aberturas. Custo: nenhum depois de aberto.
    /// </summary>
    static class Startup
    {
        // Relógio fino: o do Windows que o DateTime usa anda de 16 em 16 ms, pouco para ver etapas de 10 ms.
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        // O que já tinha passado quando o relógio começou. Perguntado só depois de o motor estar ligando (a pergunta custa).
        static double _before = double.NaN;
        static readonly string[] Names = new string[64];
        static readonly long[] Ticks = new long[64];
        static int _count;
        static readonly object Marks = new object();
        static bool _done;

        public static string LogFile => Path.Combine(Paths.Root, "abertura.log");

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern void GetSystemTimePreciseAsFileTime(out long time);

        static double SinceProcessStart()
        {
            try
            {
                using (var me = Process.GetCurrentProcess())
                {
                    long start = me.StartTime.ToFileTimeUtc();
                    long now;
                    try { GetSystemTimePreciseAsFileTime(out now); } catch (EntryPointNotFoundException) { now = DateTime.UtcNow.ToFileTimeUtc(); }
                    return Math.Max(0, (now - start) / 10000.0 - Clock.Elapsed.TotalMilliseconds);
                }
            }
            catch { return 0; }
        }

        static int At(long ticks)
        {
            if (double.IsNaN(_before)) _before = SinceProcessStart();
            return (int)(_before + ticks * 1000.0 / Stopwatch.Frequency);
        }

        public static int WindowMs = -1, PageMs = -1;

        /// <summary>
        /// Akauan que esperava escondido (inicialização rápida) e agora vai aparecer: a medição começa no clique,
        /// que é o tempo que você sente, e não no login.
        /// </summary>
        public static void Restart(string stage, bool again = false)
        {
            if (_done && !again) return;
            // again: o Akauan foi fechado (inicialização rápida) e chamado de novo; esta abertura é medida também.
            _done = false;
            WindowMs = PageMs = -1;
            _before = -Clock.Elapsed.TotalMilliseconds;
            lock (Marks) _count = 0;
            Mark(stage);
        }

        public static void Mark(string stage)
        {
            if (_done) return;
            long t = Clock.ElapsedTicks;
            lock (Marks)
            {
                if (_count == Names.Length) return;
                Names[_count] = stage;
                Ticks[_count++] = t;
            }
        }

        /// <summary>Resumo para o "Sobre": quanto tempo levou esta abertura.</summary>
        public static string Summary()
        {
            string S(int ms) => (ms / 1000.0).ToString("0.0", L.Culture) + " s";
            if (WindowMs < 0) return "";
            return L.T("Esta abertura: janela em ") + S(WindowMs) + (PageMs >= 0 ? L.T(", primeira página carregada em ") + S(PageMs) : "") + "\n" +
                   L.T("Histórico das aberturas: ") + LogFile + "\n\n";
        }

        public static void Finish(string stage)
        {
            if (_done) return;
            Mark(stage);
            _done = true;
            var sb = new StringBuilder(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append("  ");
            lock (Marks)
                for (int i = 0; i < _count; i++)
                {
                    int ms = At(Ticks[i]);
                    if (Names[i] == "janela na tela") WindowMs = ms;
                    if (Names[i] == "página carregada") PageMs = ms;
                    if (i > 0) sb.Append(" · ");
                    sb.Append(Names[i]).Append(' ').Append(ms).Append(" ms");
                }
            string line = sb.ToString();
            // Gravar o registro fica para depois, fora da tela: a primeira página acabou de chegar e ainda está
            // sendo desenhada. (Na fila de folga, junto com o resto do trabalho de fundo.)
            // (No teste de abertura, que fecha o Akauan em seguida: gravado 1 s depois.)
            if (Channel.Test && Environment.GetEnvironmentVariable("AKAUAN_ABERTURA") != null) { _ = System.Threading.Tasks.Task.Delay(1000).ContinueWith(t => Append(line)); return; }
            Idle.Enqueue("registro da abertura", () => Append(line), 2000);
        }

        static void Append(string line)
        {
            try
            {
                var old = File.Exists(LogFile) ? File.ReadAllLines(LogFile, Encoding.UTF8).ToList() : new List<string>();
                old.Add(line);
                File.WriteAllLines(LogFile, old.Skip(Math.Max(0, old.Count - 30)), Encoding.UTF8);
            }
            catch { }
        }
    }
}
