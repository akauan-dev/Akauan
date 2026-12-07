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
        static DateTime ProcessStart = SafeStart();
        static readonly List<string> Marks = new List<string>();
        static bool _done;

        public static string LogFile => Path.Combine(Paths.Root, "abertura.log");

        static DateTime SafeStart()
        {
            try { return Process.GetCurrentProcess().StartTime; }
            catch { return DateTime.Now; }
        }

        public static int Elapsed => (int)(DateTime.Now - ProcessStart).TotalMilliseconds;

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
            ProcessStart = DateTime.Now;
            lock (Marks) Marks.Clear();
            Mark(stage);
        }

        public static void Mark(string stage)
        {
            if (_done) return;
            int ms = Elapsed;
            if (stage == "janela na tela") WindowMs = ms;
            lock (Marks) Marks.Add(stage + " " + ms + " ms");
        }

        /// <summary>Resumo para o "Sobre": quanto tempo levou esta abertura.</summary>
        public static string Summary()
        {
            string S(int ms) => (ms / 1000.0).ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("pt-BR")) + " s";
            if (WindowMs < 0) return "";
            return "Esta abertura: janela em " + S(WindowMs) + (PageMs >= 0 ? ", primeira página carregada em " + S(PageMs) : "") + "\n" +
                   "Histórico das aberturas: " + LogFile + "\n\n";
        }

        public static void Finish(string stage)
        {
            if (_done) return;
            Mark(stage);
            PageMs = Elapsed;
            _done = true;
            string line;
            lock (Marks) line = DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  " + string.Join(" · ", Marks);
            // Gravar o registro fica para depois, fora da tela: a primeira página acabou de chegar e ainda está
            // sendo desenhada. (Na fila de folga, junto com o resto do trabalho de fundo.)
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
