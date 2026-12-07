// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Pluma
{
    /// <summary>
    /// Fila de folga: as tarefas de fundo do Akauan (atualizar as listas de bloqueio, ler o histórico, conferir
    /// extensões e senhas, montar as regras do motor) rodam aqui, uma de cada vez, numa thread que o Windows trata
    /// como segundo plano (processador, disco e memória na menor prioridade).
    ///
    /// Cada tarefa espera a sua hora: um tempo depois de abrir e, se pedir, você sem mexer no computador (ou o
    /// Akauan minimizado ou escondido) com o processador folgado. Durante o trabalho, os laços longos chamam Pace e
    /// descansam: a tarefa leva mais tempo, mas não passa de uns 25% de um núcleo, e o gráfico não mostra pico.
    /// </summary>
    static class Idle
    {
        sealed class Job
        {
            public string Name;
            public Action Work;
            public long Due;            // relógio da fila (ms)
            public int QuietMs;         // tempo sem você mexer exigido (0: não espera)
            public long WaitSince = -1; // quando começou a esperar a folga
            public long Seq;
            public TaskCompletionSource<bool> Done;
        }

        static readonly List<Job> Jobs = new List<Job>();
        static readonly object Gate = new object();
        static readonly AutoResetEvent Wake = new AutoResetEvent(false);
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static Thread _thread;
        static long _seq;
        static volatile bool _hurry;
        static volatile string _running;
        [ThreadStatic] static Stopwatch _slice;

        /// <summary>Esperando a folga por mais que isto, a tarefa roda assim mesmo (devagar, em segundo plano).</summary>
        const int MaxWaitMs = 30 * 60 * 1000;
        /// <summary>Processador abaixo disto (soma de todos os núcleos) conta como folgado.</summary>
        const int CalmCpuPercent = 35;
        const int WorkSliceMs = 30, RestMs = 90;

        static volatile bool _away;
        /// <summary>A janela principal está fora da vista (minimizada, escondida, esperando): conta como você parado.</summary>
        public static bool Away
        {
            get => _away;
            set
            {
                bool was = _away;
                _away = value;
                if (value && !was) Wake.Set(); // a folga chegou agora: quem esperava não precisa aguardar a próxima olhada
            }
        }

        /// <summary>Nome da tarefa rodando agora (null: nenhuma). Para o diagnóstico.</summary>
        public static string Running => _running;

        /// <summary>
        /// Agenda uma tarefa. delayMs: não começa antes disso. quietMs: só depois de tanto tempo sem teclado e mouse
        /// (ou com o Akauan fora da vista) e com o processador folgado; 0 = só a prioridade baixa e o ritmo.
        /// </summary>
        public static Task Enqueue(string name, Action work, int delayMs = 0, int quietMs = 0)
        {
            var job = new Job
            {
                Name = name, Work = work, QuietMs = Math.Max(0, quietMs),
                Due = Clock.ElapsedMilliseconds + Math.Max(0, delayMs),
                Done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously),
            };
            lock (Gate)
            {
                job.Seq = ++_seq;
                Jobs.Add(job);
                if (_thread == null)
                {
                    _thread = new Thread(Loop) { IsBackground = true, Name = "Akauan: folga" };
                    _thread.Start();
                }
            }
            Wake.Set();
            return job.Done.Task;
        }

        /// <summary>Como Enqueue, devolvendo o resultado.</summary>
        public static Task<T> Run<T>(string name, Func<T> work, int delayMs = 0, int quietMs = 0)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Enqueue(name, () =>
            {
                try { tcs.TrySetResult(work()); }
                catch (Exception ex) { tcs.TrySetException(ex); throw; }
            }, delayMs, quietMs);
            return tcs.Task;
        }

        /// <summary>Já tem uma tarefa com este nome esperando (ou rodando)?</summary>
        public static bool Pending(string name)
        {
            lock (Gate)
            {
                if (_running == name) return true;
                foreach (var j in Jobs) if (j.Name == name) return true;
            }
            return false;
        }

        /// <summary>
        /// Você precisa do resultado agora (começou a digitar no endereço, por exemplo): a tarefa com este nome deixa
        /// de esperar a folga e, se já está rodando, para de descansar entre um trecho e outro.
        /// </summary>
        public static void Hurry(string name)
        {
            lock (Gate)
            {
                if (_running == name) _hurry = true;
                foreach (var j in Jobs)
                    if (j.Name == name) { j.Due = Math.Min(j.Due, Clock.ElapsedMilliseconds); j.QuietMs = 0; }
            }
            Wake.Set();
        }

        /// <summary>
        /// Chamado dentro de laços longos. Na fila de folga, descansa ~90 ms a cada ~30 ms de trabalho (uns 25% de
        /// um núcleo). Fora dela, ou com pressa, não faz nada: o custo é o de ler um relógio.
        /// </summary>
        public static void Pace()
        {
            if (_hurry || !ReferenceEquals(Thread.CurrentThread, _thread)) return;
            var s = _slice ?? (_slice = Stopwatch.StartNew());
            if (s.ElapsedMilliseconds < WorkSliceMs) return;
            Thread.Sleep(RestMs);
            s.Restart();
        }

        /// <summary>Esta thread é a da fila (para quem quer saber se vai rodar devagar).</summary>
        public static bool OnIdleThread => ReferenceEquals(Thread.CurrentThread, _thread);

        // ------------------------------------------------------------------ A fila

        static void Loop()
        {
            // Modo de segundo plano do Windows: processador, disco e memória com a menor prioridade.
            try { SetThreadPriority(GetCurrentThread(), THREAD_MODE_BACKGROUND_BEGIN); }
            catch { try { Thread.CurrentThread.Priority = ThreadPriority.Lowest; } catch { } }
            while (true)
            {
                var job = PickReady(out int waitMs);
                if (job == null) { Wake.WaitOne(waitMs); continue; }
                (_slice ?? (_slice = new Stopwatch())).Restart();
                try
                {
                    job.Work();
                    job.Done.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    Log.Write("Tarefa de fundo (" + job.Name + "): " + ex.Message);
                    job.Done.TrySetException(ex);
                }
                finally
                {
                    lock (Gate) { _running = null; _hurry = false; }
                }
            }
        }

        /// <summary>
        /// A próxima tarefa que pode rodar agora: primeiro as que não esperam folga (na ordem em que chegaram), depois
        /// as que esperam e já têm a folga que pedem. Uma tarefa esperando você parar não segura as outras.
        /// null: nada agora; waitMs diz quando olhar de novo.
        /// </summary>
        static Job PickReady(out int waitMs)
        {
            long now = Clock.ElapsedMilliseconds;
            var due = new List<Job>();
            long nextDue = long.MaxValue;
            lock (Gate)
            {
                foreach (var j in Jobs)
                {
                    if (j.Due <= now) due.Add(j);
                    else if (j.Due < nextDue) nextDue = j.Due;
                }
            }
            int untilNext = nextDue == long.MaxValue ? Timeout.Infinite : (int)Math.Min(int.MaxValue, nextDue - now);
            if (due.Count == 0) { waitMs = untilNext; return null; }
            due.Sort((x, y) => x.Seq.CompareTo(y.Seq));
            foreach (var j in due)
                if (j.QuietMs <= 0) return Take(j, out waitMs);
            // As que esperam folga: o processador é medido no intervalo entre uma olhada e a seguinte.
            if (Cpu.AgeMs > 5000) { Cpu.Sample(); waitMs = 1000; return null; } // medida velha: mede de novo
            int cpu = Cpu.Sample();
            int idle = InputIdleMs();
            bool away = Away;
            bool calm = cpu < CalmCpuPercent;
            long wait = 30 * 1000;
            foreach (var j in due)
            {
                if (j.WaitSince < 0) j.WaitSince = now;
                bool ok = calm && (away || idle >= j.QuietMs);
                if (ok || now - j.WaitSince > MaxWaitMs) return Take(j, out waitMs);
                // Quando olhar de novo: com o processador folgado, só quando faltar o tempo de você parado (mexendo,
                // a conta recomeça, e a olhada seguinte volta a esperar); ocupado, em 4 s. Antes, olhava a cada 2 s.
                wait = Math.Min(wait, calm ? j.QuietMs - idle : 4000);
                wait = Math.Min(wait, MaxWaitMs - (now - j.WaitSince));
            }
            wait = Math.Max(2000, wait);
            if (untilNext != Timeout.Infinite) wait = Math.Min(wait, untilNext);
            waitMs = (int)wait;
            return null;
        }

        static Job Take(Job j, out int waitMs)
        {
            waitMs = 0;
            lock (Gate)
            {
                if (!Jobs.Remove(j)) return null;
                _running = j.Name;
                _hurry = false;
            }
            return j;
        }

        // ------------------------------------------------------------------ Windows

        const int THREAD_MODE_BACKGROUND_BEGIN = 0x00010000;
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] static extern bool SetThreadPriority(IntPtr thread, int priority);
        [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size; public uint Time; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);

        /// <summary>Há quanto tempo ninguém mexe no teclado ou no mouse (no computador todo).</summary>
        public static int InputIdleMs()
        {
            try
            {
                var li = new LastInput { Size = 8 };
                if (!GetLastInputInfo(ref li)) return int.MaxValue;
                return (int)((uint)Environment.TickCount - li.Time);
            }
            catch { return int.MaxValue; } // sem como saber (fora do Windows): conta como parado
        }

        /// <summary>Uso do processador (todos os núcleos) entre uma amostra e a seguinte.</summary>
        static class Cpu
        {
            [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
            static long _idle, _total, _at = -1;

            /// <summary>Há quanto tempo foi a última amostra.</summary>
            public static long AgeMs => _at < 0 ? long.MaxValue : Clock.ElapsedMilliseconds - _at;

            public static int Sample()
            {
                _at = Clock.ElapsedMilliseconds;
                try
                {
                    if (!GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
                    long total = kernel + user; // o tempo ocioso já está dentro do kernel
                    long dIdle = idle - _idle, dTotal = total - _total;
                    bool first = _total == 0;
                    _idle = idle; _total = total;
                    if (first || dTotal <= 0) return 0;
                    return (int)Math.Max(0, Math.Min(100, 100 - dIdle * 100 / dTotal));
                }
                catch { return 0; }
            }
        }
    }
}
